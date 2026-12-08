using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using GridSim.Core.Compute;
using GridSim.Core.Diagnostics;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// Compute service phase 2 (technical ch. 50): the address rules, the site PKI, TLS, one-use enrolment, client
/// certificates, the host register (drain, resume, remove), leases bound to their host, and the audit log. The
/// end-to-end tests run the real programs over TLS on loopback (a second machine is not available to a unit test run);
/// the result is still checked byte for byte against a standalone run. New tests; no existing test was changed.
/// </summary>
public sealed class ComputePhase2Tests : IDisposable
{
    private readonly string _root = R401Cases.NewRoot();
    private readonly List<Process> _processes = [];

    public void Dispose()
    {
        foreach (Process p in _processes)
        {
            try { if (!p.HasExited) p.Kill(entireProcessTree: true); p.WaitForExit(10_000); } catch (InvalidOperationException) { }
            p.Dispose();
        }
        try { Directory.Delete(_root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private string P(string name) => Path.Combine(_root, name);

    // ---- Address rules -----------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("127.0.0.1", AddressScope.Loopback)]
    [InlineData("127.9.8.7", AddressScope.Loopback)]
    [InlineData("::1", AddressScope.Loopback)]
    [InlineData("10.20.0.5", AddressScope.Private)]
    [InlineData("172.16.0.1", AddressScope.Private)]
    [InlineData("172.31.255.254", AddressScope.Private)]
    [InlineData("192.168.1.10", AddressScope.Private)]
    [InlineData("169.254.3.4", AddressScope.Private)]
    [InlineData("fd12:3456::1", AddressScope.Private)]
    [InlineData("fe80::1", AddressScope.Private)]
    [InlineData("::ffff:192.168.1.10", AddressScope.Private)]
    [InlineData("0.0.0.0", AddressScope.Unspecified)]
    [InlineData("::", AddressScope.Unspecified)]
    [InlineData("172.15.0.1", AddressScope.Public)]
    [InlineData("172.32.0.1", AddressScope.Public)]
    [InlineData("8.8.8.8", AddressScope.Public)]
    [InlineData("2001:db8::1", AddressScope.Public)]
    [InlineData("224.0.0.1", AddressScope.Public)]
    public void Addresses_are_classified(string address, AddressScope scope) =>
        Assert.Equal(scope, ComputeNetwork.Classify(IPAddress.Parse(address)));

    [Fact]
    public void Private_needs_the_flag_and_public_or_every_interface_is_never_allowed()
    {
        Assert.Null(ComputeNetwork.Refusal(IPAddress.Loopback, allowLan: false));
        Assert.NotNull(ComputeNetwork.Refusal(IPAddress.Parse("10.0.0.1"), allowLan: false));
        Assert.Null(ComputeNetwork.Refusal(IPAddress.Parse("10.0.0.1"), allowLan: true));
        Assert.NotNull(ComputeNetwork.Refusal(IPAddress.Any, allowLan: true));
        Assert.NotNull(ComputeNetwork.Refusal(IPAddress.Parse("8.8.8.8"), allowLan: true));
    }

    // ---- PKI ---------------------------------------------------------------------------------------------------------

    [Fact]
    public void A_client_certificate_chains_to_its_own_site_only_and_only_for_client_use()
    {
        PemPair site = ComputePki.CreateAuthority("site"), other = ComputePki.CreateAuthority("other");
        (string request, string key) = ComputePki.CreateClientRequest("ws-0417");
        using X509Certificate2 client = ComputePki.Load(ComputePki.SignClient(site, request, "ws-0417"));
        using X509Certificate2 siteCa = ComputePki.Load(site.CertificatePem), otherCa = ComputePki.Load(other.CertificatePem);
        Assert.True(ComputePki.IsIssuedBy(client, siteCa, clientAuth: true));
        Assert.False(ComputePki.IsIssuedBy(client, siteCa, clientAuth: false));
        Assert.False(ComputePki.IsIssuedBy(client, otherCa, clientAuth: true));
        Assert.Equal("CN=ws-0417", client.Subject);
        // The key pairs with the issued certificate; the authority never saw it.
        using X509Certificate2 withKey = ComputePki.WithKey(new PemPair(client.ExportCertificatePem(), key));
        Assert.True(withKey.HasPrivateKey);

        PemPair server = ComputePki.IssueServer(site, [IPAddress.Parse("10.20.0.5")]);
        using X509Certificate2 serverCert = ComputePki.Load(server.CertificatePem);
        Assert.True(ComputePki.IsIssuedBy(serverCert, siteCa, clientAuth: false));
        Assert.False(ComputePki.IsIssuedBy(serverCert, siteCa, clientAuth: true));
        Assert.Contains("10.20.0.5", serverCert.Extensions.OfType<X509SubjectAlternativeNameExtension>().Single()
            .EnumerateIPAddresses().Select(a => a.ToString()));
    }

    [Fact]
    public void A_tampered_certificate_request_is_refused()
    {
        PemPair site = ComputePki.CreateAuthority("site");
        (string request, _) = ComputePki.CreateClientRequest("ws-1");
        string body = request.Split('\n').Where(l => !l.StartsWith("-----", StringComparison.Ordinal)).Aggregate("", (a, b) => a + b.Trim());
        byte[] der = Convert.FromBase64String(body);
        der[^5] ^= 0x01;   // inside the signature
        string tampered = "-----BEGIN CERTIFICATE REQUEST-----\n" + Convert.ToBase64String(der) + "\n-----END CERTIFICATE REQUEST-----\n";
        Assert.ThrowsAny<System.Security.Cryptography.CryptographicException>(() => ComputePki.SignClient(site, tampered, "ws-1"));
    }

    // ---- The programs ------------------------------------------------------------------------------------------------

    private static string Dotnet() => Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } h ? h : "dotnet";

    private static string Built(string project)
    {
        string cli = CliProcess.BuiltCliDll();
        string tfmDir = Path.GetDirectoryName(cli)!;
        string cfg = Path.GetFileName(Path.GetDirectoryName(tfmDir)!), tfm = Path.GetFileName(tfmDir);
        string dll = Path.Combine(CliProcess.Root(), "src", project, "bin", cfg, tfm, project + ".dll");
        Assert.True(File.Exists(dll), "not built: " + dll);
        return dll;
    }

    private (Process Process, StringBuilder Output) Start(string dll, IEnumerable<string> args, bool readOut = true)
    {
        var output = new StringBuilder();
        var psi = new ProcessStartInfo(Dotnet()) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        psi.ArgumentList.Add(dll);
        foreach (string a in args) psi.ArgumentList.Add(a);
        Process p = Process.Start(psi)!;
        _processes.Add(p);
        p.ErrorDataReceived += (_, e) => { if (e.Data is not null) lock (output) output.Append("ERR ").Append(e.Data).Append('\n'); };
        p.BeginErrorReadLine();
        if (readOut)
        {
            p.OutputDataReceived += (_, e) => { if (e.Data is not null) lock (output) output.Append(e.Data).Append('\n'); };
            p.BeginOutputReadLine();
        }
        return (p, output);
    }

    private (int Exit, string Output) RunToEnd(string dll, params string[] args)
    {
        (Process p, StringBuilder output) = Start(dll, args);
        Assert.True(p.WaitForExit(90_000), "did not exit: " + string.Join(' ', args));
        p.WaitForExit();
        lock (output) return (p.ExitCode, output.ToString());
    }

    private sealed record Server(Process Process, string Url, string Data, StringBuilder Output)
    {
        public string UserToken => Path.Combine(Data, "user.token");
        public string ClientToken => Path.Combine(Data, "client.token");
        public string Ca => Path.Combine(Data, "pki", "ca.pem");
    }

    private Server StartServer(string data, params string[] extra)
    {
        (Process p, StringBuilder output) = Start(Built("GridSim.Compute.Server"), new[] { "--data", data, "--listen", "127.0.0.1:0" }.Concat(extra), readOut: false);
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < TimeSpan.FromSeconds(90))
        {
            Task<string?> line = p.StandardOutput.ReadLineAsync();
            if (!line.Wait(TimeSpan.FromSeconds(90)) || line.Result is null) break;
            lock (output) output.Append(line.Result).Append('\n');
            const string marker = "server: listening ";
            if (line.Result.StartsWith(marker, StringComparison.Ordinal))
            {
                string url = line.Result[marker.Length..].Trim();
                _ = Task.Run(async () => { string? l; while ((l = await p.StandardOutput.ReadLineAsync()) is not null) lock (output) output.Append(l).Append('\n'); });
                return new Server(p, url, data, output);
            }
        }
        throw new InvalidOperationException("the server did not start: " + output);
    }

    private Server StartTlsServer(string data, params string[] extra)
    {
        (int exit, string output) = RunToEnd(Built("GridSim.Compute.Server"), "--data", data, "--init-pki", "--hosts", "127.0.0.1");
        Assert.True(exit == 0, output);
        Server s = StartServer(data, extra);
        Assert.StartsWith("https://", s.Url);
        return s;
    }

    private static CliProcess.Result Compute(Server s, params string[] args) =>
        CliProcess.RunBuilt(new[] { "compute" }.Concat(args).Concat(["--server", s.Url, "--token-file", s.UserToken])
            .Concat(s.Url.StartsWith("https", StringComparison.Ordinal) ? ["--ca", s.Ca] : []).ToArray());

    private (Process Process, StringBuilder Output) StartTlsClient(Server s, string name, string state, params string[] extra) =>
        Start(Built("GridSim.Compute.Client"),
            new[] { "--server", s.Url, "--ca", s.Ca, "--state", state, "--name", name, "--gridsim", CliProcess.BuiltCliDll(),
                    "--scratch", P("scratch-" + name) }.Concat(extra));

    private static string JobIdOf(CliProcess.Result submitted)
    {
        Assert.True(submitted.ExitCode == 0, submitted.ToString());
        return submitted.StdOut.Split('\n')[0].Split(' ', StringSplitOptions.RemoveEmptyEntries)[1];
    }

    private string FiveJobStudy()
    {
        string dir = R401Cases.TwoBus(_root);
        string instants = string.Join(", ", new[] { "2026-06-01", "2027-02-01", "2028-02-01", "2029-02-01", "2030-02-01" }
            .Select((d, i) => "{ \"id\": \"t" + i + "\", \"instant\": \"" + d + "T00:00:00Z\" }"));
        string path = P("five.json");
        File.WriteAllText(path, R401Cases.TwoBusStudyCase(R401Cases.Bundle(dir), instants: instants), new UTF8Encoding(false));
        return path;
    }

    private string Standalone(string study)
    {
        string dir = P("standalone");
        if (!Directory.Exists(dir))
        {
            CliProcess.Result r = CliProcess.RunBuilt("study-case", study, "--out", dir, "--partition", "2");
            Assert.True(r.ExitCode is 0 or 3, r.ToString());
        }
        return dir;
    }

    private static void SameAsStandalone(string fetched, string standalone)
    {
        foreach (string f in Directory.GetFiles(fetched, "*", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(fetched, f);
            Assert.True(File.ReadAllBytes(f).AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(standalone, rel))), "differs: " + rel);
        }
        Assert.True(File.Exists(Path.Combine(fetched, "batch.json")));
    }

