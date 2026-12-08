using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using GridSim.Compute.Server;
using GridSim.Core.Compute;
using GridSim.Core.Diagnostics;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Server.Kestrel.Https;

// GridSim.Compute.Server (compute service phases 1 and 2, technical ch. 50). The telemetry guard runs first, as in every
// GridSim program: exit 78 if it refuses.
GridSim.Core.Diagnostics.TelemetryGuard.EnforceAtStartup("GridSim.Compute.Server", ["GridSim.Compute.Server", "GridSim.Core"], foreignEntryAllowed: false);
CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

const string Usage =
    "usage: GridSim.Compute.Server --data <dir> [--listen 127.0.0.1:8470] [--allow-lan] [--lease-seconds 120] [--attempts 3] [--audit-log <file>]\n" +
    "                              [--require-class] [--commission-gap-seconds 3600] [--class-days 90] [--allow-unsupported-build]\n" +
    "       GridSim.Compute.Server --data <dir> --init-pki --hosts <address>[,<address>...]";

if (args.Length == 1 && args[0] is "--help" or "-h")
{
    Console.WriteLine(Usage);
    Console.WriteLine("Receives gridsim study-case jobs, queues them, stores their inputs and results by SHA-256, hands");
    Console.WriteLine("partitions to GridSim.Compute.Client processes and collects their results. It solves nothing itself.");
    Console.WriteLine("Loopback by default. --init-pki makes the site authority and the server certificate in <data>/pki; with");
    Console.WriteLine("them the server speaks TLS and clients enrol for certificates. A private-network address needs --allow-lan");
    Console.WriteLine("and the PKI; a public address or every interface is always refused.");
    return 0;
}

string? data = null, listen = null, hosts = null, auditPath = null;
int leaseSeconds = 120, attempts = 3, commissionGap = 3600, classDays = 90;
bool allowLan = false, initPki = false, requireClass = false, allowUnsupported = false;
for (int i = 0; i < args.Length; i++)
{
    string flag = args[i];
    if (flag == "--allow-lan") { if (allowLan) return Fail(2, "--allow-lan was given twice"); allowLan = true; continue; }
    if (flag == "--init-pki") { if (initPki) return Fail(2, "--init-pki was given twice"); initPki = true; continue; }
    if (flag == "--require-class") { if (requireClass) return Fail(2, "--require-class was given twice"); requireClass = true; continue; }
    if (flag == "--allow-unsupported-build") { if (allowUnsupported) return Fail(2, "--allow-unsupported-build was given twice"); allowUnsupported = true; continue; }
    if (flag is not ("--data" or "--listen" or "--lease-seconds" or "--attempts" or "--hosts" or "--audit-log" or "--commission-gap-seconds" or "--class-days"))
        return Fail(2, $"{flag} is not an option (it takes --data, --listen, --allow-lan, --lease-seconds, --attempts, --audit-log, --require-class, --commission-gap-seconds, --class-days, --allow-unsupported-build, --init-pki and --hosts)");
    if (i + 1 >= args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal)) return Fail(2, $"{flag} expected a value but none was given");
    string value = args[++i];
    switch (flag)
    {
        case "--data": if (data is not null) return Fail(2, "--data was given twice"); data = value; break;
        case "--listen": if (listen is not null) return Fail(2, "--listen was given twice"); listen = value; break;
        case "--hosts": if (hosts is not null) return Fail(2, "--hosts was given twice"); hosts = value; break;
        case "--audit-log": if (auditPath is not null) return Fail(2, "--audit-log was given twice"); auditPath = value; break;
        case "--commission-gap-seconds":
            if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out commissionGap) || commissionGap is < 1 or > 2_592_000)
                return Fail(2, $"--commission-gap-seconds expected a whole number from 1 to 2592000 but got '{value}'");
            break;
        case "--class-days":
            if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out classDays) || classDays is < 1 or > 3650)
                return Fail(2, $"--class-days expected a whole number from 1 to 3650 but got '{value}'");
            break;
        case "--lease-seconds":
            if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out leaseSeconds) || leaseSeconds is < 2 or > 86_400)
                return Fail(2, $"--lease-seconds expected a whole number from 2 to 86400 but got '{value}'");
            break;
        default:
            if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out attempts) || attempts is < 1 or > 100)
                return Fail(2, $"--attempts expected a whole number from 1 to 100 but got '{value}'");
            break;
    }
}
if (data is null) return Fail(2, "--data <dir> is required");
string dataDir = Path.GetFullPath(data);
string pkiDir = Path.Combine(dataDir, "pki");

