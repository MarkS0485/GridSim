using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using GridSim.Core.Compute;
using GridSim.Core.Integrity;

namespace GridSim.Compute.Server;

/// <summary>
/// The host register, enrolment tokens, reference sets, commissioning and bit-identity classes (technical ch. 50, phases
/// 2 and 4), in <c>&lt;data&gt;/hosts.json</c>, <c>&lt;data&gt;/enrolments/</c> and <c>&lt;data&gt;/references/</c>.
/// A host enrolled over TLS is known by the SHA-256 of its client certificate; a host on a loopback server without TLS
/// by the name it claims under. An enrolment token is stored only as its SHA-256, is used once, and expires.
///
/// <para>A class is earned, never inferred: the host runs <c>gridsim integrity</c> against a reference set the server
/// holds, returns the journal, and the server re-derives the verdict from the journal's digests (its chain, its
/// summary, and every observed digest against the server's own copy of the references). Two passing sessions at least
/// the commissioning gap apart earn the class; it expires.</para>
/// </summary>
internal sealed class HostRegister
{
    private sealed record Session(string Utc, string ReferenceSetId, bool Passed, string? Reason);

    private sealed record HostClass(string Name, string ReferenceSetId, string Build, int Dotnet, string EarnedUtc, string ExpiresUtc);

    private sealed record Commission(string TaskId, string ReferenceSetId, string Set, int Repeat, int DurationSeconds, string RequestedUtc);

    private sealed record Entry(string Name, string? Fingerprint, string State, string? EnrolledUtc,
        List<Session>? Sessions = null, HostClass? Class = null, Commission? Commission = null, string? Reason = null);

    private static readonly JsonSerializerOptions Indented = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private const string TimeFormat = "yyyy-MM-dd'T'HH:mm:ss'Z'";
    private readonly object _gate = new();
    private readonly string _path;
    private readonly string _enrolments;
    private readonly string _references;
    private readonly List<Entry> _hosts;
    private readonly Dictionary<string, string> _lastSeen = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _away = new(StringComparer.Ordinal);

    public int CommissionGapSeconds { get; init; } = 3600;
    public int ClassDays { get; init; } = 90;
    public bool AllowUnsupportedBuild { get; init; }

    public HostRegister(string data)
    {
        _path = Path.Combine(data, "hosts.json");
        _enrolments = Path.Combine(data, "enrolments");
        _references = Path.Combine(data, "references");
        Directory.CreateDirectory(_enrolments);
        Directory.CreateDirectory(_references);
        _hosts = File.Exists(_path)
            ? JsonSerializer.Deserialize<List<Entry>>(File.ReadAllBytes(_path), ComputeProtocol.Json) ?? []
            : [];
    }

    private static string Now() => DateTime.UtcNow.ToString(TimeFormat, CultureInfo.InvariantCulture);

    private static DateTime Parse(string s) =>
        DateTime.ParseExact(s, TimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);

    private void Save() => ComputeStore.WriteAtomic(_path, Encoding.UTF8.GetBytes(JsonSerializer.Serialize(_hosts, Indented) + "\n"));

    /// <summary>True when <paramref name="name"/> can name a host: 1 to 64 letters, digits, <c>-</c>, <c>_</c> or <c>.</c>.</summary>
    public static bool IsHostName(string? name) =>
        name is { Length: > 0 and <= 64 } && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');

    // ---- Enrolment tokens --------------------------------------------------------------------------------------------

    public EnrolmentReply CreateEnrolment(int minutes)
    {
        if (minutes is < 1 or > 10_080) throw new ComputeRefusal(422, "invalid", "an enrolment token lasts 1 to 10080 minutes (a week).");
        string token = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        string text = DateTime.UtcNow.AddMinutes(minutes).ToString(TimeFormat, CultureInfo.InvariantCulture);
        File.WriteAllText(Path.Combine(_enrolments, Hash(token)), text);
        return new EnrolmentReply(token, text);
    }

    /// <summary>Use an enrolment token: true once, while it has not expired; the token is gone afterwards either way.</summary>
    public bool Redeem(string? token)
    {
        if (!ComputeProtocol.IsToken(token)) return false;
        string path = Path.Combine(_enrolments, Hash(token!));
        lock (_gate)
        {
            if (!File.Exists(path)) return false;
            string text = File.ReadAllText(path).Trim();
            File.Delete(path);
            return DateTime.TryParseExact(text, TimeFormat, CultureInfo.InvariantCulture,
                       DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out DateTime expires)
                   && DateTime.UtcNow <= expires;
        }
    }

