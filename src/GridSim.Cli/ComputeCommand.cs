using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GridSim.Core.Analysis.PlanningStudies;
using GridSim.Core.Compute;

namespace GridSim.Cli;

/// <summary>
/// Compute service phase 1 (technical ch. 50): <c>gridsim compute submit | status | fetch | cancel</c>. The CLI only
/// submits a study case to a <c>GridSim.Compute.Server</c> and pulls its results; the server queues and stores, and
/// <c>GridSim.Compute.Client</c> processes compute. <c>fetch</c> writes the job results and a <c>batch.json</c> byte-identical
/// to a standalone <c>study-case</c> run of the same study on the same build.
/// </summary>
internal static class ComputeCommand
{
    private const string Usage =
        "usage: gridsim compute submit <study-case.json> [--partition N] [--name <text>] [--verify none|sample-2pc|full] [--sample-per-mille 20]\n" +
        "                              [--retention exploratory|acceptance] [--priority low|normal|high] [--wait] [--server <url>] [--token-file <file>]\n" +
        "       gridsim compute replay <job> [--wait] [--server <url>] [--token-file <file>]\n" +
        "       gridsim compute status [<job>] [--wait] [--server <url>] [--token-file <file>]\n" +
        "       gridsim compute fetch <job> --out <dir> [--server <url>] [--token-file <file>]\n" +
        "       gridsim compute cancel <job> [--reason <text>] [--server <url>] [--token-file <file>]\n" +
        "       gridsim compute hosts [list | drain <host> | resume <host> | remove <host> | enrol [--enrol-minutes 60]] [--server <url>] [--token-file <file>]\n" +
        "       gridsim compute hosts commission <host> --references <refs.json> [--set all] [--repeat 25] [--duration-seconds 1800]\n" +
        "       (an https server also needs --ca <ca.pem> or GRIDSIM_COMPUTE_CA)";

    private const string DefaultServer = "http://127.0.0.1:8470";

    private static readonly JsonSerializerOptions IndentedJson = new(ComputeProtocol.Json) { WriteIndented = true };

    private sealed class Refused(int exit, string message) : Exception(message)
    {
        public int Exit { get; } = exit;
    }

    private sealed record Options(string Action, string? Target, Dictionary<string, string> Values, HashSet<string> Switches, string? Second = null);

    public static int Run(List<string> arguments, string root)
    {
        if (!TryParse(arguments, out Options? o, out string? why))
        {
            Console.Error.WriteLine($"error: compute: {why}.");
            Console.Error.WriteLine(Usage);
            return CliExit.Usage;
        }
        try
        {
            using HttpClient http = Client(o!);
            return o!.Action switch
            {
                "submit" => Submit(http, o, root),
                "status" => Status(http, o),
                "fetch" => Fetch(http, o),
                "hosts" => Hosts(http, o),
                "replay" => Replay(http, o),
                _ => Cancel(http, o)
            };
        }
        catch (Refused r)
        {
            Console.Error.WriteLine("compute: " + r.Message);
            return r.Exit;
        }
        catch (HttpRequestException ex)
        {
            Console.Error.WriteLine("compute: the server cannot be reached: " + ex.Message);
            return CliExit.InputError;
        }
        catch (TaskCanceledException)
        {
            Console.Error.WriteLine("compute: the server did not answer in time.");
            return CliExit.InputError;
        }
        catch (Exception ex) when (ex is PlanningManifestException or InvalidDataException or IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException
                                       or JsonException or ArgumentException or InvalidOperationException or KeyNotFoundException)
        {
            Console.Error.WriteLine("compute: " + CliExit.UserMessage(ex));
            return CliExit.CaseLoadFailure(ex);
        }
    }

    // ---- Arguments ---------------------------------------------------------------------------------------------------

    private static readonly Dictionary<string, string[]> ValueFlags = new(StringComparer.Ordinal)
    {
        ["submit"] = ["--partition", "--name", "--verify", "--sample-per-mille", "--retention", "--priority", "--server", "--token-file", "--ca"],
        ["replay"] = ["--server", "--token-file", "--ca"],
        ["status"] = ["--server", "--token-file", "--ca"],
        ["fetch"] = ["--out", "--server", "--token-file", "--ca"],
        ["cancel"] = ["--reason", "--server", "--token-file", "--ca"],
        ["hosts"] = ["--enrol-minutes", "--references", "--set", "--repeat", "--duration-seconds", "--server", "--token-file", "--ca"],
    };