// ---- --init-pki: make the site authority and the server certificate, then stop ----
if (initPki)
{
    if (listen is not null || allowLan || auditPath is not null || requireClass || allowUnsupported) return Fail(2, "--init-pki takes only --data and --hosts");
    if (hosts is null) return Fail(2, "--init-pki needs --hosts <address>[,<address>...]: the addresses the server will listen on");
    var addresses = new List<IPAddress> { IPAddress.Loopback, IPAddress.IPv6Loopback };
    foreach (string h in hosts.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
    {
        if (!IPAddress.TryParse(h, out IPAddress? a)) return Fail(2, $"--hosts: '{h}' is not a numeric address");
        if (ComputeNetwork.Refusal(a, allowLan: true) is string why) return Fail(2, "--hosts: " + why);
        if (!addresses.Contains(a)) addresses.Add(a);
    }
    if (Directory.Exists(pkiDir) && Directory.EnumerateFileSystemEntries(pkiDir).Any())
        return Fail(1, $"{pkiDir} already holds a PKI; it is never replaced in place (move it away to start a new site authority)");
    Directory.CreateDirectory(pkiDir);
    PemPair ca = ComputePki.CreateAuthority("GridSim compute site authority");
    PemPair server = ComputePki.IssueServer(ca, addresses);
    File.WriteAllText(Path.Combine(pkiDir, "ca.pem"), ca.CertificatePem);
    File.WriteAllText(Path.Combine(pkiDir, "ca.key"), ca.KeyPem);
    File.WriteAllText(Path.Combine(pkiDir, "server.pem"), server.CertificatePem);
    File.WriteAllText(Path.Combine(pkiDir, "server.key"), server.KeyPem);
    Console.WriteLine($"pki: site authority {Path.Combine(pkiDir, "ca.pem")}  (give this file to clients and users as --ca)");
    Console.WriteLine($"pki: authority key  {Path.Combine(pkiDir, "ca.key")}  (keep it on this server only)");
    Console.WriteLine($"pki: server certificate for {string.Join(", ", addresses)}");
    return 0;
}

listen ??= "127.0.0.1:" + ComputeProtocol.DefaultPort.ToString(CultureInfo.InvariantCulture);
if (!IPEndPoint.TryParse(listen, out IPEndPoint? endpoint) || listen.IndexOf(':') < 0)
    return Fail(2, $"--listen expected host:port with a numeric address (127.0.0.1:8470, 10.20.0.5:8470 or [::1]:8470) but got '{listen}'");
if (ComputeNetwork.Refusal(endpoint.Address, allowLan) is string refusal) return Fail(2, "--listen: " + refusal);
bool tls = File.Exists(Path.Combine(pkiDir, "server.pem"));
if (ComputeNetwork.Classify(endpoint.Address) == AddressScope.Private && !tls)
    return Fail(2, "--listen on a private-network address needs TLS: run --init-pki --hosts <address> first");

ComputeStore store;
HostRegister register;
FileStream lockFile;
string userToken, clientToken;
PemPair? authority = null;
X509Certificate2? serverCert = null, authorityCert = null;
AuditLogWriter? audit = null;
try
{
    Directory.CreateDirectory(dataDir);
    // One server per data folder: the lock file is held open, unshared, for the life of the process.
    lockFile = new FileStream(Path.Combine(dataDir, "server.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    userToken = Token(Path.Combine(dataDir, "user.token"));
    clientToken = Token(Path.Combine(dataDir, "client.token"));
    store = new ComputeStore(dataDir, leaseSeconds, attempts);
    register = new HostRegister(dataDir) { CommissionGapSeconds = commissionGap, ClassDays = classDays, AllowUnsupportedBuild = allowUnsupported };
    if (tls)
    {
        authority = new PemPair(File.ReadAllText(Path.Combine(pkiDir, "ca.pem")), File.ReadAllText(Path.Combine(pkiDir, "ca.key")));
        authorityCert = ComputePki.Load(authority.CertificatePem);
        serverCert = ComputePki.WithKey(new PemPair(File.ReadAllText(Path.Combine(pkiDir, "server.pem")), File.ReadAllText(Path.Combine(pkiDir, "server.key"))));
    }
    if (auditPath is not null) audit = AuditLogWriter.Open(auditPath);
}
catch (IOException ex) { return Fail(1, "the data folder or audit log cannot be used: " + ex.Message); }
catch (UnauthorizedAccessException ex) { return Fail(1, "the data folder or audit log cannot be used: " + ex.Message); }
catch (InvalidDataException ex) { return Fail(1, "the data folder holds a damaged record: " + ex.Message); }
catch (CryptographicException ex) { return Fail(1, "the PKI in the data folder cannot be read: " + ex.Message); }
catch (InvalidOperationException ex) { return Fail(1, "the audit log is in use: " + ex.Message); }

var auditGate = new object();
void Audit(string action, string outcome, params AuditInput[] inputs)
{
    if (audit is null) return;
    lock (auditGate) AuditEvent.Record(audit, "compute-server", action, inputs, outcome, ProvenanceTag.Recorded);
}
// Verification found a host to be the odd one out: no new work for it until an administrator resumes it.
store.OnSuspect = (host, why) =>
{
    register.Suspect(host, why);
    Audit("compute-suspect", $"host={host} reason={why.Replace(' ', '_')}");
};

WebApplicationBuilder builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { Args = [] });
builder.Logging.ClearProviders();
builder.WebHost.ConfigureKestrel(k =>
{
    k.Listen(endpoint, lo =>
    {
        // Clients present their certificate in the handshake; it is checked against the site authority and the host
        // register for each request below, so a user (who presents none) can still reach the user API with a token.
        if (serverCert is not null)
            lo.UseHttps(new HttpsConnectionAdapterOptions
            {
                ServerCertificate = serverCert,
                ClientCertificateMode = Microsoft.AspNetCore.Server.Kestrel.Https.ClientCertificateMode.AllowCertificate,
                ClientCertificateValidation = (_, _, _) => true
            });
    });
    k.Limits.MaxRequestBodySize = ComputeProtocol.MaxRequestBytes * 2;   // base64 of up to 256 MiB of files
    k.AddServerHeader = false;
});
WebApplication app = builder.Build();

const string HostKey = "gridsim.host";

// Two planes. A user token reaches /compute/v1 only. A client reaches /client/v1 only: over TLS by its enrolled
// certificate (signed by the site authority, in the register, not removed); without TLS (loopback) by the client token.
app.Use(async (ctx, next) =>
{
    string path = ctx.Request.Path.Value ?? "";
    try
    {
        if (path.StartsWith("/compute/v1/", StringComparison.Ordinal))
        {
            if (!Bearer(ctx, userToken)) { await Error(ctx, 401, "unauthorised", "a valid user token is required."); return; }
        }
        else if (path.StartsWith("/client/v1/", StringComparison.Ordinal))
        {
            if (path == "/client/v1/enrol")
            {
                if (!tls) { await Error(ctx, 404, "not-found", "enrolment needs TLS: this server has no PKI (run --init-pki)."); return; }
            }
            else if (tls)
            {
                X509Certificate2? cert = await ctx.Connection.GetClientCertificateAsync();
                string? host = cert is not null && ComputePki.IsIssuedBy(cert, authorityCert!, clientAuth: true)
                    ? register.HostOf(ComputePki.Fingerprint(cert)) : null;
                if (host is null) { await Error(ctx, 401, "unauthorised", "an enrolled client certificate is required."); return; }
                ctx.Items[HostKey] = host;
                register.Seen(host);
            }
            else if (!Bearer(ctx, clientToken)) { await Error(ctx, 401, "unauthorised", "a valid client token is required."); return; }
        }
        else { await Error(ctx, 404, "not-found", "no such endpoint."); return; }
        await next(ctx);
    }
    catch (ComputeRefusal r) { await Error(ctx, r.Status, r.Kind, r.Message); }
    catch (System.Text.Json.JsonException ex) { await Error(ctx, 400, "invalid", "the request body is not valid JSON: " + ex.Message); }
    catch (BadHttpRequestException ex) { await Error(ctx, ex.StatusCode, "invalid", ex.Message); }
});

// The host a client request comes from: its certificate's register name over TLS, else the name it claims under. On a
// loopback server without TLS every holder of the client token is equally trusted and names are self-declared, so a
// lease call that names no client (null) is not tied to a host there; over TLS the certificate always names it.
string? HostOf(HttpContext ctx, string? claimed)
{
    if (ctx.Items[HostKey] is string h) return h;
    if (string.IsNullOrEmpty(claimed)) return null;
    if (!HostRegister.IsHostName(claimed)) throw new ComputeRefusal(400, "invalid", "a client names itself with 1 to 64 letters, digits, -, _ or .");
    register.Known(claimed!);
    register.Seen(claimed!);
    return claimed!;
}

// ---- User API ----
// The explicit return type matters: a lambda whose only parameter is HttpContext would otherwise bind as a plain
// RequestDelegate, and the IResult it returns would be dropped (an empty 200).
app.MapPost("/compute/v1/jobs", async Task<IResult> (HttpContext ctx) =>
{
    SubmitResponse r = store.Submit((await ctx.Request.ReadFromJsonAsync<SubmitRequest>(ComputeProtocol.Json))!);
    Audit("compute-submit", $"job={r.JobId} contract={r.ContractId} jobs={r.JobCount} partitions={r.Partitions}");
    return Results.Json(r, ComputeProtocol.Json, statusCode: 202);
});
app.MapGet("/compute/v1/jobs", () => Results.Json(store.List(), ComputeProtocol.Json));
app.MapGet("/compute/v1/jobs/{id}", (string id) => Results.Json(store.Status(id), ComputeProtocol.Json));
app.MapGet("/compute/v1/jobs/{id}/results", (string id) => Results.Json(store.Results(id), ComputeProtocol.Json));
app.MapPost("/compute/v1/jobs/{id}/cancel", async (string id, HttpContext ctx) =>
{
    FailRequest? body = ctx.Request.ContentLength is > 0 ? await ctx.Request.ReadFromJsonAsync<FailRequest>(ComputeProtocol.Json) : null;
    JobStatus s = store.Cancel(id, body?.Reason);
    Audit("compute-cancel", $"job={id} state={s.State}");
    return Results.Json(s, ComputeProtocol.Json);
});
app.MapPost("/compute/v1/jobs/{id}/replay", (string id) =>
{
    SubmitResponse r = store.Replay(id);
    Audit("compute-replay", $"job={r.JobId} replay-of={id} contract={r.ContractId}");
    return Results.Json(r, ComputeProtocol.Json, statusCode: 202);
});
app.MapGet("/compute/v1/jobs/{id}/evidence", (string id) => Results.Json(store.Evidence(id), ComputeProtocol.Json));
app.MapGet("/compute/v1/blobs/{sha}", (string sha) => Results.Bytes(store.GetBlob(sha), "application/octet-stream"));
app.MapPost("/compute/v1/references", async Task<IResult> (HttpContext ctx) =>
{
    using var buffer = new MemoryStream();
    await ctx.Request.Body.CopyToAsync(buffer);
    ReferenceSetReply r = register.AddReferences(buffer.ToArray(), store);
    Audit("compute-references", $"set={r.Id} build={r.Build}");
    return Results.Json(r, ComputeProtocol.Json);
});
app.MapPost("/compute/v1/hosts/{name}/commission", async (string name, HttpContext ctx) =>
{
    CommissionRequest? body = await ctx.Request.ReadFromJsonAsync<CommissionRequest>(ComputeProtocol.Json);
    HostInfo h = register.RequestCommission(name, body!, store);
    Audit("compute-commission", $"host={name} set={body!.ReferenceSetId} workloads={body.Set} repeat={body.Repeat} soak={body.DurationSeconds}");
    return Results.Json(h, ComputeProtocol.Json);
});
app.MapGet("/compute/v1/hosts", () => Results.Json(register.List(store.LeasesOf), ComputeProtocol.Json));
app.MapPost("/compute/v1/hosts/{name}/{action}", (string name, string action) =>
{
    string state = action switch
    {
        "drain" => "draining",
        "resume" => "ready",
        "remove" => "removed",
        _ => throw new ComputeRefusal(404, "not-found", $"'{action}' is not a host action (drain, resume or remove).")
    };
    HostInfo h = register.SetState(name, state);
    Audit("compute-host", $"host={name} state={state}");
    return Results.Json(h, ComputeProtocol.Json);
});
app.MapPost("/compute/v1/enrolments", async Task<IResult> (HttpContext ctx) =>
{
    if (!tls) throw new ComputeRefusal(409, "conflict", "enrolment needs TLS: this server has no PKI (run --init-pki).");
    EnrolmentRequest? body = await ctx.Request.ReadFromJsonAsync<EnrolmentRequest>(ComputeProtocol.Json);
    EnrolmentReply r = register.CreateEnrolment(body?.Minutes ?? 60);
    Audit("compute-enrolment", $"expires={r.ExpiresUtc}");
    return Results.Json(r, ComputeProtocol.Json);
});

// ---- Client API ----
app.MapPost("/client/v1/enrol", async Task<IResult> (HttpContext ctx) =>
{
    EnrolRequest? body = await ctx.Request.ReadFromJsonAsync<EnrolRequest>(ComputeProtocol.Json);
    if (body is null || !HostRegister.IsHostName(body.Client))
        throw new ComputeRefusal(400, "invalid", "an enrolment names its client with 1 to 64 letters, digits, -, _ or .");
    if (!register.Redeem(body.Token)) throw new ComputeRefusal(401, "unauthorised", "the enrolment token is unknown, used or expired.");
    string certPem;
    try { certPem = ComputePki.SignClient(authority!, body.RequestPem, body.Client); }
    catch (Exception ex) when (ex is CryptographicException or ArgumentException) { throw new ComputeRefusal(400, "invalid", "the certificate request cannot be used: " + ex.Message); }
    using X509Certificate2 issued = ComputePki.Load(certPem);
    register.Enrol(body.Client, ComputePki.Fingerprint(issued));
    Audit("compute-enrol", $"host={body.Client} fingerprint={ComputePki.Fingerprint(issued)}");
    return Results.Json(new EnrolReply(certPem, authority!.CertificatePem), ComputeProtocol.Json);
});
app.MapPost("/client/v1/claim", async Task<IResult> (HttpContext ctx) =>
{
    ClaimRequest request = (await ctx.Request.ReadFromJsonAsync<ClaimRequest>(ComputeProtocol.Json))!;
    string host = HostOf(ctx, request?.Client) ?? throw new ComputeRefusal(400, "invalid", "a claim names its client.");
    if (!register.Ready(host)) return Results.NoContent();   // a draining or suspect host finishes what it holds and gets nothing new
    // With --require-class a host runs only contracts its unexpired bit-identity class covers (its build, its .NET major).
    Lease? lease = store.Claim(request!, host, requireClass ? c => register.HasClass(host, c.BuildVersion, c.DotnetMajor) : null);
    return lease is null ? Results.NoContent() : Results.Json(lease, ComputeProtocol.Json);
});
app.MapGet("/client/v1/commission", (HttpContext ctx) =>
{
    string host = HostOf(ctx, ctx.Request.Query["client"]) ?? throw new ComputeRefusal(400, "invalid", "a commissioning request names its client.");
    CommissionTask? task = register.DueCommission(host, store);
    return task is null ? Results.NoContent() : Results.Json(task, ComputeProtocol.Json);
});
app.MapPost("/client/v1/commission/{task}", async (string task, HttpContext ctx) =>
{
    string host = HostOf(ctx, ctx.Request.Query["client"]) ?? throw new ComputeRefusal(400, "invalid", "a commissioning journal names its client.");
    CommissionJournal? journal = await ctx.Request.ReadFromJsonAsync<CommissionJournal>(ComputeProtocol.Json);
    CommissionReply r = register.Judge(host, task, journal!, store);
    Audit("compute-commissioned", $"host={host} passed={(r.Passed ? "yes" : "no")} sessions={r.PassedSessions} class={r.ClassName ?? "none"}");
    return Results.Json(r, ComputeProtocol.Json);
});
app.MapGet("/client/v1/blobs/{sha}", (string sha) => Results.Bytes(store.GetBlob(sha), "application/octet-stream"));
app.MapPost("/client/v1/leases/{lease}/heartbeat", (string lease, HttpContext ctx) =>
    Results.Json(store.Heartbeat(lease, HostOf(ctx, ctx.Request.Query["client"])), ComputeProtocol.Json));
app.MapPost("/client/v1/leases/{lease}/results", async (string lease, HttpContext ctx) =>
{
    ResultsReply r = store.Accept(lease, HostOf(ctx, ctx.Request.Query["client"]), (await ctx.Request.ReadFromJsonAsync<ResultsRequest>(ComputeProtocol.Json))!);
    Audit("compute-results", $"lease={lease} accepted={r.Accepted} identical={r.Identical} divergent={r.Divergent}");
    return Results.Json(r, ComputeProtocol.Json);
});
app.MapPost("/client/v1/leases/{lease}/release", async (string lease, HttpContext ctx) =>
{
    ResultsReply r = store.Release(lease, HostOf(ctx, ctx.Request.Query["client"]), (await ctx.Request.ReadFromJsonAsync<ResultsRequest>(ComputeProtocol.Json))!);
    Audit("compute-release", $"lease={lease} handed-back={r.Accepted + r.Identical}");
    return Results.Json(r, ComputeProtocol.Json);
});
app.MapPost("/client/v1/presence", async Task<IResult> (HttpContext ctx) =>
{
    string host = HostOf(ctx, ctx.Request.Query["client"]) ?? throw new ComputeRefusal(400, "invalid", "a presence report names its client.");
    PresenceRequest? p = await ctx.Request.ReadFromJsonAsync<PresenceRequest>(ComputeProtocol.Json);
    register.Presence(host, p?.Away ?? false, p?.Reason);
    return Results.NoContent();
});
app.MapPost("/client/v1/leases/{lease}/fail", async (string lease, HttpContext ctx) =>
{
    FailRequest? body = await ctx.Request.ReadFromJsonAsync<FailRequest>(ComputeProtocol.Json);
    store.Fail(lease, HostOf(ctx, ctx.Request.Query["client"]), body?.Reason);
    return Results.NoContent();
});

try { await app.StartAsync(); }
catch (IOException ex) { return Fail(1, $"cannot listen on {listen}: {ex.Message}"); }
string address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
Console.WriteLine($"server: {GridSim.Core.BuildInfo.InformationalVersion}  data {dataDir}");
Console.WriteLine($"server: lease {leaseSeconds} s, {attempts} attempt(s) per partition; {(tls ? "TLS with client certificates" : "loopback, no TLS")}; no outbound connections");
Console.WriteLine($"server: {(requireClass ? "a bit-identity class is required to run work" : "no class required")}; commissioning gap {commissionGap} s, classes last {classDays} days{(allowUnsupported ? "; UNSUPPORTED BUILDs may be commissioned (development only)" : "")}");
Console.WriteLine($"server: user token {Path.Combine(dataDir, "user.token")}" + (tls ? $"   site authority {Path.Combine(pkiDir, "ca.pem")}" : $"   client token {Path.Combine(dataDir, "client.token")}"));
if (audit is not null) Console.WriteLine($"server: audit log {audit.FilePath}");
Console.WriteLine($"server: listening {address}");
Console.Out.Flush();
Audit("compute-start", $"listen={address} tls={(tls ? "yes" : "no")}");
await app.WaitForShutdownAsync();
audit?.Dispose();
lockFile.Dispose();
return 0;

static int Fail(int code, string message)
{
    Console.Error.WriteLine("error: GridSim.Compute.Server: " + message + ".");
    if (code == 2) Console.Error.WriteLine(Usage);
    return code;
}

static bool Bearer(HttpContext ctx, string expected)
{
    string header = ctx.Request.Headers.Authorization.ToString();
    byte[] given = Encoding.UTF8.GetBytes(header.StartsWith("Bearer ", StringComparison.Ordinal) ? header[7..] : "");
    return CryptographicOperations.FixedTimeEquals(given, Encoding.UTF8.GetBytes(expected));
}

// A token file holds 64 lower-case hex digits. It is made on first start (readable by the server's own account, as
// the data folder is) and read on every start after; a damaged one is refused rather than replaced.
static string Token(string path)
{
    if (File.Exists(path))
    {
        string text = File.ReadAllText(path).Trim();
        if (!ComputeProtocol.IsToken(text)) throw new InvalidDataException(path + " is not a token file (64 lower-case hex digits).");
        return text;
    }
    string token = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
    using (var fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        fs.Write(Encoding.ASCII.GetBytes(token + "\n"));
    return token;
}

static Task Error(HttpContext ctx, int status, string kind, string message)
{
    ctx.Response.StatusCode = status;
    return ctx.Response.WriteAsJsonAsync(new ErrorBody(new ErrorDetail(kind, message)), ComputeProtocol.Json);
}
