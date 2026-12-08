using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using GridSim.Core.Compute;

// GridSim.Compute.Client (compute service phase 1, technical ch. 50): computes for a GridSim.Compute.Server. The
// telemetry guard runs first, as in every GridSim program.
GridSim.Core.Diagnostics.TelemetryGuard.EnforceAtStartup("GridSim.Compute.Client", ["GridSim.Compute.Client", "GridSim.Core"], foreignEntryAllowed: false);
CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

const string Usage = "usage: GridSim.Compute.Client --server http://127.0.0.1:<port> --token-file <client.token> [options]\n" +
                     "       GridSim.Compute.Client --server https://<address>:<port> --ca <ca.pem> --state <dir> [--enrol <token>] [options]\n" +
                     "options: [--gridsim <path>] [--name <client>] [--scratch <dir>] [--once] [--idle-exit <seconds>]\n" +
                     "         [--policy server-always-on|workstation-night|workstation-weekend|<file.json>] [--owner-opt-in] [--presence-file <path>]";

if (args.Length == 1 && args[0] is "--help" or "-h")
{
    Console.WriteLine(Usage);
    Console.WriteLine("Claims partitions from a GridSim.Compute.Server, runs each with the installed gridsim (study-case --range)");
    Console.WriteLine("in a scratch folder, and returns each job's result. --once takes one partition and exits; --idle-exit N exits");
    Console.WriteLine("after N seconds without work. Over http (loopback) the token file is the server's client.token. Over https the");
    Console.WriteLine("client proves itself with its own certificate, kept in --state; the first start enrols with a one-use --enrol token.");
    return 0;
}

string? server = null, tokenFile = null, gridsim = null, name = null, scratch = null, caFile = null, state = null, enrol = null,
    policyArg = null, presenceFile = null;
bool once = false, ownerOptIn = false;
int? idleExit = null;
for (int i = 0; i < args.Length; i++)
{
    string flag = args[i];
    if (flag == "--once") { if (once) return Fail(2, "--once was given twice"); once = true; continue; }
    if (flag == "--owner-opt-in") { if (ownerOptIn) return Fail(2, "--owner-opt-in was given twice"); ownerOptIn = true; continue; }
    if (flag is not ("--server" or "--token-file" or "--gridsim" or "--name" or "--scratch" or "--idle-exit" or "--ca" or "--state" or "--enrol" or "--policy" or "--presence-file"))
        return Fail(2, $"{flag} is not an option (it takes --server, --token-file, --ca, --state, --enrol, --gridsim, --name, --scratch, --once, --idle-exit, --policy, --owner-opt-in and --presence-file)");
    if (i + 1 >= args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal)) return Fail(2, $"{flag} expected a value but none was given");
    string value = args[++i];
    ref string? slot = ref server;
    switch (flag)
    {
        case "--server": slot = ref server; break;
        case "--token-file": slot = ref tokenFile; break;
        case "--ca": slot = ref caFile; break;
        case "--state": slot = ref state; break;
        case "--enrol": slot = ref enrol; break;
        case "--policy": slot = ref policyArg; break;
        case "--presence-file": slot = ref presenceFile; break;
        case "--gridsim": slot = ref gridsim; break;
        case "--name": slot = ref name; break;
        case "--scratch": slot = ref scratch; break;
        default:
            if (idleExit is not null) return Fail(2, "--idle-exit was given twice");
            if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int s) || s is < 1 or > 86_400)
                return Fail(2, $"--idle-exit expected a whole number of seconds from 1 to 86400 but got '{value}'");
            idleExit = s;
            continue;
    }
    if (slot is not null) return Fail(2, $"{flag} was given twice");
    slot = value;
}
if (server is null) return Fail(2, "--server <url> is required");
if (!Uri.TryCreate(server, UriKind.Absolute, out Uri? baseUri) || baseUri.Scheme is not ("http" or "https") || !IPAddress.TryParse(baseUri.Host.Trim('[', ']'), out IPAddress? serverAddress))
    return Fail(2, $"--server expected http://127.0.0.1:<port> or https://<address>:<port> with a numeric address but got '{server}'");
bool secure = baseUri.Scheme == "https";
// Plain http only on loopback; https on loopback or a private-network address; a public address never.
if (ComputeNetwork.Refusal(serverAddress, allowLan: secure) is string addressRefusal)
    return Fail(2, "--server: " + addressRefusal + (secure ? "" : " (a private-network server is reached over https)"));