    private static readonly Dictionary<string, string[]> SwitchFlags = new(StringComparer.Ordinal)
    {
        ["submit"] = ["--wait"], ["status"] = ["--wait"], ["fetch"] = [], ["cancel"] = [], ["hosts"] = [], ["replay"] = ["--wait"],
    };

    private static bool TryParse(List<string> a, out Options? options, out string? why)
    {
        options = null;
        why = null;
        if (a.Count < 2) { why = "an action is required: submit, status, fetch, cancel, replay or hosts"; return false; }
        string action = a[1].ToLowerInvariant();
        if (!ValueFlags.ContainsKey(action)) { why = $"'{a[1]}' is not an action (submit, status, fetch, cancel, replay or hosts)"; return false; }
        string? target = null, second = null;
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        var switches = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 2; i < a.Count; i++)
        {
            string t = a[i];
            if (!t.StartsWith("--", StringComparison.Ordinal))
            {
                if (target is null) target = t;
                else if (action == "hosts" && second is null) second = t;
                else { why = $"'{t}' is extra (one {(action == "submit" ? "study-case file" : action == "hosts" ? "host" : "job")} only)"; return false; }
                continue;
            }
            if (SwitchFlags[action].Contains(t))
            {
                if (!switches.Add(t)) { why = $"{t} was given twice"; return false; }
                continue;
            }
            if (!ValueFlags[action].Contains(t))
            {
                why = $"{t} is not an option of compute {action} (it takes {string.Join(", ", ValueFlags[action].Concat(SwitchFlags[action]))})";
                return false;
            }
            if (i + 1 >= a.Count || a[i + 1].StartsWith("--", StringComparison.Ordinal)) { why = $"{t} expected a value but none was given"; return false; }
            if (values.ContainsKey(t)) { why = $"{t} was given twice"; return false; }
            values[t] = a[++i];
        }
        if (action is "submit" or "fetch" or "cancel" or "replay" && target is null)
        { why = action == "submit" ? "compute submit needs the study-case file" : $"compute {action} needs the job id"; return false; }
        if (action == "fetch" && !values.ContainsKey("--out")) { why = "compute fetch needs --out <dir>"; return false; }
        if (values.TryGetValue("--partition", out string? p) &&
            (!int.TryParse(p, NumberStyles.None, CultureInfo.InvariantCulture, out int n) || n is < 1 or > JobPartitions.MaxJobsPerPartition))
        { why = $"--partition expected a whole number from 1 to {JobPartitions.MaxJobsPerPartition} but got '{p}'"; return false; }
        if (target is not null && action is not ("submit" or "hosts") && !IsJobId(target)) { why = $"'{target}' is not a job id"; return false; }
        if (values.TryGetValue("--verify", out string? vp) && vp is not ("none" or "sample-2pc" or "full"))
        { why = $"--verify expected none, sample-2pc or full but got '{vp}'"; return false; }
        if (values.TryGetValue("--sample-per-mille", out string? spm))
        {
            if (vp != "sample-2pc") { why = "--sample-per-mille goes with --verify sample-2pc"; return false; }
            if (!int.TryParse(spm, NumberStyles.None, CultureInfo.InvariantCulture, out int spmn) || spmn is < 1 or > 999)
            { why = $"--sample-per-mille expected a whole number from 1 to 999 but got '{spm}'"; return false; }
        }
        if (values.TryGetValue("--priority", out string? pr) && pr is not ("low" or "normal" or "high"))
        { why = $"--priority expected low, normal or high but got '{pr}'"; return false; }
        if (values.TryGetValue("--retention", out string? rt) && rt is not ("exploratory" or "acceptance"))
        { why = $"--retention expected exploratory or acceptance but got '{rt}'"; return false; }
        if (action == "hosts")
        {
            target ??= "list";
            if (target is not ("list" or "drain" or "resume" or "remove" or "enrol" or "commission")) { why = $"'{target}' is not a hosts action (list, drain, resume, remove, enrol or commission)"; return false; }
            if (target is "drain" or "resume" or "remove" or "commission" && (second is null || !IsJobId(second))) { why = $"compute hosts {target} needs the host's name"; return false; }
            if (target == "commission" && !values.ContainsKey("--references")) { why = "compute hosts commission needs --references <refs.json>"; return false; }
            if (target != "commission" && (values.ContainsKey("--references") || values.ContainsKey("--set") || values.ContainsKey("--repeat") || values.ContainsKey("--duration-seconds")))
            { why = "--references, --set, --repeat and --duration-seconds apply to compute hosts commission only"; return false; }
            if (values.TryGetValue("--repeat", out string? rp) && (!int.TryParse(rp, NumberStyles.None, CultureInfo.InvariantCulture, out int rpn) || rpn is < 1 or > 100_000))
            { why = $"--repeat expected a whole number from 1 to 100000 but got '{rp}'"; return false; }
            if (values.TryGetValue("--duration-seconds", out string? ds) && (!int.TryParse(ds, NumberStyles.None, CultureInfo.InvariantCulture, out int dsn) || dsn > 604_800))
            { why = $"--duration-seconds expected a whole number from 0 to 604800 but got '{ds}'"; return false; }
            if (target is "list" or "enrol" && second is not null) { why = $"'{second}' is extra"; return false; }
            if (values.ContainsKey("--enrol-minutes") && target != "enrol") { why = "--enrol-minutes applies to compute hosts enrol only"; return false; }
            if (values.TryGetValue("--enrol-minutes", out string? m) && (!int.TryParse(m, NumberStyles.None, CultureInfo.InvariantCulture, out int mm) || mm is < 1 or > 10_080))
            { why = $"--enrol-minutes expected a whole number from 1 to 10080 but got '{m}'"; return false; }
        }
        options = new Options(action, target, values, switches, second);
        return true;
    }

    private static bool IsJobId(string s) => s.Length is > 0 and <= 64 && s.All(c => char.IsAsciiLetterOrDigit(c) || c == '-');

    // ---- The connection ----------------------------------------------------------------------------------------------

    private static HttpClient Client(Options o)
    {
        string server = o.Values.GetValueOrDefault("--server") ?? Environment.GetEnvironmentVariable("GRIDSIM_COMPUTE_URL") ?? DefaultServer;
        if (!Uri.TryCreate(server.EndsWith('/') ? server : server + "/", UriKind.Absolute, out Uri? uri) || uri.Scheme is not ("http" or "https")
            || !IPAddress.TryParse(uri.Host.Trim('[', ']'), out IPAddress? address))
            throw new Refused(CliExit.Usage, $"--server expected http://127.0.0.1:<port> or https://<address>:<port> with a numeric address, not '{server}'.");
        bool secure = uri.Scheme == "https";
        // Plain http only on loopback; https on loopback or a private-network address; a public address never.
        if (ComputeNetwork.Refusal(address, allowLan: secure) is string refusal)
            throw new Refused(CliExit.Usage, "--server: " + refusal + (secure ? "." : " (a private-network server is reached over https)."));
        string? tokenFile = o.Values.GetValueOrDefault("--token-file") ?? Environment.GetEnvironmentVariable("GRIDSIM_COMPUTE_TOKEN_FILE");
        if (tokenFile is null)
            throw new Refused(CliExit.Usage, "a token is required: give --token-file <file> (the server's user.token) or set GRIDSIM_COMPUTE_TOKEN_FILE.");
        string token = GridSim.Core.IO.InputFile.ReadAllText(tokenFile).Trim();
        if (!ComputeProtocol.IsToken(token)) throw new Refused(CliExit.InputError, $"{tokenFile} does not hold a token (64 lower-case hex digits).");
        var handler = new HttpClientHandler();
        string? caFile = o.Values.GetValueOrDefault("--ca") ?? Environment.GetEnvironmentVariable("GRIDSIM_COMPUTE_CA");
        if (secure)
        {
            if (caFile is null) throw new Refused(CliExit.Usage, "an https server needs the site authority: give --ca <ca.pem> or set GRIDSIM_COMPUTE_CA.");
            System.Security.Cryptography.X509Certificates.X509Certificate2 authority = ComputePki.Load(GridSim.Core.IO.InputFile.ReadAllText(caFile));
            // The server must present a certificate issued by the site authority for the address dialled; no system root counts.
            handler.ServerCertificateCustomValidationCallback = (_, cert, _, errors) =>
                cert is not null && (errors & System.Net.Security.SslPolicyErrors.RemoteCertificateNameMismatch) == 0
                && ComputePki.IsIssuedBy(cert, authority, clientAuth: false);
        }
        else if (o.Values.ContainsKey("--ca")) throw new Refused(CliExit.Usage, "--ca applies to an https server only.");
        var http = new HttpClient(handler) { BaseAddress = uri, Timeout = TimeSpan.FromMinutes(10) };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return http;
    }

    private static T Read<T>(HttpResponseMessage r)
    {
        if (r.IsSuccessStatusCode)
            return r.Content.ReadFromJsonAsync<T>(ComputeProtocol.Json).GetAwaiter().GetResult()
                   ?? throw new InvalidDataException("the server sent an empty answer.");
        string message;
        try { message = r.Content.ReadFromJsonAsync<ErrorBody>(ComputeProtocol.Json).GetAwaiter().GetResult()?.Error.Message ?? r.ReasonPhrase ?? ""; }
        catch (JsonException) { message = r.ReasonPhrase ?? ""; }
        int exit = r.StatusCode switch
        {
            HttpStatusCode.UnprocessableEntity => CliExit.Usage,   // refused by contract, as for an invalid invocation
            HttpStatusCode.Conflict => CliExit.Verdict,
            _ => CliExit.InputError
        };
        throw new Refused(exit, $"the server refused ({(int)r.StatusCode} {r.StatusCode}): {message}");
    }

    private static JobStatus GetStatus(HttpClient http, string job)
    {
        using HttpResponseMessage r = http.GetAsync($"compute/v1/jobs/{job}").GetAwaiter().GetResult();
        return Read<JobStatus>(r);
    }

    private static bool Terminal(JobStatus s) => s.State is "completed" or "failed" or "cancelled";

    private static int ExitOf(JobStatus s) => s.State is "failed" or "cancelled" ? CliExit.Verdict : CliExit.Ok;

    private static JobStatus Wait(HttpClient http, string job)
    {
        int delay = 200;
        JobStatus s = GetStatus(http, job);
        while (!Terminal(s))
        {
            Thread.Sleep(delay);
            delay = Math.Min(delay * 2, 5000);
            s = GetStatus(http, job);
        }
        return s;
    }

    // ---- submit ------------------------------------------------------------------------------------------------------

    private static int Submit(HttpClient http, Options o, string root)
    {
        string studyPath = Path.GetFullPath(o.Target!);
        int partition = o.Values.TryGetValue("--partition", out string? p) ? int.Parse(p, CultureInfo.InvariantCulture) : JobPartitions.DefaultJobsPerPartition;
        StudyCaseCommand.Prepared prepared = StudyCaseCommand.Prepare(studyPath, root);
        string policy = o.Values.GetValueOrDefault("--verify") ?? "none";
        int? perMille = policy == "sample-2pc"
            ? (o.Values.TryGetValue("--sample-per-mille", out string? pm) ? int.Parse(pm, CultureInfo.InvariantCulture) : JobContract.DefaultSamplePerMille)
            : null;
        JobContract contract = JobContract.ForStudyCase(prepared.StudySha, prepared.Bundle, prepared.StudyCase.Groups?.Sha256, partition, policy, perMille);
        string baseDir = Path.GetDirectoryName(studyPath)!;

        // The package: the study case, its groups document and the master case's files, by their paths relative to the
        // study case's folder (the paths the study case itself uses), each with its SHA-256.
        var files = new List<SubmitFile>();
        void Add(string full, string expectedSha)
        {
            string rel = Path.GetRelativePath(baseDir, full).Replace('\\', '/');
            if (!ComputeProtocol.IsSafeRelativePath(rel))
                throw new Refused(CliExit.InputError, $"{full} is not inside the study case's folder (or its name has characters a package cannot carry); this version sends only files under the study case's folder.");
            byte[] bytes = File.ReadAllBytes(full);
            string sha = Convert.ToHexStringLower(SHA256.HashData(bytes));
            if (!string.Equals(sha, expectedSha, StringComparison.OrdinalIgnoreCase)) throw new IOException(full + " changed while the job was being packaged.");
            files.Add(new SubmitFile(rel, sha, Convert.ToBase64String(bytes)));
        }
        Add(studyPath, prepared.StudySha);
        if (prepared.GroupsPath is not null) Add(prepared.GroupsPath, prepared.StudyCase.Groups!.Sha256);
        if (!Directory.Exists(prepared.CasePath))
            throw new Refused(CliExit.InputError, "this version submits a master case that is a native JSON case folder; a v2 case manifest (with imports and schemas) is not sent yet.");
        foreach (PlanningInputFile input in prepared.Inputs) Add(Path.Combine(prepared.CasePath, input.Path), input.Sha256);

        string name = o.Values.GetValueOrDefault("--name") ?? Path.GetFileName(studyPath);
        var request = new SubmitRequest(name, contract.ToJson(), contract.Id, prepared.Expansion.Jobs.Count,
            Path.GetFileName(studyPath), files, o.Values.GetValueOrDefault("--retention"), o.Values.GetValueOrDefault("--priority"));
        SubmitResponse answer;
        using (HttpResponseMessage r = http.PostAsJsonAsync("compute/v1/jobs", request, ComputeProtocol.Json).GetAwaiter().GetResult())
            answer = Read<SubmitResponse>(r);
        Console.WriteLine($"job {answer.JobId}  queued  \"{name}\"");
        Console.WriteLine($"  contract   {answer.ContractId}  ({JobContract.Schema})");
        Console.WriteLine($"  jobs       {answer.JobCount}  partitions {answer.Partitions} ({contract.JobsPerPartition} jobs each)");
        Console.WriteLine($"  files      {files.Count}  ({files.Sum(f => (long)f.ContentBase64.Length * 3 / 4):N0} bytes)");
        if (!o.Switches.Contains("--wait")) return CliExit.Ok;
        JobStatus done = Wait(http, answer.JobId);
        Console.Write(StatusText(done));
        return ExitOf(done);
    }

    // ---- status ------------------------------------------------------------------------------------------------------

    private static string StatusText(JobStatus s)
    {
        var sb = new StringBuilder();
        sb.Append("job ").Append(s.JobId).Append("  ").Append(s.State).Append("  \"").Append(s.Name).Append("\"\n");
        sb.Append("  contract   ").Append(s.ContractId).Append('\n');
        sb.Append("  jobs       ").Append(s.JobsDone).Append(" of ").Append(s.JobCount).Append(" done\n");
        sb.Append("  partitions ").Append(s.PartitionsDone).Append(" of ").Append(s.Partitions).Append(" done, ")
          .Append(s.PartitionsLeased).Append(" running, ").Append(s.PartitionsFailed).Append(" failed\n");
        sb.Append("  divergent  ").Append(s.Divergent).Append('\n');
        sb.Append("  verify     ").Append(s.Verification == "none" ? "none (unverified: no job was re-run on a second host)"
            : $"{s.Verification}: {s.Verified} of {s.Sampled} sampled job(s) verified, {s.Verifying} waiting for another host, {s.Unresolved} unresolved")
          .Append("   retention ").Append(s.Retention).Append("   priority ").Append(s.Priority).Append('\n');
        if (s.ReplayOf is not null) sb.Append("  replay of ").Append(s.ReplayOf).Append('\n');
        if (s.BatchSha256 is not null) sb.Append("  batch      ").Append(s.BatchSha256).Append('\n');
        if (s.Reason is not null) sb.Append("  reason     ").Append(s.Reason).Append('\n');
        return sb.ToString();
    }

    private static int Status(HttpClient http, Options o)
    {
        if (o.Target is null)
        {
            if (o.Switches.Contains("--wait")) throw new Refused(CliExit.Usage, "--wait needs a job id.");
            List<JobStatus> all;
            using (HttpResponseMessage r = http.GetAsync("compute/v1/jobs").GetAwaiter().GetResult()) all = Read<List<JobStatus>>(r);
            if (all.Count == 0) Console.WriteLine("no jobs");
            foreach (JobStatus s in all)
                Console.WriteLine($"{s.JobId}  {s.State,-9}  {s.JobsDone}/{s.JobCount} jobs  \"{s.Name}\"");
            return CliExit.Ok;
        }
        JobStatus status = o.Switches.Contains("--wait") ? Wait(http, o.Target) : GetStatus(http, o.Target);
        Console.Write(StatusText(status));
        return ExitOf(status);
    }

    // ---- fetch -------------------------------------------------------------------------------------------------------

    private static int Fetch(HttpClient http, Options o)
    {
        string outDir = Path.GetFullPath(o.Values["--out"]);
        if (File.Exists(outDir) || (Directory.Exists(outDir) && Directory.EnumerateFileSystemEntries(outDir).Any()))
            throw new Refused(CliExit.InputError, "--out must be a new or empty folder.");
        JobResults results;
        using (HttpResponseMessage r = http.GetAsync($"compute/v1/jobs/{o.Target}/results").GetAwaiter().GetResult())
            results = Read<JobResults>(r);
        JobContract contract = JobContract.FromJson(results.Contract);
        if (contract.Id != results.ContractId) throw new InvalidDataException("the server's contract does not match its contract id.");
        if (results.Jobs.Count != results.JobCount || !results.Jobs.Select(j => j.Ordinal).SequenceEqual(Enumerable.Range(1, results.JobCount)))
            throw new InvalidDataException("the server's results do not cover every job once, in order.");

        // Download everything first and check every byte against its digest; nothing is written unless all of it checks.
        var downloaded = new List<(JobResult Job, byte[] Bytes)>();
        foreach (JobResult j in results.Jobs)
        {
            if (!ComputeProtocol.IsSafeRelativePath(j.ResultPath) || !BatchHash.IsDigest(j.ResultSha256))
                throw new InvalidDataException($"job {j.Ordinal}'s result path or digest is malformed.");
            byte[] bytes = http.GetByteArrayAsync($"compute/v1/blobs/{j.ResultSha256}").GetAwaiter().GetResult();
            if (Convert.ToHexStringLower(SHA256.HashData(bytes)) != j.ResultSha256)
                throw new InvalidDataException($"job {j.Ordinal}'s downloaded result does not match its SHA-256.");
            downloaded.Add((j, bytes));
        }
        string batch = StudyCaseCommand.BatchText(contract, results.JobCount, new JobRange(1, results.JobCount),
            results.Jobs.Select(j => new StudyCaseCommand.BatchEntry(j.Ordinal, j.Id, j.State, j.ResultSha256)).ToList());
        string recomputed = BatchHash.Of(results.Jobs.Select(j => new JobResultHash(j.Ordinal, j.ResultSha256)));
        if (recomputed != results.BatchSha256) throw new InvalidDataException("the server's batch hash does not match its results.");

        Directory.CreateDirectory(outDir);
        foreach ((JobResult j, byte[] bytes) in downloaded)
        {
            string path = Path.Combine(outDir, j.ResultPath.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            PlanningStudyCommand.SeamWriteNew(path, bytes);
        }
        PlanningStudyCommand.SeamWriteNew(Path.Combine(outDir, "batch.json"), batch);
        if (contract.VerificationPolicy != "none")
        {
            // A verified job also carries its verification record; an unverified one writes exactly a standalone run's files.
            JobEvidence evidence;
            using (HttpResponseMessage r = http.GetAsync($"compute/v1/jobs/{o.Target}/evidence").GetAwaiter().GetResult()) evidence = Read<JobEvidence>(r);
            PlanningStudyCommand.SeamWriteNew(Path.Combine(outDir, "evidence.json"),
                JsonSerializer.Serialize(evidence, IndentedJson) + "\n");
            Console.WriteLine($"  evidence   {evidence.Policy}: {evidence.Verified} of {evidence.Sampled} sampled verified, {evidence.Divergent} divergent, " +
                              $"{evidence.Unresolved} unresolved; seed {evidence.Seed?[..16]}");
        }
        Console.WriteLine($"job {results.JobId}: {results.JobCount} job result(s) written to {outDir}");
        Console.WriteLine($"  contract   {results.ContractId}");
        Console.WriteLine($"  batch      {recomputed}  (recomputed from the downloaded bytes: match)");
        return CliExit.Ok;
    }

    // ---- replay -----------------------------------------------------------------------------------------------------

    /// <summary>Phase 6: run a job again under the same contract from the files the server holds, and with --wait say
    /// whether it reproduced: the same batch hash as the original.</summary>
    private static int Replay(HttpClient http, Options o)
    {
        JobStatus original = GetStatus(http, o.Target!);
        SubmitResponse answer;
        using (HttpResponseMessage r = http.PostAsync($"compute/v1/jobs/{o.Target}/replay", null).GetAwaiter().GetResult()) answer = Read<SubmitResponse>(r);
        Console.WriteLine($"job {answer.JobId}  queued  replay of {o.Target}  contract {answer.ContractId}");
        if (!o.Switches.Contains("--wait")) return CliExit.Ok;
        JobStatus done = Wait(http, answer.JobId);
        if (original.State != "completed") original = Wait(http, o.Target!);
        Console.Write(StatusText(done));
        if (done.State != "completed" || original.State != "completed")
        {
            Console.WriteLine($"replay: not compared: the original is {original.State} and the replay is {done.State}.");
            return CliExit.Verdict;
        }
        bool same = done.BatchSha256 == original.BatchSha256;
        Console.WriteLine(same
            ? $"replay: Reproduced: the same batch hash as job {original.JobId} ({done.BatchSha256})."
            : $"replay: DIFFERS: batch hash {done.BatchSha256}, job {original.JobId} gave {original.BatchSha256}. Investigate: fetch both and compare with gridsim result-diff.");
        return same ? CliExit.Ok : CliExit.Verdict;
    }

    // ---- hosts ------------------------------------------------------------------------------------------------------

    private static int Hosts(HttpClient http, Options o)
    {
        switch (o.Target)
        {
            case "commission":
            {
                ReferenceSetReply set;
                using (var content = new ByteArrayContent(File.ReadAllBytes(o.Values["--references"])))
                using (HttpResponseMessage r = http.PostAsync("compute/v1/references", content).GetAwaiter().GetResult()) set = Read<ReferenceSetReply>(r);
                var request = new CommissionRequest(set.Id, o.Values.GetValueOrDefault("--set") ?? "all",
                    o.Values.TryGetValue("--repeat", out string? rp) ? int.Parse(rp, CultureInfo.InvariantCulture) : 25,
                    o.Values.TryGetValue("--duration-seconds", out string? ds) ? int.Parse(ds, CultureInfo.InvariantCulture) : 1800);
                HostInfo h;
                using (HttpResponseMessage r = http.PostAsJsonAsync($"compute/v1/hosts/{o.Second}/commission", request, ComputeProtocol.Json).GetAwaiter().GetResult())
                    h = Read<HostInfo>(r);
                Console.WriteLine($"{h.Name}  commissioning requested against reference set {set.Id[..16]} ({set.Build}): {h.Commissioning}");
                return CliExit.Ok;
            }
            case "enrol":
            {
                int minutes = o.Values.TryGetValue("--enrol-minutes", out string? m) ? int.Parse(m, CultureInfo.InvariantCulture) : 60;
                EnrolmentReply e;
                using (HttpResponseMessage r = http.PostAsJsonAsync("compute/v1/enrolments", new EnrolmentRequest(minutes), ComputeProtocol.Json).GetAwaiter().GetResult())
                    e = Read<EnrolmentReply>(r);
                Console.WriteLine(e.Token);
                Console.Error.WriteLine($"one-use enrolment token, valid until {e.ExpiresUtc}: start a client once with --enrol <token>.");
                return CliExit.Ok;
            }
            case "list":
            {
                List<HostInfo> all;
                using (HttpResponseMessage r = http.GetAsync("compute/v1/hosts").GetAwaiter().GetResult()) all = Read<List<HostInfo>>(r);
                if (all.Count == 0) Console.WriteLine("no hosts");
                foreach (HostInfo h in all)
                    Console.WriteLine($"{h.Name,-24} {h.State,-9} leases {h.Leases}  last seen {h.LastSeenUtc ?? "never"}  " +
                        (h.Fingerprint is null ? "client token (loopback)" : "certificate " + h.Fingerprint[..16]) +
                        (h.ClassName is not null ? $"  class {h.ClassName} until {h.ClassExpiresUtc}" : "  no class") +
                        (h.Commissioning is not null ? $"  commissioning {h.Commissioning}" : ""));
                return CliExit.Ok;
            }
            default:
            {
                HostInfo h;
                using (HttpResponseMessage r = http.PostAsync($"compute/v1/hosts/{o.Second}/{o.Target}", null).GetAwaiter().GetResult()) h = Read<HostInfo>(r);
                Console.WriteLine($"{h.Name}  {h.State}");
                return CliExit.Ok;
            }
        }
    }

    // ---- cancel ------------------------------------------------------------------------------------------------------

    private static int Cancel(HttpClient http, Options o)
    {
        JobStatus s;
        using (HttpResponseMessage r = http.PostAsJsonAsync($"compute/v1/jobs/{o.Target}/cancel",
                   new FailRequest(o.Values.GetValueOrDefault("--reason") ?? "cancelled from the command line"), ComputeProtocol.Json).GetAwaiter().GetResult())
            s = Read<JobStatus>(r);
        Console.Write(StatusText(s));
        return s.State == "cancelled" ? CliExit.Ok : CliExit.Verdict;
    }
}
