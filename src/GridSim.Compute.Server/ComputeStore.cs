using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using GridSim.Core.Compute;

namespace GridSim.Compute.Server;

/// <summary>A refusal the API turns into an error answer.</summary>
internal sealed class ComputeRefusal(int status, string kind, string message) : Exception(message)
{
    public int Status { get; } = status;
    public string Kind { get; } = kind;
}

/// <summary>
/// The server's state: the job table, the partitions and their leases, verification, and the content-addressed store,
/// all under one data folder (technical ch. 50). Everything that must survive a restart is a file written before the
/// answer that depends on it is sent: each job's submission, each accepted result, each verification answer, each
/// divergence and a cancellation. Leases and attempt counts live in memory only; after a restart every unfinished
/// partition and verification is queued again, which is safe because a re-run cannot change a result, only who ran it.
///
/// <para>Verification (phase 4). Under <c>sample-2pc</c> or <c>full</c> a sampled job is run again by a host that has not
/// answered for it. The comparison is by digest only. Two equal answers verify it. Two that differ send it to a third
/// host: the answer two hosts agree on is accepted, the odd host becomes suspect, and both answers are kept as evidence.
/// Three different answers leave the job unresolved. A verification lease looks exactly like any other lease, so a
/// client cannot tell a sampled job from an ordinary one.</para>
/// </summary>
internal sealed class ComputeStore
{
    private sealed record SubmitRecord(string Schema, string JobId, long Sequence, string Name, JsonObject Contract, string ContractId,
        int JobCount, string StudyCasePath, List<PackageFile> Files, string CreatedUtc, string? Seed = null, string? Retention = null,
        string? Priority = null, string? ReplayOf = null);

    private sealed record Vote(string Host, JobResult Result);

    private sealed class Part(JobRange range, int? verifyOrdinal = null, IEnumerable<string>? excluded = null)
    {
        public JobRange Range { get; } = range;
        public int? VerifyOrdinal { get; } = verifyOrdinal;
        public HashSet<string> Excluded { get; } = new(excluded ?? [], StringComparer.Ordinal);
        public int Attempts { get; set; }
        public string? LeaseId { get; set; }
        public bool Failed { get; set; }
        public bool Answered { get; set; }
        public string? LastReason { get; set; }
    }

    private sealed class Job(SubmitRecord record, JobContract contract, Part[] parts)
    {
        public SubmitRecord Record { get; } = record;
        public JobContract Contract { get; } = contract;
        public Part[] Parts { get; } = parts;
        public List<Part> VerifyParts { get; } = [];
        public SortedDictionary<int, JobResult> Results { get; } = new();
        public Dictionary<int, List<Vote>> Votes { get; } = new();
        public SortedSet<int> Sampled { get; } = new();
        public SortedSet<int> Verified { get; } = new();
        public SortedSet<int> Unresolved { get; } = new();
        public SortedDictionary<int, string> Decisions { get; } = new();
        public int Divergent { get; set; }
        public string? CancelReason { get; set; }
        public bool Cancelled => CancelReason is not null;
        public bool Done(Part p) =>
            p.VerifyOrdinal is not null ? p.Answered : Enumerable.Range(p.Range.First, p.Range.Count).All(Results.ContainsKey);
        public IEnumerable<Part> AllParts => Parts.Concat(VerifyParts);
    }

    private sealed class ActiveLease(string id, string host, Job job, Part part, int attempt, long expiresMs, JobRange range)
    {
        public string Id { get; } = id;
        /// <summary>The jobs this lease covers: the part's range from its first job without a result (phase 5: a client that
        /// yielded to its owner handed back the jobs it had finished, and the rest is leased again).</summary>
        public JobRange Range { get; } = range;
        public string Host { get; } = host;
        public Job Job { get; } = job;
        public Part Part { get; } = part;
        public int Attempt { get; } = attempt;
        public long ExpiresMs { get; set; } = expiresMs;
        public bool Live { get; set; } = true;
    }

    private static readonly JsonSerializerOptions Indented = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly object _gate = new();
    private readonly string _data;
    private readonly Dictionary<string, Job> _jobs = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ActiveLease> _leases = new(StringComparer.Ordinal);
    private readonly HashSet<string> _verifiedHosts = new(StringComparer.Ordinal);
    private long _sequence;

    public int LeaseSeconds { get; }
    public int MaxAttempts { get; }