    private static string Enrolment(Server s)
    {
        CliProcess.Result e = Compute(s, "hosts", "enrol", "--enrol-minutes", "10");
        Assert.True(e.ExitCode == 0, e.ToString());
        string token = e.StdOut.Trim();
        Assert.True(ComputeProtocol.IsToken(token), e.StdOut);
        return token;
    }

    // ---- TLS end to end ----------------------------------------------------------------------------------------------

    [Fact]
    public void Over_tls_an_enrolled_client_gives_the_standalone_bytes_and_the_audit_log_verifies()
    {
        string study = FiveJobStudy();
        string standalone = Standalone(study);
        string auditLog = P("audit.log");
        Server server = StartTlsServer(P("data"), "--audit-log", auditLog);

        string token = Enrolment(server);
        (Process client, StringBuilder clientOut) = StartTlsClient(server, "ws-0417", P("state"), "--enrol", token, "--idle-exit", "4");
        string job = JobIdOf(Compute(server, "submit", study, "--partition", "2"));
        CliProcess.Result done = Compute(server, "status", job, "--wait");
        Assert.True(done.ExitCode == 0, done + clientOut.ToString() + server.Output);
        Assert.True(Compute(server, "fetch", job, "--out", P("fetched")).ExitCode == 0);
        SameAsStandalone(P("fetched"), standalone);
        Assert.True(client.WaitForExit(120_000));
        Assert.True(File.Exists(Path.Combine(P("state"), "client.pem")));

        CliProcess.Result hosts = Compute(server, "hosts");
        Assert.Contains("ws-0417", hosts.StdOut);
        Assert.Contains("ready", hosts.StdOut);
        Assert.Contains("certificate ", hosts.StdOut);

        // The token was used once: a second enrolment with it is refused.
        (int again, string againOut) = RunToEnd(Built("GridSim.Compute.Client"), "--server", server.Url, "--ca", server.Ca, "--state", P("state2"),
            "--name", "ws-0418", "--enrol", token, "--once", "--gridsim", CliProcess.BuiltCliDll());
        Assert.Equal(1, again);
        Assert.Contains("enrolment refused (401)", againOut);

        server.Process.Kill(entireProcessTree: true);
        server.Process.WaitForExit();
        IReadOnlyList<AuditLogEntry> entries = AuditLogFile.Load(auditLog);
        string all = string.Join("\n", entries.Select(e => e.Summary));
        foreach (string action in new[] { "compute-start", "compute-enrolment", "compute-enrol", "compute-submit", "compute-results" })
            Assert.Contains(action, all);
    }