if (name is null)
{
    // The default name is the machine name and the process id, cut to the 64 characters a name may hold: a long host name
    // (macOS hosts often have one) must not make the default itself an invalid name.
    string pid = "-" + Environment.ProcessId.ToString(CultureInfo.InvariantCulture);
    string host = new(Environment.MachineName.Where(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.').ToArray());
    if (host.Length + pid.Length > 64) host = host[..(64 - pid.Length)];
    name = (host.Length == 0 ? "client" : host) + pid;
}
if (name.Length is 0 or > 64 || !name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.'))
    return Fail(2, "--name expected 1 to 64 letters, digits, -, _ or .");

var handler = new HttpClientHandler();
string? token = null;
if (!secure)
{
    if (caFile is not null || state is not null || enrol is not null) return Fail(2, "--ca, --state and --enrol apply to an https server only");
    if (tokenFile is null) return Fail(2, "--token-file <file> is required for an http (loopback) server");
    try { token = File.ReadAllText(tokenFile).Trim(); }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Fail(1, "cannot read the token file: " + ex.Message); }
    if (!ComputeProtocol.IsToken(token)) return Fail(1, "the token file does not hold a token (64 lower-case hex digits)");
}
else
{
    if (tokenFile is not null) return Fail(2, "--token-file applies to an http (loopback) server; over https the client uses its certificate");
    if (caFile is null) return Fail(2, "--ca <ca.pem> (the site authority) is required for an https server");
    if (state is null) return Fail(2, "--state <dir> (where the client keeps its certificate) is required for an https server");
    X509Certificate2 authority;
    try { authority = ComputePki.Load(File.ReadAllText(caFile)); }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException) { return Fail(1, "cannot read the site authority: " + ex.Message); }
    // The server must present a certificate issued by the site authority for the address dialled; no system root counts.
    handler.ServerCertificateCustomValidationCallback = (_, cert, _, errors) =>
        cert is not null && (errors & SslPolicyErrors.RemoteCertificateNameMismatch) == 0 && ComputePki.IsIssuedBy(cert, authority, clientAuth: false);
    string statePath = Path.GetFullPath(state);
    string certPath = Path.Combine(statePath, "client.pem"), keyPath = Path.Combine(statePath, "client.key");
    try
    {
        Directory.CreateDirectory(statePath);
        if (!File.Exists(certPath))
        {
            if (enrol is null) return Fail(1, $"this client is not enrolled ({certPath} is missing); start it once with --enrol <token>");
            (string requestPem, string keyPem) = ComputePki.CreateClientRequest(name);
            using var enrolHttp = new HttpClient(new HttpClientHandler { ServerCertificateCustomValidationCallback = handler.ServerCertificateCustomValidationCallback })
                { BaseAddress = baseUri, Timeout = TimeSpan.FromMinutes(2) };
            using HttpResponseMessage er = await enrolHttp.PostAsJsonAsync("client/v1/enrol", new EnrolRequest(enrol, name, requestPem), ComputeProtocol.Json);
            if (!er.IsSuccessStatusCode) return Fail(1, $"enrolment refused ({(int)er.StatusCode}): {FirstLine(await er.Content.ReadAsStringAsync())}");
            EnrolReply reply = (await er.Content.ReadFromJsonAsync<EnrolReply>(ComputeProtocol.Json))!;
            File.WriteAllText(keyPath, keyPem);
            File.WriteAllText(certPath, reply.CertificatePem);
            Console.WriteLine($"client {name}: enrolled; certificate {certPath}");
        }
        else if (enrol is not null) return Fail(2, $"--enrol given, but this client is already enrolled ({certPath})");
        handler.ClientCertificateOptions = ClientCertificateOption.Manual;
        handler.ClientCertificates.Add(ComputePki.WithKey(new PemPair(File.ReadAllText(certPath), File.ReadAllText(keyPath))));
    }
    catch (HttpRequestException ex) { return Fail(1, "the server cannot be reached for enrolment: " + ex.Message); }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException) { return Fail(1, "the client's certificate cannot be used: " + ex.Message); }
}