    private static string Hash(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(token)));

    // ---- Hosts -------------------------------------------------------------------------------------------------------

    /// <summary>Register an enrolled host. A name already held by a host that is not removed is refused.</summary>
    public void Enrol(string name, string fingerprint)
    {
        lock (_gate)
        {
            if (_hosts.Any(h => h.Name == name && h.State != "removed"))
                throw new ComputeRefusal(409, "conflict", $"a host named {name} is already enrolled; remove it first or choose another name.");
            _hosts.RemoveAll(h => h.Name == name);
            _hosts.Add(new Entry(name, fingerprint, "ready", Now()));
            Save();
        }
    }

    /// <summary>The host whose certificate has <paramref name="fingerprint"/>, unless it was removed.</summary>
    public string? HostOf(string fingerprint)
    {
        lock (_gate) return _hosts.FirstOrDefault(h => h.Fingerprint == fingerprint && h.State != "removed")?.Name;
    }

    /// <summary>A loopback client known by its name (the client token is its credential): registered on first sight.</summary>
    public void Known(string name)
    {
        lock (_gate)
        {
            if (_hosts.Any(h => h.Name == name)) return;
            _hosts.Add(new Entry(name, null, "ready", null));
            Save();
        }
    }

    public void Seen(string name) { lock (_gate) _lastSeen[name] = Now(); }

    /// <summary>Phase 5: the client reports its owner present (away) or gone; shown by <c>hosts</c> only.</summary>
    public void Presence(string name, bool away, string? reason)
    {
        lock (_gate)
        {
            if (away) _away[name] = string.IsNullOrWhiteSpace(reason) ? "the owner is present" : reason.Trim();
            else _away.Remove(name);
        }
    }

    /// <summary>True when the host may be given new work: ready (not draining, suspect or removed).</summary>
    public bool Ready(string name)
    {
        lock (_gate) return _hosts.FirstOrDefault(h => h.Name == name)?.State == "ready";
    }

    /// <summary>True when the host holds an unexpired class for this build and .NET major.</summary>
    public bool HasClass(string name, string build, int dotnet)
    {
        lock (_gate)
        {
            HostClass? c = _hosts.FirstOrDefault(h => h.Name == name)?.Class;
            return c is not null && c.Build == build && c.Dotnet == dotnet && Parse(c.ExpiresUtc) > DateTime.UtcNow;
        }
    }

    public HostInfo SetState(string name, string state, string? reason = null)
    {
        lock (_gate)
        {
            int i = _hosts.FindIndex(h => h.Name == name && h.State != "removed");
            if (i < 0) throw new ComputeRefusal(404, "not-found", "no host " + name + ".");
            _hosts[i] = _hosts[i] with { State = state, Reason = reason };
            Save();
            return Info(_hosts[i], 0);
        }
    }

    /// <summary>Verification found the host to be the odd one out: it gets no new work until an administrator resumes it.
    /// It is not condemned: the next step is <c>gridsim integrity</c> on it.</summary>
    public void Suspect(string name, string reason)
    {
        lock (_gate)
        {
            int i = _hosts.FindIndex(h => h.Name == name && h.State is "ready" or "draining");
            if (i < 0) return;
            _hosts[i] = _hosts[i] with { State = "suspect", Reason = reason };
            Save();
        }
    }

    public List<HostInfo> List(Func<string, int> leases)
    {
        lock (_gate) return _hosts.Select(h => Info(h, leases(h.Name))).ToList();
    }

    private HostInfo Info(Entry h, int leases) =>
        new(h.Name, h.Fingerprint, h.State == "ready" && _away.ContainsKey(h.Name) ? "away" : h.State, h.EnrolledUtc, _lastSeen.GetValueOrDefault(h.Name), leases,
            h.Class is HostClass c && Parse(c.ExpiresUtc) > DateTime.UtcNow ? c.Name : null, h.Class?.ExpiresUtc,
            h.Commission is Commission m ? $"requested {m.RequestedUtc}: {m.Set} x{m.Repeat}" +
                $"{(m.DurationSeconds > 0 ? $" + {m.DurationSeconds} s soak" : "")}, {h.Sessions?.Count(s => s.Passed && s.ReferenceSetId == m.ReferenceSetId) ?? 0} of 2 sessions passed" : null);

    // ---- Reference sets ----------------------------------------------------------------------------------------------

    /// <summary>Keep a reference set (checked) under its id; the bytes are also a blob, for clients to fetch by digest.</summary>
    public ReferenceSetReply AddReferences(byte[] bytes, ComputeStore store)
    {
        IntegrityReferences set;
        try { set = IntegrityReferences.Parse(bytes); }
        catch (InvalidDataException ex) { throw new ComputeRefusal(422, "invalid", ex.Message); }
        string sha = ComputeStore.Sha(bytes);
        store.PutBlob(sha, bytes);
        File.WriteAllText(Path.Combine(_references, set.Id + ".sha256"), sha);
        return new ReferenceSetReply(set.Id, sha, set.Build);
    }

    private (IntegrityReferences Set, string Sha) References(string id, ComputeStore store)
    {
        if (!BatchHash.IsDigest(id)) throw new ComputeRefusal(422, "invalid", "a reference set is named by its 64-digit id.");
        string path = Path.Combine(_references, id + ".sha256");
        if (!File.Exists(path)) throw new ComputeRefusal(404, "not-found", "no reference set " + id + ".");
        string sha = File.ReadAllText(path).Trim();
        return (IntegrityReferences.Parse(store.GetBlob(sha)), sha);
    }

    // ---- Commissioning -----------------------------------------------------------------------------------------------

    public HostInfo RequestCommission(string name, CommissionRequest request, ComputeStore store)
    {
        if (request is null) throw new ComputeRefusal(400, "invalid", "the request body is empty.");
        if (request.Set != "all" && !IntegrityWorkloads.Sets.Contains(request.Set))
            throw new ComputeRefusal(422, "invalid", $"'{request.Set}' is not a workload set ({string.Join(", ", IntegrityWorkloads.Sets)} or all).");
        if (request.Repeat is < 1 or > 100_000) throw new ComputeRefusal(422, "invalid", "repeat must be 1 to 100000.");
        if (request.DurationSeconds is < 0 or > 604_800) throw new ComputeRefusal(422, "invalid", "durationSeconds must be 0 to 604800.");
        _ = References(request.ReferenceSetId, store);
        lock (_gate)
        {
            int i = _hosts.FindIndex(h => h.Name == name && h.State != "removed");
            if (i < 0) throw new ComputeRefusal(404, "not-found", "no host " + name + ".");
            var c = new Commission(Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8)), request.ReferenceSetId, request.Set,
                request.Repeat, request.DurationSeconds, Now());
            _hosts[i] = _hosts[i] with { Commission = c, Sessions = [] };
            Save();
            return Info(_hosts[i], 0);
        }
    }

    /// <summary>The commissioning session due for <paramref name="name"/>, or null: none is requested, or the gap since
    /// its last passing session has not yet passed.</summary>
    public CommissionTask? DueCommission(string name, ComputeStore store)
    {
        Commission? c;
        lock (_gate)
        {
            Entry? h = _hosts.FirstOrDefault(x => x.Name == name && x.State != "removed");
            c = h?.Commission;
            if (c is null) return null;
            Session? last = h!.Sessions?.LastOrDefault(s => s.Passed && s.ReferenceSetId == c.ReferenceSetId);
            if (last is not null && (DateTime.UtcNow - Parse(last.Utc)).TotalSeconds < CommissionGapSeconds) return null;
        }
        (_, string sha) = References(c.ReferenceSetId, store);
        return new CommissionTask(c.TaskId, c.ReferenceSetId, sha, c.Set, c.Repeat, c.DurationSeconds, AllowUnsupportedBuild);
    }

    /// <summary>Judge a returned journal from its digests alone, record the session, and grant the class after two passing
    /// sessions the gap apart. A failing session ends the request: the host earns nothing and an administrator decides.</summary>
    public CommissionReply Judge(string name, string taskId, CommissionJournal journal, ComputeStore store)
    {
        Commission c;
        lock (_gate)
        {
            Entry h = _hosts.FirstOrDefault(x => x.Name == name && x.State != "removed") ?? throw new ComputeRefusal(404, "not-found", "no host " + name + ".");
            c = h.Commission is { } m && m.TaskId == taskId ? m : throw new ComputeRefusal(409, "conflict", "no such commissioning task for this host.");
        }
        (IntegrityReferences set, _) = References(c.ReferenceSetId, store);
        string? reason = Verdict(journal, set, c);
        lock (_gate)
        {
            int i = _hosts.FindIndex(x => x.Name == name && x.State != "removed");
            Entry h = _hosts[i];
            var sessions = new List<Session>(h.Sessions ?? []) { new(Now(), c.ReferenceSetId, reason is null, reason) };
            int passed = sessions.Count(s => s.Passed && s.ReferenceSetId == c.ReferenceSetId);
            HostClass? granted = h.Class;
            Commission? still = c;
            if (reason is not null) still = null;
            else if (passed >= 2)
            {
                DateTime earned = DateTime.UtcNow;
                granted = new HostClass("bic-A-" + set.Id[..8], set.Id, set.Build, set.Dotnet,
                    earned.ToString(TimeFormat, CultureInfo.InvariantCulture), earned.AddDays(ClassDays).ToString(TimeFormat, CultureInfo.InvariantCulture));
                still = null;
            }
            _hosts[i] = h with { Sessions = sessions, Class = granted, Commission = still };
            Save();
            bool earnedNow = reason is null && passed >= 2;
            return new CommissionReply(reason is null, reason, passed, earnedNow ? granted!.Name : null, earnedNow ? granted!.ExpiresUtc : null);
        }
    }

    /// <summary>Why the journal does not pass, or null when it does. The host's own verdict is never the authority.</summary>
    private string? Verdict(CommissionJournal j, IntegrityReferences set, Commission c)
    {
        byte[] manifestBytes, runsBytes, summaryBytes;
        try
        {
            manifestBytes = Convert.FromBase64String(j.ManifestBase64 ?? "");
            runsBytes = Convert.FromBase64String(j.RunsBase64 ?? "");
            summaryBytes = Convert.FromBase64String(j.SummaryBase64 ?? "");
        }
        catch (FormatException) { return "the journal is not valid base64"; }
        JsonObject? manifest, summary;
        try
        {
            manifest = JsonNode.Parse(manifestBytes) as JsonObject;
            summary = JsonNode.Parse(summaryBytes) as JsonObject;
        }
        catch (JsonException) { return "the journal's manifest or summary is not JSON"; }
        if (manifest is null || summary is null) return "the journal has no manifest or summary";
        string? Str(JsonObject o, string k) => o[k] is JsonValue v && v.TryGetValue(out string? s) ? s : null;
        if (Str(manifest, "schema") != "gridsim-integrity/1") return "not a gridsim-integrity/1 journal";
        if (Str(manifest, "reference_set") != set.Id) return "the journal was run against another reference set";
        if (Str(manifest, "build") != set.Build) return $"the journal's build {Str(manifest, "build")} is not the reference set's {set.Build}";
        if (Str(manifest, "build_status") != "RELEASE" && !AllowUnsupportedBuild) return "an UNSUPPORTED BUILD cannot earn a class on this server";
        string[] wanted = IntegrityWorkloads.All.Where(w => c.Set == "all" || w.Set == c.Set).Select(w => w.Id).ToArray();
        string[] ran = (manifest["workloads"] as JsonArray)?.Select(n => n?.GetValue<string>() ?? "").ToArray() ?? [];
        if (!ran.SequenceEqual(wanted)) return "the journal did not run the requested workloads";
        ChainVerification chain = ChainedJsonl.Verify(runsBytes, ChainedJsonl.Hash(manifestBytes));
        if (!chain.Valid) return "the journal's chain is broken: " + chain.Problem;
        if (Str(summary, "journal_head") != chain.HeadHash) return "the summary does not close the journal (lines were removed or added)";
        var reproduced = wanted.ToDictionary(w => w, _ => 0);
        foreach (JsonObject line in ChainedJsonl.ReadBytes(runsBytes))
        {
            string workload = Str(line, "workload") ?? "";
            WorkloadReference? r = set.For(workload);
            if (r is null || !reproduced.TryGetValue(workload, out int count)) return $"line {line["seq"]}: unexpected workload {workload}";
            // Re-derived here: an observed digest equal to the server's own copy of the reference, and nothing outside the contract.
            if (Str(line, "observed_digest") != r.Digest) return $"line {line["seq"]}: {workload} did not reproduce the reference digest ({Str(line, "outcome")}{(Str(line, "reason") is string why ? ": " + why : "")})";
            reproduced[workload] = count + 1;
        }
        if (reproduced.Values.Any(n => n < c.Repeat)) return $"fewer than {c.Repeat} reproduced repeats of every workload";
        long soak = summary["soak_seconds"] is JsonValue sv && sv.TryGetValue(out long ss) ? ss : 0;
        if (soak < c.DurationSeconds) return $"the soak lasted {soak} s, not the {c.DurationSeconds} s requested";
        return null;
    }
}