    /// <summary>Called (under the store's lock) when verification finds a host to be the odd one out.</summary>
    public Action<string, string>? OnSuspect { get; set; }

    public ComputeStore(string data, int leaseSeconds, int maxAttempts)
    {
        _data = data;
        LeaseSeconds = leaseSeconds;
        MaxAttempts = maxAttempts;
        Directory.CreateDirectory(Path.Combine(_data, "blobs"));
        Directory.CreateDirectory(Path.Combine(_data, "jobs"));
        Load();
    }

    private static long Now => Environment.TickCount64;

    // ---- Recovery ----------------------------------------------------------------------------------------------------

    private void Load()
    {
        foreach (string dir in Directory.GetDirectories(Path.Combine(_data, "jobs")).Order(StringComparer.Ordinal))
        {
            string recordPath = Path.Combine(dir, "job.json");
            if (!File.Exists(recordPath)) continue;   // a submission that never finished writing: nothing was promised
            SubmitRecord record = JsonSerializer.Deserialize<SubmitRecord>(File.ReadAllBytes(recordPath), ComputeProtocol.Json)
                ?? throw new InvalidDataException(recordPath + " is empty.");
            JobContract contract = JobContract.FromJson(record.Contract);
            Part[] parts = JobPartitions.Cut(record.JobCount, contract.JobsPerPartition).Select(r => new Part(r)).ToArray();
            var job = new Job(record, contract, parts);
            string results = Path.Combine(dir, "results");
            if (Directory.Exists(results))
                foreach (string f in Directory.GetFiles(results, "*.json"))
                {
                    JobResult r = JsonSerializer.Deserialize<JobResult>(File.ReadAllBytes(f), ComputeProtocol.Json)!;
                    job.Results[r.Ordinal] = r;
                }
            string divergent = Path.Combine(dir, "divergent");
            if (Directory.Exists(divergent))
                job.Divergent = Directory.GetFiles(divergent, "*.json").Count(f => !f.EndsWith("-majority.json", StringComparison.Ordinal)
                                                                                   && !f.EndsWith("-unresolved.json", StringComparison.Ordinal));
            string cancelled = Path.Combine(dir, "cancelled.txt");
            if (File.Exists(cancelled)) job.CancelReason = File.ReadAllText(cancelled);
            string sampled = Path.Combine(dir, "sampled.txt");
            if (File.Exists(sampled))
                foreach (string line in File.ReadAllLines(sampled))
                    if (int.TryParse(line, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int o)) job.Sampled.Add(o);
            string votes = Path.Combine(dir, "votes");
            if (Directory.Exists(votes))
                foreach (string f in Directory.GetFiles(votes, "*.json").Order(StringComparer.Ordinal))
                {
                    Vote v = JsonSerializer.Deserialize<Vote>(File.ReadAllBytes(f), ComputeProtocol.Json)!;
                    if (!job.Votes.TryGetValue(v.Result.Ordinal, out List<Vote>? list)) job.Votes[v.Result.Ordinal] = list = [];
                    list.Add(v);
                }
            _jobs[record.JobId] = job;
            _sequence = Math.Max(_sequence, record.Sequence);
            foreach (int o in job.Sampled) Evaluate(job, o, persist: false);
        }
    }

    // ---- Blobs -------------------------------------------------------------------------------------------------------

    private string BlobPath(string sha) => Path.Combine(_data, "blobs", sha);

    /// <summary>Store <paramref name="bytes"/> under their SHA-256 (once).</summary>
    public void PutBlob(string sha, byte[] bytes)
    {
        string path = BlobPath(sha);
        if (File.Exists(path)) return;
        WriteAtomic(path, bytes);
    }

    /// <summary>The bytes stored under <paramref name="sha"/>, checked against it on the way out.</summary>
    public byte[] GetBlob(string sha)
    {
        if (!BatchHash.IsDigest(sha)) throw new ComputeRefusal(400, "invalid", "a blob is named by 64 lower-case hexadecimal digits.");
        string path = BlobPath(sha);
        if (!File.Exists(path)) throw new ComputeRefusal(404, "not-found", "no blob " + sha + ".");
        byte[] bytes = File.ReadAllBytes(path);
        if (Sha(bytes) != sha) throw new ComputeRefusal(500, "corrupt", "the stored blob " + sha + " no longer matches its digest.");
        return bytes;
    }