// Phase 5: the local policy. It lives here, on the client, never on the server: the server cannot loosen it.
WorkerPolicy policy;
try
{
    policy = policyArg is null ? WorkerPolicy.ServerAlwaysOn
        : WorkerPolicy.Shipped.TryGetValue(policyArg, out WorkerPolicy? shipped) ? shipped
        : WorkerPolicy.Parse(File.ReadAllBytes(policyArg));
}
catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or KeyNotFoundException or InvalidOperationException)
{
    return Fail(1, $"the policy '{policyArg}' cannot be used: {ex.Message}");
}
if (policy.OwnerOptIn && !ownerOptIn)
    return Fail(2, $"policy {policy.Name} is for someone's workstation: start the client with --owner-opt-in once its owner has agreed");
if (presenceFile is not null) presenceFile = Path.GetFullPath(presenceFile);

gridsim ??= FindGridsim();
if (gridsim is null || !File.Exists(gridsim)) return Fail(1, "the gridsim program was not found; give its path with --gridsim");
string scratchRoot = Path.GetFullPath(scratch ?? Path.Combine(Path.GetTempPath(), "gridsim-compute-client-" + Environment.ProcessId.ToString(CultureInfo.InvariantCulture)));
try { Directory.CreateDirectory(scratchRoot); }
catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Fail(1, "the scratch folder cannot be used: " + ex.Message); }

using var http = new HttpClient(handler) { BaseAddress = baseUri, Timeout = TimeSpan.FromMinutes(10) };
if (token is not null) http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
// Over http the server knows this client by the name it gives; over https, by its certificate.
string who = "?client=" + Uri.EscapeDataString(name);
using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };

Console.WriteLine($"client {name}: {GridSim.Core.BuildInfo.InformationalVersion} (.NET {Environment.Version.Major}); gridsim {gridsim}; policy {policy.Name}" +
                  (policy.DetectInput && !OperatingSystem.IsWindows() ? " (input is not read on this OS: only --presence-file signals the owner)" : ""));
var claim = new ClaimRequest(name, GridSim.Core.BuildInfo.InformationalVersion, Environment.Version.Major);
var idle = Stopwatch.StartNew();
DateTime ownerLastSeen = DateTime.MinValue;
bool reportedAway = false;
while (!stop.IsCancellationRequested)
{
    // Phase 5: the policy decides whether to work now. Outside its windows, while the owner is present (and for the
    // policy's quiet time after), or above its memory ceiling, nothing is claimed.
    string? wait = null;
    if (policy.CoresPctAt(DateTime.Now) == 0) wait = "outside the policy's working windows";
    else if (policy.YieldToOwner && OwnerPresent() is string present) { ownerLastSeen = DateTime.UtcNow; wait = present; }
    else if (policy.YieldToOwner && (DateTime.UtcNow - ownerLastSeen).TotalSeconds < policy.IdleBeforeStartSeconds) wait = "waiting for the owner's quiet time";
    else if (MemoryLoadPct() > policy.MemoryPct) wait = $"memory load above {policy.MemoryPct}%";
    if (wait is not null)
    {
        if (!reportedAway) { await Report(away: true, wait); reportedAway = true; Console.WriteLine($"client {name}: not working: {wait}"); }
        if (once || (idleExit is int limitW && idle.Elapsed.TotalSeconds >= limitW)) break;
        try { await Task.Delay(1000, stop.Token); } catch (OperationCanceledException) { break; }
        continue;
    }
    if (reportedAway) { await Report(away: false, null); reportedAway = false; Console.WriteLine($"client {name}: working again"); }

    // Phase 4: a commissioning session the server asks for comes before any work (the host earns its class first).
    try
    {
        using HttpResponseMessage cr = await http.GetAsync($"client/v1/commission{who}", stop.Token);
        if (cr.StatusCode == HttpStatusCode.OK)
        {
            CommissionTask task = (await cr.Content.ReadFromJsonAsync<CommissionTask>(ComputeProtocol.Json, stop.Token))!;
            await Commission(task);
            idle.Restart();
            continue;
        }
    }
    catch (OperationCanceledException) when (stop.IsCancellationRequested) { break; }
    catch (HttpRequestException ex) { return Fail(1, "the server cannot be reached: " + ex.Message); }

    Lease? lease;
    try
    {
        using HttpResponseMessage r = await http.PostAsJsonAsync("client/v1/claim", claim, ComputeProtocol.Json, stop.Token);
        if (r.StatusCode == HttpStatusCode.Unauthorized) return Fail(1, secure ? "the server refused this client's certificate (not enrolled, removed, or another site)" : "the server refused the token");
        r.EnsureSuccessStatusCode();
        lease = r.StatusCode == HttpStatusCode.NoContent ? null : await r.Content.ReadFromJsonAsync<Lease>(ComputeProtocol.Json, stop.Token);
    }
    catch (OperationCanceledException) when (stop.IsCancellationRequested) { break; }
    catch (HttpRequestException ex) { return Fail(1, "the server cannot be reached: " + ex.Message); }

    if (lease is null)
    {
        if (once || (idleExit is int limit && idle.Elapsed.TotalSeconds >= limit)) break;
        try { await Task.Delay(TimeSpan.FromMilliseconds(500), stop.Token); } catch (OperationCanceledException) { break; }
        continue;
    }
    await RunLease(lease);
    idle.Restart();
    if (once) break;
}
Console.WriteLine($"client {name}: stopped");
return 0;