    [Fact]
    public async Task Foreign_certificates_wrong_authorities_and_missing_tls_settings_are_refused()
    {
        Server server = StartTlsServer(P("data"));

        // A user without the site authority, or with another site's, cannot talk to the server.
        CliProcess.Result noCa = CliProcess.RunBuilt("compute", "status", "--server", server.Url, "--token-file", server.UserToken);
        Assert.Equal(2, noCa.ExitCode);
        PemPair other = ComputePki.CreateAuthority("other site");
        File.WriteAllText(P("other-ca.pem"), other.CertificatePem);
        CliProcess.Result wrongCa = CliProcess.RunBuilt("compute", "status", "--server", server.Url, "--token-file", server.UserToken, "--ca", P("other-ca.pem"));
        Assert.Equal(1, wrongCa.ExitCode);
        Assert.Contains("cannot be reached", wrongCa.StdErr);

        // A client certificate from another site's authority is refused at the client API.
        (string request, string key) = ComputePki.CreateClientRequest("intruder");
        string foreignCert = ComputePki.SignClient(other, request, "intruder");
        using X509Certificate2 siteCa = ComputePki.Load(File.ReadAllText(server.Ca));
        using var handler = new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = (_, cert, _, _) => cert is not null && ComputePki.IsIssuedBy(cert, siteCa, clientAuth: false),
            ClientCertificateOptions = ClientCertificateOption.Manual
        };
        handler.ClientCertificates.Add(ComputePki.WithKey(new PemPair(foreignCert, key)));
        using var http = new HttpClient(handler) { BaseAddress = new Uri(server.Url.TrimEnd('/') + "/") };
        using (HttpResponseMessage r = await http.PostAsJsonAsync("client/v1/claim", new ClaimRequest("intruder", "x", 10), ComputeProtocol.Json))
            Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
        // Nor does the client token open it over TLS: only an enrolled certificate does.
        using var plain = new HttpClient(new HttpClientHandler { ServerCertificateCustomValidationCallback = handler.ServerCertificateCustomValidationCallback })
            { BaseAddress = http.BaseAddress };
        plain.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", File.ReadAllText(server.ClientToken).Trim());
        using (HttpResponseMessage r = await plain.PostAsJsonAsync("client/v1/claim", new ClaimRequest("x", "x", 10), ComputeProtocol.Json))
            Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);

        // A client that is not enrolled and has no token stops at once.
        (int exit, string output) = RunToEnd(Built("GridSim.Compute.Client"), "--server", server.Url, "--ca", server.Ca, "--state", P("empty"), "--once",
            "--gridsim", CliProcess.BuiltCliDll());
        Assert.Equal(1, exit);
        Assert.Contains("not enrolled", output);
        // A PKI is never replaced in place.
        (int reinit, string reinitOut) = RunToEnd(Built("GridSim.Compute.Server"), "--data", P("data2"), "--init-pki", "--hosts", "127.0.0.1");
        Assert.Equal(0, reinit);
        (int twice, string twiceOut) = RunToEnd(Built("GridSim.Compute.Server"), "--data", P("data2"), "--init-pki", "--hosts", "127.0.0.1");
        Assert.Equal(1, twice);
        Assert.Contains("never replaced in place", twiceOut);
        _ = reinitOut;
    }

    [Fact]
    public void A_drained_host_gets_no_new_work_until_resumed_and_a_removed_host_is_refused()
    {
        string study = FiveJobStudy();
        string standalone = Standalone(study);
        Server server = StartTlsServer(P("data"));
        string token = Enrolment(server);
        (int enrolled, string enrolOut) = RunToEnd(Built("GridSim.Compute.Client"), "--server", server.Url, "--ca", server.Ca, "--state", P("state"),
            "--name", "ws-1", "--enrol", token, "--once", "--gridsim", CliProcess.BuiltCliDll());
        Assert.True(enrolled == 0, enrolOut);

        Assert.Equal(0, Compute(server, "hosts", "drain", "ws-1").ExitCode);
        string job = JobIdOf(Compute(server, "submit", study, "--partition", "2"));
        (int idle, string idleOut) = RunToEnd(Built("GridSim.Compute.Client"), "--server", server.Url, "--ca", server.Ca, "--state", P("state"),
            "--name", "ws-1", "--idle-exit", "2", "--gridsim", CliProcess.BuiltCliDll());
        Assert.True(idle == 0, idleOut);
        Assert.Contains("queued", Compute(server, "status", job).StdOut);

        Assert.Equal(0, Compute(server, "hosts", "resume", "ws-1").ExitCode);
        (Process client, _) = StartTlsClient(server, "ws-1", P("state"), "--idle-exit", "4");
        Assert.True(Compute(server, "status", job, "--wait").ExitCode == 0);
        Assert.True(Compute(server, "fetch", job, "--out", P("fetched")).ExitCode == 0);
        SameAsStandalone(P("fetched"), standalone);
        Assert.True(client.WaitForExit(120_000));

        Assert.Equal(0, Compute(server, "hosts", "remove", "ws-1").ExitCode);
        (int removed, string removedOut) = RunToEnd(Built("GridSim.Compute.Client"), "--server", server.Url, "--ca", server.Ca, "--state", P("state"),
            "--name", "ws-1", "--once", "--gridsim", CliProcess.BuiltCliDll());
        Assert.Equal(1, removed);
        Assert.Contains("refused this client's certificate", removedOut);
    }

    [Fact]
    public async Task A_lease_belongs_to_the_host_that_claimed_it()
    {
        string study = FiveJobStudy();
        Server server = StartServer(P("data"));
        JobIdOf(Compute(server, "submit", study, "--partition", "5"));
        using var http = new HttpClient { BaseAddress = new Uri(server.Url.TrimEnd('/') + "/") };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", File.ReadAllText(server.ClientToken).Trim());
        string build = CliProcess.RunBuilt("study-case", study, "--dry-run").StdOut.Split('\n').Single(l => l.StartsWith("build ", StringComparison.Ordinal))["build".Length..].Trim().Split(' ')[0];
        using HttpResponseMessage claimed = await http.PostAsJsonAsync("client/v1/claim", new ClaimRequest("a", build, Environment.Version.Major), ComputeProtocol.Json);
        Lease lease = (await claimed.Content.ReadFromJsonAsync<Lease>(ComputeProtocol.Json))!;
        using (HttpResponseMessage other = await http.PostAsync($"client/v1/leases/{lease.LeaseId}/heartbeat?client=b", null))
            Assert.Equal(HttpStatusCode.Forbidden, other.StatusCode);
        using (HttpResponseMessage own = await http.PostAsync($"client/v1/leases/{lease.LeaseId}/heartbeat?client=a", null))
            Assert.Equal("ok", (await own.Content.ReadFromJsonAsync<HeartbeatReply>(ComputeProtocol.Json))!.State);
    }

    [Fact]
    public void Listen_and_server_addresses_follow_the_rules()
    {
        string server = Built("GridSim.Compute.Server");
        (int a, string ao) = RunToEnd(server, "--data", P("d1"), "--listen", "10.1.2.3:0");
        Assert.Equal(2, a);
        Assert.Contains("give --allow-lan", ao);
        (int b, string bo) = RunToEnd(server, "--data", P("d2"), "--listen", "10.1.2.3:0", "--allow-lan");
        Assert.Equal(2, b);
        Assert.Contains("needs TLS", bo);
        (int c, string co) = RunToEnd(server, "--data", P("d3"), "--listen", "0.0.0.0:0", "--allow-lan");
        Assert.Equal(2, c);
        Assert.Contains("every interface", co);
        (int d, string dout) = RunToEnd(server, "--data", P("d4"), "--listen", "8.8.8.8:0", "--allow-lan");
        Assert.Equal(2, d);
        Assert.Contains("never uses a public address", dout);
        (int e, string eo) = RunToEnd(server, "--data", P("d5"), "--init-pki", "--hosts", "8.8.8.8");
        Assert.Equal(2, e);
        Assert.Contains("public", eo);

        string client = Built("GridSim.Compute.Client");
        File.WriteAllText(P("t.token"), new string('0', 64));
        (int f, string fo) = RunToEnd(client, "--server", "http://10.0.0.1:8470", "--token-file", P("t.token"), "--once");
        Assert.Equal(2, f);
        Assert.Contains("over https", fo);
        CliProcess.Result g = CliProcess.RunBuilt("compute", "status", "--server", "http://192.168.1.2:8470", "--token-file", P("t.token"));
        Assert.Equal(2, g.ExitCode);
        CliProcess.Result h = CliProcess.RunBuilt("compute", "status", "--server", "https://8.8.8.8:8470", "--token-file", P("t.token"), "--ca", P("x.pem"));
        Assert.Equal(2, h.ExitCode);
    }
}