    internal static string Sha(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    internal static void WriteAtomic(string path, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        using (var fs = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            fs.Write(bytes);
            fs.Flush(true);
        }
        File.Move(temp, path, overwrite: true);
    }

    private static void WriteJson<T>(string path, T value) =>
        WriteAtomic(path, Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value, Indented) + "\n"));

    // ---- Submission --------------------------------------------------------------------------------------------------

    public SubmitResponse Submit(SubmitRequest request) => Submit(request, replayOf: null);

    /// <summary>Phase 6: submit a job again under the same contract, from the files the server already holds. It must
    /// give the same batch hash: the client compares the two when both are complete.</summary>
    public SubmitResponse Replay(string id)
    {
        SubmitRecord r;
        lock (_gate) r = Find(id).Record;
        var files = r.Files.Select(f => new SubmitFile(f.Path, f.Sha256, Convert.ToBase64String(GetBlob(f.Sha256)))).ToList();
        return Submit(new SubmitRequest(r.Name + " (replay)", r.Contract, r.ContractId, r.JobCount, r.StudyCasePath, files, r.Retention, r.Priority), id);
    }

    private SubmitResponse Submit(SubmitRequest request, string? replayOf)
    {
        if (request is null) throw new ComputeRefusal(400, "invalid", "the request body is empty.");
        JobContract contract;
        try { contract = JobContract.FromJson(request.Contract ?? throw new ArgumentException("contract is missing.")); }
        catch (ArgumentException ex) { throw new ComputeRefusal(422, "invalid-contract", ex.Message); }
        if (contract.Id != request.ContractId)
            throw new ComputeRefusal(422, "invalid-contract", "contractId is not the SHA-256 of the contract's canonical form.");
        if (contract.Verb != JobContract.StudyCaseVerb)
            throw new ComputeRefusal(422, "invalid-contract", $"verb '{contract.Verb}' has no compute contract in this version (study-case only).");
        if (contract.PrecisionTier != "A") throw new ComputeRefusal(422, "invalid-contract", "precision tier A only in this version.");
        string retention = request.Retention ?? "exploratory";
        if (retention is not ("exploratory" or "acceptance")) throw new ComputeRefusal(422, "invalid", "retention must be exploratory or acceptance.");
        if (retention == "acceptance" && contract.VerificationPolicy == "none")
            throw new ComputeRefusal(422, "invalid-contract", "acceptance work is never unverified: submit it with verification sample-2pc or full.");
        string priority = request.Priority ?? "normal";
        if (priority is not ("low" or "normal" or "high")) throw new ComputeRefusal(422, "invalid", "priority must be low, normal or high.");
        if (request.JobCount is < 1 or > 10_000_000) throw new ComputeRefusal(422, "invalid", "jobCount must be 1 to 10,000,000.");
        if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Length > 200) throw new ComputeRefusal(422, "invalid", "name must be 1 to 200 characters.");
        if (!ComputeProtocol.IsSafeRelativePath(request.StudyCasePath)) throw new ComputeRefusal(422, "invalid", "studyCasePath is not a safe relative path.");
        if (request.Files is null || request.Files.Count == 0) throw new ComputeRefusal(422, "invalid", "a job has no files.");

        var files = new List<PackageFile>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var decoded = new List<(string Sha, byte[] Bytes)>();
        foreach (SubmitFile f in request.Files)
        {
            if (!ComputeProtocol.IsSafeRelativePath(f.Path)) throw new ComputeRefusal(422, "invalid", $"file path '{f.Path}' is not a safe relative path.");
            if (!seen.Add(f.Path)) throw new ComputeRefusal(422, "invalid", $"file '{f.Path}' is given twice.");
            byte[] bytes;
            try { bytes = Convert.FromBase64String(f.ContentBase64 ?? ""); }
            catch (FormatException) { throw new ComputeRefusal(422, "invalid", $"file '{f.Path}' is not valid base64."); }
            if (Sha(bytes) != f.Sha256) throw new ComputeRefusal(422, "invalid", $"file '{f.Path}' does not match its SHA-256.");
            files.Add(new PackageFile(f.Path, f.Sha256));
            decoded.Add((f.Sha256, bytes));
        }
        PackageFile? study = files.FirstOrDefault(f => f.Path == request.StudyCasePath)
            ?? throw new ComputeRefusal(422, "invalid", "the study case file is not among the files.");
        if (study.Sha256 != contract.StudyCaseSha256)
            throw new ComputeRefusal(422, "invalid-contract", "the study case file's SHA-256 is not the contract's model.studyCase.");

        foreach ((string sha, byte[] bytes) in decoded) PutBlob(sha, bytes);
        lock (_gate)
        {
            long sequence = ++_sequence;
            string id = DateTime.UtcNow.ToString("yyyyMMdd'T'HHmmss'Z'", System.Globalization.CultureInfo.InvariantCulture) + "-" +
                        Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(4));
            // The keyed sample's seed is drawn here, by the server, and published with the evidence afterwards.
            string? seed = contract.EffectivePerMille > 0 ? Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32)) : null;
            var record = new SubmitRecord("gridsim-compute-job/1", id, sequence, request.Name, request.Contract!, request.ContractId,
                request.JobCount, request.StudyCasePath, files,
                DateTime.UtcNow.ToString("O", System.Globalization.CultureInfo.InvariantCulture), seed, retention, priority, replayOf);
            WriteJson(Path.Combine(_data, "jobs", id, "job.json"), record);
            Part[] parts = JobPartitions.Cut(request.JobCount, contract.JobsPerPartition).Select(r => new Part(r)).ToArray();
            _jobs[id] = new Job(record, contract, parts);
            return new SubmitResponse(id, request.ContractId, request.JobCount, parts.Length);
        }
    }

    // ---- Status, results, evidence, cancel ---------------------------------------------------------------------------

    private static int Rank(string? priority) => priority switch { "high" => 0, "low" => 2, _ => 1 };

    private Job Find(string id) =>
        _jobs.TryGetValue(id, out Job? job) ? job : throw new ComputeRefusal(404, "not-found", "no job " + id + ".");

    private static string StateOf(Job job, out string? reason)
    {
        reason = null;
        if (job.Cancelled) { reason = job.CancelReason; return "cancelled"; }
        bool pendingVerify = job.VerifyParts.Any(p => !p.Answered && !p.Failed);
        if (job.Results.Count == job.Record.JobCount && !pendingVerify)
        {
            if (job.Unresolved.Count > 0)
            {
                reason = $"{job.Unresolved.Count} job(s) gave three different answers on three hosts (first: job {job.Unresolved.Min}); the contract itself is suspect";
                return "unresolved";
            }
            if (!job.VerifyParts.Any(p => p.Failed)) return "completed";
        }
        Part? failed = job.AllParts.FirstOrDefault(p => p.Failed);
        if (failed is not null && job.AllParts.All(p => p.Failed || job.Done(p)))
        {
            reason = $"{(failed.VerifyOrdinal is null ? "partition" : "verification of job")} {(failed.VerifyOrdinal?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? failed.Range.ToString())} failed {failed.Attempts} times: {failed.LastReason}";
            return "failed";
        }
        if (job.Results.Count == job.Record.JobCount) return "verifying";
        return job.Results.Count > 0 || job.Parts.Any(p => p.LeaseId is not null) ? "running" : "queued";
    }

    private static JobStatus StatusOf(Job job)
    {
        string state = StateOf(job, out string? reason);
        string? batch = state == "completed" ? BatchHash.Of(job.Results.Values.Select(r => new JobResultHash(r.Ordinal, r.ResultSha256))) : null;
        if (reason is null && job.AllParts.FirstOrDefault(p => p.Failed) is Part f)
            reason = $"partition {f.Range} failed {f.Attempts} times: {f.LastReason}";
        return new JobStatus(job.Record.JobId, job.Record.Name, state, job.Record.ContractId, job.Record.JobCount, job.Parts.Length,
            job.Parts.Count(job.Done), job.AllParts.Count(p => p.LeaseId is not null), job.AllParts.Count(p => p.Failed),
            job.Results.Count, job.Divergent, batch, reason,
            job.Contract.VerificationPolicy, job.Sampled.Count, job.Verified.Count, job.VerifyParts.Count(p => !p.Answered && !p.Failed),
            job.Unresolved.Count, job.Record.Retention ?? "exploratory", job.Record.Priority ?? "normal", job.Record.ReplayOf);
    }

    public JobStatus Status(string id) { lock (_gate) { Sweep(); return StatusOf(Find(id)); } }

    public List<JobStatus> List() { lock (_gate) { Sweep(); return _jobs.Values.OrderBy(j => j.Record.Sequence).Select(StatusOf).ToList(); } }

    public JobResults Results(string id)
    {
        lock (_gate)
        {
            Job job = Find(id);
            string state = StateOf(job, out _);
            if (state != "completed")
                throw new ComputeRefusal(409, "conflict", $"job {id} is {state}: only a completed job's results are handed over, never a part of them.");
            List<JobResult> jobs = job.Results.Values.ToList();
            return new JobResults(id, job.Record.Contract, job.Record.ContractId, job.Record.JobCount,
                BatchHash.Of(jobs.Select(r => new JobResultHash(r.Ordinal, r.ResultSha256))), jobs);
        }
    }

    public JobEvidence Evidence(string id)
    {
        lock (_gate)
        {
            Job job = Find(id);
            var divergences = new List<VerificationRecord>();
            foreach ((int o, string decision) in job.Decisions)
                divergences.Add(new VerificationRecord(o, job.Votes[o].Select(v => new VoteRecord(v.Host, v.Result.ResultSha256)).ToList(),
                    decision, job.Results.TryGetValue(o, out JobResult? r) && decision != "unresolved" ? r.ResultSha256 : null));
            // Which host's answer each accepted result is (the first host whose vote matches it).
            var shares = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (JobResult r in job.Results.Values)
            {
                string host = job.Votes.TryGetValue(r.Ordinal, out List<Vote>? vs) ? vs.First(v => v.Result.ResultSha256 == r.ResultSha256).Host : "unknown";
                shares[host] = shares.GetValueOrDefault(host) + 1;
            }
            var suspects = job.Decisions.Keys.SelectMany(o => OddHosts(job.Votes[o])).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
            return new JobEvidence(id, job.Record.ContractId, job.Contract.VerificationPolicy, job.Contract.EffectivePerMille, job.Record.Seed,
                job.Sampled.Count, job.Verified.Count, job.Decisions.Count, job.Unresolved.Count, divergences,
                shares.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => new HostShare(kv.Key, kv.Value)).ToList(), suspects);
        }
    }

    public JobStatus Cancel(string id, string? reason)
    {
        lock (_gate)
        {
            Job job = Find(id);
            if (!job.Cancelled && StateOf(job, out _) is not ("completed" or "failed" or "unresolved"))
            {
                string text = string.IsNullOrWhiteSpace(reason) ? "cancelled" : reason.Trim();
                File.WriteAllText(Path.Combine(_data, "jobs", id, "cancelled.txt"), text);
                job.CancelReason = text;
                foreach (Part p in job.AllParts) p.LeaseId = null;
                foreach (ActiveLease l in _leases.Values.Where(l => l.Job == job)) l.Live = false;
            }
            return StatusOf(job);
        }
    }

    // ---- Leases ------------------------------------------------------------------------------------------------------

    /// <summary>Expire leases past their deadline: the partition returns to the queue, or fails when it has used every
    /// attempt.</summary>
    private void Sweep()
    {
        long now = Now;
        foreach (ActiveLease l in _leases.Values)
            if (l.Live && now > l.ExpiresMs) Release(l, "lease expired (no heartbeat)");
    }

    private void Release(ActiveLease lease, string reason)
    {
        lease.Live = false;
        if (lease.Part.LeaseId != lease.Id) return;
        lease.Part.LeaseId = null;
        if (lease.Job.Done(lease.Part)) return;
        lease.Part.LastReason = reason;
        if (lease.Part.Attempts >= MaxAttempts) lease.Part.Failed = true;
    }

    /// <summary>Give <paramref name="host"/> work: first a verification it may answer (it has not answered for that job),
    /// then an ordinary partition. <paramref name="eligible"/> says whether the host may run a contract at all (its
    /// bit-identity class, when the server requires one).</summary>
    public Lease? Claim(ClaimRequest request, string host, Func<JobContract, bool>? eligible = null)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.Client) || request.Client.Length > 100)
            throw new ComputeRefusal(400, "invalid", "a claim names its client in 1 to 100 characters.");
        lock (_gate)
        {
            Sweep();
            // Priority orders the queue (high, normal, low), then submission order; it never takes back a running lease.
            foreach (Job job in _jobs.Values.OrderBy(j => Rank(j.Record.Priority)).ThenBy(j => j.Record.Sequence))
            {
                if (job.Cancelled) continue;
                // A client runs only a contract made by its own build on its own .NET major: anything else could give other bits.
                if (job.Contract.BuildVersion != request.BuildVersion || job.Contract.DotnetMajor != request.DotnetMajor) continue;
                if (eligible is not null && !eligible(job.Contract)) continue;
                Part? part = job.VerifyParts.FirstOrDefault(p => !p.Failed && !p.Answered && p.LeaseId is null && !p.Excluded.Contains(host))
                             ?? job.Parts.FirstOrDefault(p => !p.Failed && p.LeaseId is null && !job.Done(p));
                if (part is null) continue;
                part.Attempts++;
                string id = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
                part.LeaseId = id;
                int first = part.VerifyOrdinal ?? Enumerable.Range(part.Range.First, part.Range.Count).First(o => !job.Results.ContainsKey(o));
                var leased = new JobRange(first, part.Range.Last);
                _leases[id] = new ActiveLease(id, host, job, part, part.Attempts, Now + LeaseSeconds * 1000L, leased);
                return new Lease(id, job.Record.JobId, part.Attempts, leased.First, leased.Last, job.Record.ContractId,
                    job.Contract.JobsPerPartition, job.Record.StudyCasePath, job.Record.Files, LeaseSeconds,
                    job.Contract.VerificationPolicy, job.Contract.VerificationPolicy == "sample-2pc" ? job.Contract.EffectivePerMille : null);
            }
            return null;
        }
    }

    /// <summary>The lease <paramref name="id"/>, which only the host that holds it may renew, report on or fail.</summary>
    private ActiveLease FindLease(string id, string? host)
    {
        ActiveLease lease = _leases.TryGetValue(id, out ActiveLease? l) ? l : throw new ComputeRefusal(404, "not-found", "no lease " + id + ".");
        if (host is not null && lease.Host != host) throw new ComputeRefusal(403, "forbidden", $"lease {id} belongs to another host.");
        return lease;
    }

    /// <summary>How many live leases <paramref name="host"/> holds.</summary>
    public int LeasesOf(string host) { lock (_gate) return _leases.Values.Count(l => l.Live && l.Host == host); }

    public HeartbeatReply Heartbeat(string leaseId, string? host)
    {
        lock (_gate)
        {
            Sweep();
            ActiveLease lease = FindLease(leaseId, host);
            if (lease.Job.Cancelled) return new HeartbeatReply("cancel");
            if (!lease.Live) return new HeartbeatReply("expired");
            lease.ExpiresMs = Now + LeaseSeconds * 1000L;
            return new HeartbeatReply("ok");
        }
    }

    public void Fail(string leaseId, string? host, string? reason)
    {
        lock (_gate)
        {
            ActiveLease lease = FindLease(leaseId, host);
            if (lease.Live) Release(lease, string.IsNullOrWhiteSpace(reason) ? "the client reported a failure" : reason.Trim());
        }
    }

    /// <summary>A client's results for its lease: every job of the leased range, once each, each COMPLETED, each matching
    /// its digest. For an ordinary partition the first result for a job is kept; a later one with the same digest is
    /// acknowledged; a later one with another digest is never written over the first: it is kept as divergence evidence
    /// (verification, below, is what decides between them). For a verification lease the answer is a vote.</summary>
    public ResultsReply Accept(string leaseId, string? host, ResultsRequest request)
    {
        if (request?.Jobs is null) throw new ComputeRefusal(400, "invalid", "the request body is empty.");
        lock (_gate)
        {
            ActiveLease lease = FindLease(leaseId, host);
            if (lease.Job.Cancelled) throw new ComputeRefusal(409, "conflict", "the job was cancelled.");
            JobRange range = lease.Range;
            if (request.Jobs.Count != range.Count || !request.Jobs.Select(j => j.Ordinal).Order().SequenceEqual(Enumerable.Range(range.First, range.Count)))
                throw new ComputeRefusal(422, "invalid", $"the results must cover jobs {range} once each.");
            return Take(lease, leaseId, request.Jobs, yielded: false);
        }
    }

    /// <summary>Phase 5: a client that yields to its owner hands back the lease with the jobs it finished, which must be
    /// the first jobs of the leased range, in order (possibly none). They are kept like any other results; the rest of the
    /// partition is queued again from the first unfinished job. A yield is not a failure: it uses no attempt.</summary>
    public ResultsReply Release(string leaseId, string? host, ResultsRequest request)
    {
        if (request?.Jobs is null) throw new ComputeRefusal(400, "invalid", "the request body is empty.");
        lock (_gate)
        {
            ActiveLease lease = FindLease(leaseId, host);
            if (lease.Job.Cancelled) throw new ComputeRefusal(409, "conflict", "the job was cancelled.");
            JobRange range = lease.Range;
            if (request.Jobs.Count > range.Count || !request.Jobs.Select(j => j.Ordinal).Order().SequenceEqual(Enumerable.Range(range.First, request.Jobs.Count)))
                throw new ComputeRefusal(422, "invalid", $"a released lease hands back the first jobs of {range}, in order, once each.");
            return Take(lease, leaseId, request.Jobs, yielded: true);
        }
    }

    private ResultsReply Take(ActiveLease lease, string leaseId, List<UploadedResult> jobs, bool yielded)
    {
        var decoded = new List<(UploadedResult Job, byte[] Bytes)>();
        {
            foreach (UploadedResult j in jobs.OrderBy(j => j.Ordinal))
            {
                if (j.State != "COMPLETED") throw new ComputeRefusal(422, "invalid", $"job {j.Ordinal} is {j.State}, not COMPLETED.");
                if (!ComputeProtocol.IsSafeRelativePath(j.ResultPath) || !j.ResultPath.StartsWith("jobs/", StringComparison.Ordinal))
                    throw new ComputeRefusal(422, "invalid", $"job {j.Ordinal}: resultPath is not a safe path under jobs/.");
                if (string.IsNullOrEmpty(j.Id) || j.Id.Length > 300) throw new ComputeRefusal(422, "invalid", $"job {j.Ordinal}: id is missing.");
                byte[] bytes;
                try { bytes = Convert.FromBase64String(j.ContentBase64 ?? ""); }
                catch (FormatException) { throw new ComputeRefusal(422, "invalid", $"job {j.Ordinal}: content is not valid base64."); }
                if (Sha(bytes) != j.ResultSha256) throw new ComputeRefusal(422, "invalid", $"job {j.Ordinal}: content does not match its SHA-256.");
                decoded.Add((j, bytes));
            }

            Job job = lease.Job;
            string jobDir = Path.Combine(_data, "jobs", job.Record.JobId);
            string voter = lease.Host;
            int accepted = 0, identical = 0, divergent = 0;
            foreach ((UploadedResult j, byte[] bytes) in decoded)
            {
                PutBlob(j.ResultSha256, bytes);
                var result = new JobResult(j.Ordinal, j.Id, j.State, j.ResultPath, j.ResultSha256);
                if (lease.Part.VerifyOrdinal is not null)
                {
                    AddVote(job, voter, result);
                    lease.Part.Answered = true;
                    if (job.Results[j.Ordinal].ResultSha256 == result.ResultSha256) identical++; else divergent++;
                    Evaluate(job, j.Ordinal, persist: true);
                    continue;
                }
                if (job.Results.TryGetValue(j.Ordinal, out JobResult? held))
                {
                    if (held.ResultSha256 == result.ResultSha256) { identical++; continue; }
                    WriteJson(Path.Combine(jobDir, "divergent", $"{j.Ordinal:D9}-{j.ResultSha256}.json"),
                        new { held, other = result, leaseId, attempt = lease.Attempt, host = voter });
                    job.Divergent++;
                    divergent++;
                    continue;
                }
                WriteJson(Path.Combine(jobDir, "results", $"{j.Ordinal:D9}.json"), result);
                job.Results[j.Ordinal] = result;
                AddVote(job, voter, result);
                accepted++;
            }
            if (lease.Part.VerifyOrdinal is null && accepted > 0) Sample(job, new JobRange(lease.Range.First, lease.Range.First + jobs.Count - 1), voter);
            lease.Live = false;
            if (lease.Part.LeaseId == lease.Id) lease.Part.LeaseId = null;
            if (yielded && !job.Done(lease.Part)) lease.Part.Attempts--;
            return new ResultsReply(accepted, identical, divergent);
        }
    }

    // ---- Verification ------------------------------------------------------------------------------------------------

    private void AddVote(Job job, string host, JobResult result)
    {
        if (!job.Votes.TryGetValue(result.Ordinal, out List<Vote>? list)) job.Votes[result.Ordinal] = list = [];
        if (list.Any(v => v.Host == host)) return;
        var vote = new Vote(host, result);
        list.Add(vote);
        WriteJson(Path.Combine(_data, "jobs", job.Record.JobId, "votes", $"{result.Ordinal:D9}-{list.Count:D2}.json"), vote);
    }

    /// <summary>Choose which jobs of a newly returned partition are verified. A host's first partition is verified in
    /// full; after that a job is sampled when HMAC-SHA256(seed, ordinal), read as a 64-bit number, falls below the
    /// contract's share of 2^64. The draw depends only on the seed and the ordinal, so it can be re-derived from the
    /// published seed.</summary>
    private void Sample(Job job, JobRange range, string host)
    {
        int perMille = job.Contract.EffectivePerMille;
        if (perMille == 0 || job.Record.Seed is null) return;
        bool firstOfHost = !_verifiedHosts.Contains(host);
        byte[] key = Convert.FromHexString(job.Record.Seed);
        var chosen = new List<int>();
        for (int o = range.First; o <= range.Last; o++)
            if (firstOfHost || perMille >= 1000 || Drawn(key, o, perMille)) chosen.Add(o);
        if (chosen.Count == 0) return;
        File.AppendAllLines(Path.Combine(_data, "jobs", job.Record.JobId, "sampled.txt"),
            chosen.Select(o => o.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        foreach (int o in chosen)
        {
            job.Sampled.Add(o);
            Evaluate(job, o, persist: true);
        }
    }

    internal static bool Drawn(byte[] key, int ordinal, int perMille)
    {
        Span<byte> message = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(message, ordinal);
        ulong x = BinaryPrimitives.ReadUInt64BigEndian(HMACSHA256.HashData(key, message));
        return x < (ulong)(perMille * (double)(ulong.MaxValue / 1000UL));
    }

    /// <summary>Where a sampled job stands, from its votes: one vote asks for a second host; two equal votes verify it; two
    /// different ask for a third; three decide by majority or leave it unresolved.</summary>
    private void Evaluate(Job job, int ordinal, bool persist)
    {
        if (job.Decisions.ContainsKey(ordinal) || job.Verified.Contains(ordinal)) return;
        List<Vote> votes = job.Votes.GetValueOrDefault(ordinal) ?? [];
        if (votes.Count == 0) return;   // the job has not run yet; it is sampled when its partition returns
        bool pending = job.VerifyParts.Any(p => p.VerifyOrdinal == ordinal && !p.Answered && !p.Failed);
        if (votes.Count == 1)
        {
            if (!pending) job.VerifyParts.Add(new Part(new JobRange(ordinal, ordinal), ordinal, votes.Select(v => v.Host)));
            return;
        }
        if (votes.Count == 2 && votes[0].Result.ResultSha256 == votes[1].Result.ResultSha256)
        {
            job.Verified.Add(ordinal);
            _verifiedHosts.Add(votes[0].Host);
            return;
        }
        if (votes.Count == 2)
        {
            if (!pending) job.VerifyParts.Add(new Part(new JobRange(ordinal, ordinal), ordinal, votes.Select(v => v.Host)));
            if (persist)
            {
                job.Divergent++;
                WriteJson(Path.Combine(_data, "jobs", job.Record.JobId, "divergent", $"{ordinal:D9}-mismatch.json"), votes);
            }
            return;
        }
        IGrouping<string, Vote>? majority = votes.GroupBy(v => v.Result.ResultSha256).FirstOrDefault(g => g.Count() >= 2);
        string jobDir = Path.Combine(_data, "jobs", job.Record.JobId);
        if (majority is null)
        {
            job.Unresolved.Add(ordinal);
            job.Decisions[ordinal] = "unresolved";
            if (persist) WriteJson(Path.Combine(jobDir, "divergent", $"{ordinal:D9}-unresolved.json"), votes);
            return;
        }
        job.Decisions[ordinal] = "majority";
        job.Verified.Add(ordinal);
        JobResult agreed = majority.First().Result;
        if (job.Results[ordinal].ResultSha256 != agreed.ResultSha256)
        {
            // The first answer was the odd one out: the answer two hosts agree on replaces it; both stay as evidence.
            job.Results[ordinal] = agreed;
            if (persist) WriteJson(Path.Combine(jobDir, "results", $"{ordinal:D9}.json"), agreed);
        }
        if (persist)
        {
            WriteJson(Path.Combine(jobDir, "divergent", $"{ordinal:D9}-majority.json"), votes);
            foreach (string odd in OddHosts(votes)) OnSuspect?.Invoke(odd, $"job {job.Record.JobId} #{ordinal}: its answer differed from two other hosts'");
        }
    }

    private static IEnumerable<string> OddHosts(List<Vote> votes)
    {
        IGrouping<string, Vote>? majority = votes.GroupBy(v => v.Result.ResultSha256).FirstOrDefault(g => g.Count() >= 2);
        return majority is null ? [] : votes.Where(v => v.Result.ResultSha256 != majority.Key).Select(v => v.Host);
    }
}