// ---- One lease -----------------------------------------------------------------------------------------------------

// ---- A commissioning session ----------------------------------------------------------------------------------------

async Task Commission(CommissionTask task)
{
    Console.WriteLine($"client {name}: commissioning: gridsim integrity --set {task.Set} --repeat {task.Repeat}" +
                      (task.DurationSeconds > 0 ? $" --duration {task.DurationSeconds}s" : "") + $" against reference set {task.ReferenceSetId[..16]}");
    string work = Path.Combine(scratchRoot, "commission-" + task.TaskId);
    try
    {
        Directory.CreateDirectory(work);
        byte[] refs = await http.GetByteArrayAsync($"client/v1/blobs/{task.ReferenceSetSha256}");
        if (Convert.ToHexStringLower(SHA256.HashData(refs)) != task.ReferenceSetSha256) { Console.WriteLine($"client {name}: the reference set does not match its digest"); return; }
        string refsPath = Path.Combine(work, "references.json"), journal = Path.Combine(work, "journal");
        await File.WriteAllBytesAsync(refsPath, refs);
        var psi = new ProcessStartInfo { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, WorkingDirectory = work };
        if (gridsim!.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) { psi.FileName = "dotnet"; psi.ArgumentList.Add(gridsim); }
        else psi.FileName = gridsim;
        var args = new List<string> { "integrity", "--references", refsPath, "--set", task.Set, "--repeat", task.Repeat.ToString(CultureInfo.InvariantCulture),
            "--journal-dir", journal };
        if (task.DurationSeconds > 0) { args.Add("--duration"); args.Add(task.DurationSeconds.ToString(CultureInfo.InvariantCulture) + "s"); }
        if (task.AllowUnsupportedBuild) args.Add("--allow-unsupported-build");
        foreach (string a in args) psi.ArgumentList.Add(a);
        using Process child = Process.Start(psi) ?? throw new InvalidOperationException("gridsim did not start");
        Task<string> outText = child.StandardOutput.ReadToEndAsync(), errText = child.StandardError.ReadToEndAsync();
        await child.WaitForExitAsync(stop.Token);
        await outText; await errText;
        string B(string f) => File.Exists(Path.Combine(journal, f)) ? Convert.ToBase64String(File.ReadAllBytes(Path.Combine(journal, f))) : "";
        // The journal goes back whatever its verdict: the server judges it from its digests, not from this client's word.
        var body = new CommissionJournal(B("manifest.json"), B("host.json"), B("runs.jsonl"), B("summary.json"));
        using HttpResponseMessage sent = await http.PostAsJsonAsync($"client/v1/commission/{task.TaskId}{who}", body, ComputeProtocol.Json);
        if (!sent.IsSuccessStatusCode) { Console.WriteLine($"client {name}: the server refused the journal ({(int)sent.StatusCode}): {FirstLine(await sent.Content.ReadAsStringAsync())}"); return; }
        CommissionReply reply = (await sent.Content.ReadFromJsonAsync<CommissionReply>(ComputeProtocol.Json))!;
        Console.WriteLine($"client {name}: commissioning session {(reply.Passed ? "passed" : "did not pass: " + reply.Reason)}; " +
                          $"{reply.PassedSessions} passing session(s)" + (reply.ClassName is not null ? $"; class {reply.ClassName} until {reply.ClassExpiresUtc}" : ""));
    }
    catch (OperationCanceledException) { }
    catch (Exception ex) when (ex is IOException or HttpRequestException or JsonException) { Console.WriteLine($"client {name}: commissioning failed: {ex.Message}"); }
    finally
    {
        try { Directory.Delete(work, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}

async Task RunLease(Lease lease)
{
    string range = lease.First.ToString(CultureInfo.InvariantCulture) + ".." + lease.Last.ToString(CultureInfo.InvariantCulture);
    Console.WriteLine($"client {name}: lease {lease.LeaseId[..8]} job {lease.JobId} jobs {range} (attempt {lease.Attempt})");
    string work = Path.Combine(scratchRoot, lease.LeaseId);
    try
    {
        string? failure = await Execute(lease, work, range);
        if (failure is not null)
        {
            Console.WriteLine($"client {name}: lease {lease.LeaseId[..8]} failed: {failure}");
            try { await Post($"client/v1/leases/{lease.LeaseId}/fail{who}", new FailRequest(failure)); }
            catch (HttpRequestException) { }   // the lease will expire on the server instead
        }
    }
    finally
    {
        try { Directory.Delete(work, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}

async Task<string?> Execute(Lease lease, string work, string range)
{
    // 1. Lay the package out under the scratch folder, every file fetched by digest and checked.
    string input = Path.Combine(work, "in");
    foreach (PackageFile f in lease.Files)
    {
        if (!ComputeProtocol.IsSafeRelativePath(f.Path) || !BatchHash.IsDigest(f.Sha256)) return $"the package names an unsafe file '{f.Path}'";
        byte[] bytes = await http.GetByteArrayAsync($"client/v1/blobs/{f.Sha256}");
        if (Convert.ToHexStringLower(SHA256.HashData(bytes)) != f.Sha256) return $"file '{f.Path}' does not match its SHA-256";
        string path = Path.Combine(input, f.Path.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllBytesAsync(path, bytes);
    }
    if (!ComputeProtocol.IsSafeRelativePath(lease.StudyCasePath)) return "the study case path is unsafe";

    // 2. Run the installed gridsim. Under a policy that yields to the owner the range is run one job at a time, so a
    //    returning owner costs at most the job in progress; otherwise the whole range runs in one process.
    int coresPct = policy.CoresPctAt(DateTime.Now);
    var chunks = policy.YieldToOwner
        ? Enumerable.Range(lease.First, lease.Last - lease.First + 1).Select(o => (o, o)).ToList()
        : [(lease.First, lease.Last)];
    var results = new List<UploadedResult>();
    string? yielded = null;
    for (int c = 0; c < chunks.Count && yielded is null; c++)
    {
        (int first, int last) = chunks[c];
        if (policy.YieldToOwner && OwnerPresent() is string present) { yielded = present; break; }
        (List<UploadedResult>? got, string? failure, string? stoppedFor) = await RunChunk(lease, input, Path.Combine(work, "out-" + c), first, last, coresPct);
        if (stoppedFor is not null) { yielded = stoppedFor; break; }
        if (failure is not null) return failure;
        results.AddRange(got!);
    }

    // 3. Return them: all of them, or, after yielding, the jobs finished so far (the rest is leased again).
    if (yielded is not null)
    {
        using HttpResponseMessage released = await http.PostAsJsonAsync($"client/v1/leases/{lease.LeaseId}/release{who}", new ResultsRequest(results), ComputeProtocol.Json);
        if (!released.IsSuccessStatusCode) return $"the server refused the release ({(int)released.StatusCode}): {FirstLine(await released.Content.ReadAsStringAsync())}";
        Console.WriteLine($"client {name}: yielded to the owner ({yielded}): lease {lease.LeaseId[..8]} released with {results.Count} finished job(s)");
        await Report(away: true, yielded);
        return null;
    }
    using HttpResponseMessage sent = await http.PostAsJsonAsync($"client/v1/leases/{lease.LeaseId}/results{who}", new ResultsRequest(results), ComputeProtocol.Json);
    if (!sent.IsSuccessStatusCode) return $"the server refused the results ({(int)sent.StatusCode}): {FirstLine(await sent.Content.ReadAsStringAsync())}";
    ResultsReply? reply = await sent.Content.ReadFromJsonAsync<ResultsReply>(ComputeProtocol.Json);
    Console.WriteLine($"client {name}: lease {lease.LeaseId[..8]} returned {results.Count} job(s): {reply?.Accepted} new, {reply?.Identical} identical, {reply?.Divergent} divergent");
    return null;
}

// One gridsim run over jobs first..last: its results, or why it failed, or why it stopped for the owner.
async Task<(List<UploadedResult>? Results, string? Failure, string? Yielded)> RunChunk(Lease lease, string input, string output, int first, int last, int coresPct)
{
    var psi = new ProcessStartInfo { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(output)! };
    if (gridsim!.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) { psi.FileName = "dotnet"; psi.ArgumentList.Add(gridsim); }
    else psi.FileName = gridsim;
    string range = first.ToString(CultureInfo.InvariantCulture) + ".." + last.ToString(CultureInfo.InvariantCulture);
    foreach (string a in new[] { "study-case", Path.Combine(input, lease.StudyCasePath.Replace('/', Path.DirectorySeparatorChar)), "--out", output,
                                  "--range", range, "--partition", lease.JobsPerPartition.ToString(CultureInfo.InvariantCulture),
                                  "--verify", lease.Verification })
        psi.ArgumentList.Add(a);
    // The run must record the lease's contract, verification policy included (it changes no result, only the contract id).
    if (lease.SamplePerMille is int spm) { psi.ArgumentList.Add("--sample-per-mille"); psi.ArgumentList.Add(spm.ToString(CultureInfo.InvariantCulture)); }
    using Process child = Process.Start(psi) ?? throw new InvalidOperationException("gridsim did not start");
    // The policy's share of cores and priority: the lowest-numbered cores (the OS schedules within them), idle priority.
    if (OperatingSystem.IsWindows() || OperatingSystem.IsLinux())
    {
        try
        {
            int n = Math.Min(WorkerPolicy.Cores(coresPct, Environment.ProcessorCount), 63);
            if (n < Environment.ProcessorCount) child.ProcessorAffinity = (nint)((1L << n) - 1);
            if (policy.IdlePriority) child.PriorityClass = ProcessPriorityClass.Idle;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }
    Task<string> stdout = child.StandardOutput.ReadToEndAsync(), stderr = child.StandardError.ReadToEndAsync();
    using var renew = new CancellationTokenSource();
    string? revoked = null, ownerBack = null;
    Task beat = Task.Run(async () =>
    {
        TimeSpan every = TimeSpan.FromSeconds(Math.Max(1, lease.LeaseSeconds / 3.0));
        while (!renew.IsCancellationRequested)
        {
            try { await Task.Delay(every, renew.Token); } catch (OperationCanceledException) { return; }
            try
            {
                using HttpResponseMessage r = await http.PostAsync($"client/v1/leases/{lease.LeaseId}/heartbeat{who}", null, renew.Token);
                HeartbeatReply? reply = await r.Content.ReadFromJsonAsync<HeartbeatReply>(ComputeProtocol.Json, renew.Token);
                if (reply?.State is "cancel" or "expired")
                {
                    revoked = reply.State == "cancel" ? "the job was cancelled" : "the lease expired";
                    try { child.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                    return;
                }
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) when (ex is HttpRequestException or JsonException) { }   // try again at the next beat
        }
    });
    // The owner's return: the job in progress gets the policy's grace to finish, then it is stopped.
    Task watch = !policy.YieldToOwner ? Task.CompletedTask : Task.Run(async () =>
    {
        while (!renew.IsCancellationRequested && !child.HasExited)
        {
            try { await Task.Delay(1000, renew.Token); } catch (OperationCanceledException) { return; }
            if (OwnerPresent() is not string present) continue;
            if (!child.WaitForExit(TimeSpan.FromSeconds(policy.YieldGraceSeconds)))
            {
                ownerBack = present;
                try { child.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            }
            return;
        }
    });
    await child.WaitForExitAsync(stop.Token).ContinueWith(_ => { }, TaskScheduler.Default);
    if (!child.HasExited) { try { child.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } await child.WaitForExitAsync(); }
    renew.Cancel();
    await beat;
    await watch;
    string err = await stderr;
    await stdout;
    if (revoked is not null) return (null, revoked, null);
    if (ownerBack is not null) return (null, null, ownerBack);
    if (stop.IsCancellationRequested) return (null, "the client was stopped", null);
    // 0: every job passed; 3: the run completed with another verdict. Both are results. Anything else is a failure.
    if (child.ExitCode is not (0 or 3)) return (null, $"gridsim exited {child.ExitCode}: {FirstLine(err)}", null);

    // Check the run's own record: the contract it ran under must be the lease's, and every job must have completed.
    string batchPath = Path.Combine(output, "batch.json");
    if (!File.Exists(batchPath)) return (null, "the run wrote no batch.json", null);
    using JsonDocument batch = JsonDocument.Parse(await File.ReadAllBytesAsync(batchPath));
    string? contractId = batch.RootElement.GetProperty("contractId").GetString();
    if (contractId != lease.ContractId) return (null, $"the run's contract {contractId} is not the lease's {lease.ContractId}", null);
    using JsonDocument manifest = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(output, "run-manifest.json")));
    var results = new List<UploadedResult>();
    foreach (JsonElement j in manifest.RootElement.GetProperty("jobs").EnumerateArray())
    {
        int ordinal = j.GetProperty("ordinal").GetInt32();
        string state = j.GetProperty("state").GetString() ?? "";
        if (state != "COMPLETED") return (null, $"job {ordinal} is {state}", null);
        string resultPath = j.GetProperty("result").GetString()!;
        string sha = j.GetProperty("resultSha256").GetString()!;
        if (!ComputeProtocol.IsSafeRelativePath(resultPath)) return (null, $"job {ordinal} has an unsafe result path", null);
        byte[] bytes = await File.ReadAllBytesAsync(Path.Combine(output, resultPath.Replace('/', Path.DirectorySeparatorChar)));
        if (Convert.ToHexStringLower(SHA256.HashData(bytes)) != sha) return (null, $"job {ordinal}'s result file does not match the run manifest", null);
        results.Add(new UploadedResult(ordinal, j.GetProperty("id").GetString()!, state, resultPath, sha, Convert.ToBase64String(bytes)));
    }
    return (results, null, null);
}

// The owner is present: input in the last ten seconds (Windows, when the policy reads it) or the presence signal file.
string? OwnerPresent()
{
    if (presenceFile is not null && File.Exists(presenceFile)) return "the presence signal is set";
    if (policy.DetectInput && OperatingSystem.IsWindows() && NativeMethods.IdleSeconds() is double s && s < 10) return "keyboard or mouse input";
    return null;
}

static int MemoryLoadPct()
{
    GCMemoryInfo info = GC.GetGCMemoryInfo();
    return info.TotalAvailableMemoryBytes > 0 ? (int)(100.0 * info.MemoryLoadBytes / info.TotalAvailableMemoryBytes) : 0;
}

async Task Report(bool away, string? reason)
{
    try { using HttpResponseMessage r = await http.PostAsJsonAsync($"client/v1/presence{who}", new PresenceRequest(away, reason), ComputeProtocol.Json); }
    catch (HttpRequestException) { }
}

async Task Post<T>(string path, T body)
{
    using HttpResponseMessage r = await http.PostAsJsonAsync(path, body, ComputeProtocol.Json);
}

static string FirstLine(string text)
{
    string t = text.Trim();
    int nl = t.IndexOf('\n');
    return (nl < 0 ? t : t[..nl]).Trim();
}

// gridsim beside this program (an install folder holds both), as an executable or, in a build tree, as gridsim.dll.
static string? FindGridsim()
{
    string dir = AppContext.BaseDirectory;
    foreach (string candidate in new[] { "gridsim.exe", "gridsim", "gridsim.dll" })
    {
        string p = Path.Combine(dir, candidate);
        if (File.Exists(p)) return p;
    }
    return null;
}

static int Fail(int code, string message)
{
    Console.Error.WriteLine("error: GridSim.Compute.Client: " + message + ".");
    if (code == 2) Console.Error.WriteLine(Usage);
    return code;
}

/// <summary>The Windows call that says how long ago the interactive user last gave input (phase 5).</summary>
internal static class NativeMethods
{
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct LastInputInfo
    {
        public uint Size;
        public uint Time;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    [System.Runtime.InteropServices.DefaultDllImportSearchPaths(System.Runtime.InteropServices.DllImportSearchPath.System32)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool GetLastInputInfo(ref LastInputInfo info);

    /// <summary>Seconds since the last keyboard or mouse input in this session, or null when it cannot be read (no
    /// interactive session, as for a service).</summary>
    internal static double? IdleSeconds()
    {
        var info = new LastInputInfo { Size = (uint)System.Runtime.InteropServices.Marshal.SizeOf<LastInputInfo>() };
        if (!OperatingSystem.IsWindows() || !GetLastInputInfo(ref info)) return null;
        return unchecked((uint)Environment.TickCount - info.Time) / 1000.0;
    }
}
