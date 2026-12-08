using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using GridSim.Core.Compute;
using GridSim.Core.Diagnostics.SupplyChain;
using GridSim.Core.Integrity;
using GridSim.Core.Journal;
using GridSim.Core.Numerics;

namespace GridSim.Cli;

/// <summary>
/// Compute service phase 3 (technical ch. 51): <c>gridsim integrity</c>. Runs fixed known-answer workloads and checks
/// that this machine reproduces, bit for bit, the digests a reference host produced for the same build. It answers one
/// narrow question: did this machine, running this build under this contract, reproduce the expected bits on this run?
/// A pass is not a health check; a divergence means investigate, never faulty silicon; nothing here condemns a CPU.
/// </summary>
internal static class IntegrityCommand
{
    private const string Usage =
        "usage: gridsim integrity [run] [--set core/1|lin/1|iter/1|reduce/1|all] [--workload <id[,id...]>] [--contract default|any-simd]\n" +
        "                         [--repeat 5] [--threads 1] [--core <list>] [--duration <30s|30m|4h>] [--journal-dir <dir>] [--host-label <text>]\n" +
        "                         [--references <file>] [--allow-unsupported-build]\n" +
        "       gridsim integrity list\n" +
        "       gridsim integrity references --out <file> [--set all]\n" +
        "       gridsim integrity show <journal-dir> [--verify]\n" +
        "       gridsim integrity export <journal-dir> --out <file> [--omit <field,...>]";

    private const string Reproduced = "Reproduced", Divergent = "Divergent", Outside = "Outside contract", Inconclusive = "Inconclusive";
    private const string JournalSchema = "gridsim-integrity/1";

    private sealed class Refused(int exit, string message) : Exception(message)
    {
        public int Exit { get; } = exit;
    }

    public static int Run(List<string> arguments, string root)
    {
        try
        {
            if (arguments.Any(t => t == "--gpu" || t.StartsWith("--gpu=", StringComparison.Ordinal)))
                throw new Refused(CliExit.Usage, "integrity does not take --gpu: a GPU solve is outside the bit-identity contract");
            string action = arguments.Count > 1 && !arguments[1].StartsWith("--", StringComparison.Ordinal) ? arguments[1].ToLowerInvariant() : "run";
            List<string> rest = arguments.Skip(arguments.Count > 1 && !arguments[1].StartsWith("--", StringComparison.Ordinal) ? 2 : 1).ToList();
            return action switch
            {
                "run" => RunWorkloads(rest, root),
                "list" => List(rest),
                "references" => MakeReferences(rest, root),
                "show" => Show(rest),
                "export" => Export(rest),
                _ => throw new Refused(CliExit.Usage, $"'{arguments[1]}' is not an integrity action (run, list, references, show or export)")
            };
        }
        catch (Refused r)
        {
            Console.Error.WriteLine("error: integrity: " + r.Message + ".");
            if (r.Exit == CliExit.Usage) Console.Error.WriteLine(Usage);
            return r.Exit;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        {
            Console.Error.WriteLine("integrity: " + CliExit.UserMessage(ex));
            return CliExit.InputError;
        }
    }

    // ---- Arguments ---------------------------------------------------------------------------------------------------

    private static (List<string> Positional, Dictionary<string, string> Values, HashSet<string> Switches) Parse(
        List<string> a, string[] valueFlags, string[] switchFlags, string action)
    {
        var positional = new List<string>();
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        var switches = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < a.Count; i++)
        {
            string t = a[i];
            if (!t.StartsWith("--", StringComparison.Ordinal)) { positional.Add(t); continue; }
            if (switchFlags.Contains(t))
            {
                if (!switches.Add(t)) throw new Refused(CliExit.Usage, $"{t} was given twice");
                continue;
            }
            if (!valueFlags.Contains(t))
                throw new Refused(CliExit.Usage, $"{t} is not an option of integrity {action} (it takes {string.Join(", ", valueFlags.Concat(switchFlags))})");
            if (i + 1 >= a.Count || a[i + 1].StartsWith("--", StringComparison.Ordinal)) throw new Refused(CliExit.Usage, $"{t} expected a value but none was given");
            if (!values.TryAdd(t, a[++i])) throw new Refused(CliExit.Usage, $"{t} was given twice");
        }
        return (positional, values, switches);
    }

    private static List<IntegrityWorkload> Select(string? set, string? workloads)
    {
        set ??= "core/1";
        if (set != "all" && !IntegrityWorkloads.Sets.Contains(set))
            throw new Refused(CliExit.Usage, $"--set '{set}' is not a workload set ({string.Join(", ", IntegrityWorkloads.Sets)} or all)");
        List<IntegrityWorkload> inSet = IntegrityWorkloads.All.Where(w => set == "all" || w.Set == set).ToList();
        if (workloads is null) return inSet;
        var chosen = new List<IntegrityWorkload>();
        foreach (string id in workloads.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            IntegrityWorkload w = inSet.FirstOrDefault(x => x.Id == id)
                ?? throw new Refused(CliExit.Usage, $"--workload '{id}' is not in set {set}");
            if (!chosen.Contains(w)) chosen.Add(w);
        }
        if (chosen.Count == 0) throw new Refused(CliExit.Usage, "--workload named no workload");
        return chosen;
    }

    private static int Positive(Dictionary<string, string> v, string flag, int fallback, int max)
    {
        if (!v.TryGetValue(flag, out string? s)) return fallback;
        if (!int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out int n) || n < 1 || n > max)
            throw new Refused(CliExit.Usage, $"{flag} expected a whole number from 1 to {max} but got '{s}'");
        return n;
    }

    private static TimeSpan? Duration(string? s)
    {
        if (s is null) return null;
        if (s.Length >= 2 && s[^1] is 's' or 'm' or 'h' &&
            int.TryParse(s[..^1], NumberStyles.None, CultureInfo.InvariantCulture, out int n) && n > 0)
        {
            TimeSpan d = s[^1] switch { 's' => TimeSpan.FromSeconds(n), 'm' => TimeSpan.FromMinutes(n), _ => TimeSpan.FromHours(n) };
            if (d <= TimeSpan.FromDays(7)) return d;
        }
        throw new Refused(CliExit.Usage, $"--duration expected a whole number followed by s, m or h (30s, 30m, 4h; at most 7 days) but got '{s}'");
    }

    private static List<int>? Cores(string? s)
    {
        if (s is null) return null;
        var cores = new SortedSet<int>();
        foreach (string part in s.Split(',', StringSplitOptions.TrimEntries))
        {
            int dash = part.IndexOf('-');
            if (dash > 0 && int.TryParse(part[..dash], NumberStyles.None, CultureInfo.InvariantCulture, out int a)
                && int.TryParse(part[(dash + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out int b) && a <= b)
                for (int c = a; c <= b; c++) cores.Add(c);
            else if (int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out int c)) cores.Add(c);
            else throw new Refused(CliExit.Usage, $"--core expected logical core numbers such as 0, 0,2 or 0-3 but got '{s}'");
        }
        int max = Math.Min(Environment.ProcessorCount, 64);
        if (cores.Count == 0 || cores.Max >= max)
            throw new Refused(CliExit.Usage, $"--core names a core this machine does not have (it has logical cores 0 to {Environment.ProcessorCount - 1}; at most 64 can be pinned)");
        return cores.ToList();
    }

    // ---- Running one workload once -----------------------------------------------------------------------------------

    private sealed record Observation(string? Digest, byte[]? Document, string? Problem, long Milliseconds);

    private static (string Exe, List<string> Prefix) Self()
    {
        string? path = Environment.ProcessPath;
        string name = Path.GetFileNameWithoutExtension(path ?? "");
        if (path is null || name.Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            return ("dotnet", [Path.Combine(AppContext.BaseDirectory, "gridsim.dll")]);
        return (path, []);
    }

    private static Observation Observe(IntegrityWorkload w, string root, int threads, List<int>? cores, string scratch)
    {
        var clock = Stopwatch.StartNew();
        if (w.Kind == WorkloadKind.Reduction)
        {
            byte[] doc = IntegrityWorkloads.RunReduction(w.Id, threads);
            return new Observation(IntegrityWorkloads.Digest(doc), doc, null, clock.ElapsedMilliseconds);
        }
        string resultPath = Path.Combine(scratch, "result.json");
        if (File.Exists(resultPath)) File.Delete(resultPath);
        (string exe, List<string> prefix) = Self();
        var psi = new ProcessStartInfo(exe) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, WorkingDirectory = scratch };
        foreach (string a in prefix.Concat(w.Arguments(root)).Concat(["--json", resultPath])) psi.ArgumentList.Add(a);
        using Process p = Process.Start(psi) ?? throw new IOException("gridsim did not start");
        if (cores is not null && (OperatingSystem.IsWindows() || OperatingSystem.IsLinux()))
        {
            long mask = 0;
            foreach (int c in cores) mask |= 1L << c;
            try { p.ProcessorAffinity = (nint)mask; }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }
        Task<string> stdout = p.StandardOutput.ReadToEndAsync(), stderr = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(TimeSpan.FromMinutes(10)))
        {
            try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            return new Observation(null, null, "timeout: the workload ran for more than 10 minutes", clock.ElapsedMilliseconds);
        }
        p.WaitForExit();
        _ = stdout.Result;
        string err = stderr.Result.Trim();
        if (p.ExitCode is not (0 or 3) || !File.Exists(resultPath))
            return new Observation(null, null, $"workload-failed: gridsim exited {p.ExitCode}{(err.Length > 0 ? ": " + err.Split('\n')[0].Trim() : "")}", clock.ElapsedMilliseconds);
        byte[] canonical = IntegrityWorkloads.Canonical(File.ReadAllBytes(resultPath), w.Arguments(root)[0]);
        return new Observation(IntegrityWorkloads.Digest(canonical), canonical, null, clock.ElapsedMilliseconds);
    }

    private static string InputDigest(string input)
    {
        if (input.StartsWith("resource:", StringComparison.Ordinal))
        {
            using Stream? s = typeof(GridSim.Core.BuildInfo).Assembly.GetManifestResourceStream(input["resource:".Length..]);
            if (s is null) return "missing";
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            return IntegrityWorkloads.Digest(ms.ToArray());
        }
        return File.Exists(input) ? IntegrityWorkloads.Digest(File.ReadAllBytes(input)) : "missing";
    }

    // ---- references --------------------------------------------------------------------------------------------------

    private static int MakeReferences(List<string> a, string root)
    {
        (List<string> pos, Dictionary<string, string> v, _) = Parse(a, ["--out", "--set"], [], "references");
        if (pos.Count > 0) throw new Refused(CliExit.Usage, $"'{pos[0]}' is extra");
        if (!v.TryGetValue("--out", out string? output)) throw new Refused(CliExit.Usage, "integrity references needs --out <file>");
        if (File.Exists(output)) throw new Refused(CliExit.InputError, $"{output} exists; a reference set is never overwritten");
        List<IntegrityWorkload> workloads = Select(v.GetValueOrDefault("--set") ?? "all", null);
        string scratch = Directory.CreateTempSubdirectory("gridsim-integrity-").FullName;
        var refs = new List<WorkloadReference>();
        try
        {
            foreach (IntegrityWorkload w in workloads)
            {
                // Twice: a host that does not reproduce itself cannot make references.
                Observation first = Observe(w, root, 1, null, scratch), second = Observe(w, root, 1, null, scratch);
                if (first.Problem is not null) throw new Refused(CliExit.Verdict, $"{w.Id}: {first.Problem}");
                if (second.Problem is not null) throw new Refused(CliExit.Verdict, $"{w.Id}: {second.Problem}");
                if (first.Digest != second.Digest) throw new Refused(CliExit.Verdict, $"{w.Id} gave two different digests on this host; it cannot be a reference host");
                refs.Add(new WorkloadReference(w.Id, w.Set, w.Version, first.Digest!, Encoding.UTF8.GetString(first.Document!),
                    w.Inputs(root).Select(InputDigest).ToList()));
                Console.WriteLine($"{w.Id,-24} {first.Digest}");
            }
        }
        finally { try { Directory.Delete(scratch, true); } catch (IOException) { } }
        var set = new IntegrityReferences(IntegrityReferences.SchemaTag, GridSim.Core.BuildInfo.InformationalVersion, BuildStatus.Current,
            Environment.Version.Major, SimdCapabilities.Tier.ToString(), DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture), refs);
        using (var fs = new FileStream(output, FileMode.CreateNew, FileAccess.Write)) fs.Write(set.ToBytes());
        Console.WriteLine($"reference set {set.Id[..16]}  build {set.Build} ({set.BuildStatus}), .NET {set.Dotnet}, {set.SimdTier}: {output}");
        return CliExit.Ok;
    }

    // ---- list --------------------------------------------------------------------------------------------------------

    private static int List(List<string> a)
    {
        (List<string> pos, _, _) = Parse(a, [], [], "list");
        if (pos.Count > 0) throw new Refused(CliExit.Usage, $"'{pos[0]}' is extra");
        foreach (string set in IntegrityWorkloads.Sets)
        {
            Console.WriteLine(set);
            foreach (IntegrityWorkload w in IntegrityWorkloads.All.Where(w => w.Set == set))
                Console.WriteLine($"  {w.Id,-24} v{w.Version}  threads {string.Join(",", w.DeclaredThreads)}  {w.Purpose}");
        }
        Console.WriteLine("contracts: default (tier A, the declared thread counts, the reference set's SIMD tier), any-simd (any SIMD tier)");
        IntegrityReferences? embedded = IntegrityReferences.Embedded();
        Console.WriteLine(embedded is null
            ? "references: this build carries none (a development build); make a set with 'gridsim integrity references --out <file>'"
            : $"references: {embedded.Id[..16]} for {embedded.Build} ({embedded.BuildStatus}), .NET {embedded.Dotnet}, {embedded.SimdTier}");
        Console.WriteLine("known exceptions: amd-zen1 (AuthenticAMD family 23 models 1, 17, 32): deterministic, not bit-identical to other machines");
        return CliExit.Ok;
    }

    // ---- run ---------------------------------------------------------------------------------------------------------

    private static int RunWorkloads(List<string> a, string root)
    {
        (List<string> pos, Dictionary<string, string> v, HashSet<string> sw) = Parse(a,
            ["--set", "--workload", "--contract", "--repeat", "--threads", "--core", "--duration", "--journal-dir", "--host-label", "--references"],
            ["--allow-unsupported-build"], "run");
        if (pos.Count > 0) throw new Refused(CliExit.Usage, $"'{pos[0]}' is extra");
        List<IntegrityWorkload> workloads = Select(v.GetValueOrDefault("--set"), v.GetValueOrDefault("--workload"));
        string contract = v.GetValueOrDefault("--contract") ?? "default";
        if (contract is not ("default" or "any-simd")) throw new Refused(CliExit.Usage, $"--contract '{contract}' is not a contract (default or any-simd)");
        int repeats = Positive(v, "--repeat", 5, 100_000);
        int threads = Positive(v, "--threads", 1, 1024);
        if (threads > Environment.ProcessorCount) throw new Refused(CliExit.Usage, $"--threads {threads} is more than this machine's {Environment.ProcessorCount} logical cores");
        List<int>? cores = Cores(v.GetValueOrDefault("--core"));
        TimeSpan? soak = Duration(v.GetValueOrDefault("--duration"));
        string? label = v.GetValueOrDefault("--host-label");
        bool allowUnsupported = sw.Contains("--allow-unsupported-build");

        IntegrityReferences references = v.TryGetValue("--references", out string? refFile)
            ? IntegrityReferences.Parse(File.ReadAllBytes(refFile))
            : IntegrityReferences.Embedded() ?? throw new Refused(CliExit.InputError,
                "this build carries no reference set (a development build); make one on a reference host with 'gridsim integrity references --out <file>' and give it with --references");

        IntegrityHost host = IntegrityHost.Current();
        string pseudonym = IntegrityHost.Pseudonym();
        string journal = Path.GetFullPath(v.GetValueOrDefault("--journal-dir")
            ?? Path.Combine("results", "integrity", pseudonym + "-" + DateTime.UtcNow.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture)));
        if (File.Exists(journal) || (Directory.Exists(journal) && Directory.EnumerateFileSystemEntries(journal).Any()))
            throw new Refused(CliExit.InputError, $"the journal folder {journal} is not empty; give a new one with --journal-dir");
        Directory.CreateDirectory(journal);
        Directory.CreateDirectory(Path.Combine(journal, "divergences"));

        string build = GridSim.Core.BuildInfo.InformationalVersion;
        string status = BuildStatus.Current;
        string runtime = Environment.Version.ToString();
        var manifest = new JsonObject
        {
            ["schema"] = JournalSchema,
            ["created_utc"] = Now(),
            ["build"] = build, ["build_status"] = status, ["runtime"] = runtime,
            ["contract"] = contract, ["precision_tier"] = "A",
            ["reference_set"] = references.Id, ["reference_build"] = references.Build, ["reference_simd"] = references.SimdTier,
            ["workloads"] = new JsonArray(workloads.Select(w => (JsonNode)w.Id).ToArray()),
            ["repeats"] = repeats, ["threads"] = threads,
            ["cores"] = cores is null ? "any" : string.Join(",", cores),
            ["duration_seconds"] = soak is null ? 0 : (long)soak.Value.TotalSeconds,
            ["allow_unsupported_build"] = allowUnsupported
        };
        byte[] manifestBytes = CanonicalJson.Encode(manifest);
        File.WriteAllBytes(Path.Combine(journal, "manifest.json"), manifestBytes);
        File.WriteAllBytes(Path.Combine(journal, "host.json"), CanonicalJson.Encode(host.ToJson(pseudonym, label)));
        string head = ChainedJsonl.Hash(manifestBytes);
        string runs = Path.Combine(journal, "runs.jsonl");
        File.WriteAllBytes(runs, []);

        Console.WriteLine($"    GridSim integrity  -  {Now()}");
        Console.WriteLine($"    build:   {build}  ({status})   runtime .NET {runtime}");
        Console.WriteLine($"    host:    {pseudonym} (pseudonym)  {host.Os} {host.Arch}  {host.LogicalCores} logical cores");
        Console.WriteLine($"    cpu:     {(host.CpuFamily == "unknown" ? "unknown  (the operating system did not report family, model and stepping)" : $"{host.CpuVendor} family {host.CpuFamily} model {host.CpuModel} stepping {host.CpuStepping}")}");
        Console.WriteLine($"    simd:    {host.SimdTier}  FMA={host.Fma}");
        Console.WriteLine($"    contract: {contract}   tier A  threads {threads}   reference set {references.Id[..16]} ({references.Build}, {references.SimdTier})");

        using var cancel = new CancellationTokenSource();
        ConsoleCancelEventHandler onCancel = (_, e) => { e.Cancel = true; cancel.Cancel(); };
        Console.CancelKeyPress += onCancel;
        string scratch = Directory.CreateTempSubdirectory("gridsim-integrity-").FullName;
        var counts = workloads.ToDictionary(w => w.Id, _ => new int[4]);   // reproduced, divergent, outside, inconclusive
        int seq = 0;
        string? stopped = null;
        var soakClock = Stopwatch.StartNew();
        try
        {
            void Repeat(IntegrityWorkload w)
            {
                seq++;
                string started = Now();
                WorkloadReference? reference = references.For(w.Id);
                List<string> inputs = w.Inputs(root).Select(InputDigest).ToList();
                string? outside = OutsideReason(w, reference, references, inputs, threads, contract, host, status, allowUnsupported);
                Observation? obs = outside is null ? Observe(w, root, threads, w.Kind == WorkloadKind.Cli ? cores : null, scratch) : null;
                string outcome = outside is not null ? Outside : obs!.Problem is not null ? Inconclusive : obs.Digest == reference!.Digest ? Reproduced : Divergent;
                JsonObject? divergence = null;
                if (outcome == Divergent)
                {
                    divergence = DivergenceOf(w, root, reference!, obs!.Document!);
                    File.WriteAllBytes(Path.Combine(journal, "divergences", $"{seq:D6}-{w.Id}.json"), CanonicalJson.Encode(new JsonObject
                    {
                        ["seq"] = seq, ["workload"] = w.Id, ["reference_digest"] = reference!.Digest, ["observed_digest"] = obs.Digest,
                        ["divergence"] = divergence.DeepClone(), ["observed_document"] = Encoding.UTF8.GetString(obs.Document!)
                    }));
                }
                var line = new JsonObject
                {
                    ["schema"] = JournalSchema,
                    ["started_utc"] = started,
                    ["duration_ms"] = obs?.Milliseconds ?? 0,
                    ["workload"] = w.Id, ["workload_version"] = w.Version, ["set"] = w.Set,
                    ["input_digest"] = string.Join(",", inputs),
                    ["contract"] = contract, ["reference_set"] = references.Id,
                    ["reference_digest"] = reference?.Digest, ["observed_digest"] = obs?.Digest,
                    ["outcome"] = outcome,
                    ["reason"] = outside ?? obs?.Problem,
                    ["divergence"] = divergence,
                    ["threads"] = threads,
                    ["cores_pinned"] = w.Kind == WorkloadKind.Cli && cores is not null
                        ? (OperatingSystem.IsWindows() || OperatingSystem.IsLinux() ? string.Join(",", cores) : "not pinned")
                        : "not pinned",
                    ["simd"] = host.SimdTier, ["fma"] = host.Fma, ["precision_tier"] = "A",
                    ["build"] = build, ["build_status"] = status, ["runtime"] = runtime, ["os"] = host.Os, ["arch"] = host.Arch,
                    ["operating_conditions"] = new JsonObject
                    {
                        ["cpu_temp_c"] = "unknown", ["cpu_clock_mhz"] = "unknown", ["throttled"] = "unknown", ["memory_free_mib"] = "unknown"
                    },
                    ["host_pseudonym"] = pseudonym
                };
                head = ChainedJsonl.Append(runs, line, seq, head);
                counts[w.Id][outcome switch { Reproduced => 0, Divergent => 1, Outside => 2, _ => 3 }]++;
            }

            for (int r = 0; r < repeats && stopped is null; r++)
                foreach (IntegrityWorkload w in workloads)
                {
                    if (cancel.IsCancellationRequested) { stopped = "interrupted"; break; }
                    Repeat(w);
                }
            soakClock.Restart();
            while (soak is not null && stopped is null && soakClock.Elapsed < soak.Value)
                foreach (IntegrityWorkload w in workloads)
                {
                    if (cancel.IsCancellationRequested) { stopped = "interrupted"; break; }
                    Repeat(w);
                    if (soakClock.Elapsed >= soak.Value) break;
                }
        }
        finally
        {
            Console.CancelKeyPress -= onCancel;
            try { Directory.Delete(scratch, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        int reproduced = counts.Values.Sum(c => c[0]), divergent = counts.Values.Sum(c => c[1]),
            outsideCount = counts.Values.Sum(c => c[2]), inconclusive = counts.Values.Sum(c => c[3]);
        string verdict = divergent > 0 ? Divergent
            : inconclusive > 0 || stopped is not null ? Inconclusive
            : reproduced == 0 ? Outside
            : Reproduced;
        bool classEligible = verdict == Reproduced && outsideCount == 0 && repeats >= 25 && (soak?.TotalSeconds ?? 0) >= 1800
                             && workloads.Count == IntegrityWorkloads.All.Count && status == BuildStatus.Release;
        var summary = new JsonObject
        {
            ["schema"] = JournalSchema,
            ["finished_utc"] = Now(),
            ["verdict"] = verdict,
            ["reason"] = stopped,
            ["repeats"] = seq, ["reproduced"] = reproduced, ["divergent"] = divergent, ["outside_contract"] = outsideCount, ["inconclusive"] = inconclusive,
            ["host_pseudonym"] = pseudonym,
            ["class_eligible"] = classEligible,
            ["soak_seconds"] = soak is null ? 0 : (long)Math.Min(soakClock.Elapsed.TotalSeconds, soak.Value.TotalSeconds),
            ["lines"] = seq,
            ["journal_head"] = head
        };
        File.WriteAllBytes(Path.Combine(journal, "summary.json"), CanonicalJson.Encode(summary));

        Console.WriteLine($"{"workload",-24}{"repeats",8}{"reproduced",12}{"divergent",11}{"outside",9}{"inconclusive",14}");
        foreach (IntegrityWorkload w in workloads)
        {
            int[] c = counts[w.Id];
            Console.WriteLine($"{w.Id,-24}{c.Sum(),8}{c[0],12}{c[1],11}{c[2],9}{c[3],14}");
        }
        foreach (JsonObject l in ChainedJsonl.Read(runs).Where(l => l["outcome"]?.GetValue<string>() is Divergent or Outside or Inconclusive).Take(10))
        {
            string o = l["outcome"]!.GetValue<string>();
            Console.WriteLine();
            Console.WriteLine($"{o.ToUpperInvariant()}  {l["workload"]}  repeat {l["seq"]}" + (l["reason"] is JsonNode rs ? $"  ({rs})" : ""));
            if (o == Divergent && l["divergence"] is JsonObject d)
                Console.WriteLine($"  reference sha256:{l["reference_digest"]}   observed sha256:{l["observed_digest"]}\n" +
                                  $"  first differing value: {d["first_field"]}   max distance: {d["max_ulp"]} ulp ({d["max_abs_diff"]} absolute)   values affected: {d["values_affected"]}");
        }
        Console.WriteLine();
        Console.WriteLine($"verdict: {verdict}" + (verdict == Outside ? "    nothing was eligible, so nothing was compared." : ""));
        Console.WriteLine(verdict switch
        {
            Reproduced => "         This means the expected bits were reproduced on this run.\n         It does not mean this machine is healthy, or that other workloads would reproduce.",
            Divergent => "         A divergence means investigate. It does not mean the silicon is faulty.\n         Next: repeat on this host (new process), then on a second host. See manual ch. 42.",
            Inconclusive => "         The run could not decide" + (stopped is not null ? $" ({stopped})" : "") + ". It is not a pass.",
            _ => "         Exact equivalence was never promised for this configuration. No claim is possible."
        });
        Console.WriteLine($"journal: {journal}  ({seq} lines, head {head[..16]}){(classEligible ? "  class-eligible" : "")}");
        return verdict == Reproduced ? CliExit.Ok : CliExit.Verdict;
    }

    private static string Now() => DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    /// <summary>Why a repeat is outside the execution contract (no comparison is made), or null when it is eligible.</summary>
    private static string? OutsideReason(IntegrityWorkload w, WorkloadReference? reference, IntegrityReferences set, List<string> inputs,
        int threads, string contract, IntegrityHost host, string status, bool allowUnsupported)
    {
        if (reference is null) return "no-reference: the reference set has no entry for this workload";
        if (reference.Version != w.Version) return $"workload-version: the reference is for version {reference.Version}";
        if (set.Build != GridSim.Core.BuildInfo.InformationalVersion) return $"build-mismatch: the references are for {set.Build}";
        if (set.Dotnet != Environment.Version.Major) return $"runtime-mismatch: the references are for .NET {set.Dotnet}";
        if (status != BuildStatus.Release && !allowUnsupported) return "unsupported-build: an UNSUPPORTED BUILD is never eligible (give --allow-unsupported-build for development checks)";
        if (!w.DeclaredThreads.Contains(threads)) return $"threads-not-declared: {w.Id} declares threads {string.Join(",", w.DeclaredThreads)}";
        if (contract == "default" && set.SimdTier != host.SimdTier) return $"simd-tier: the references were made on {set.SimdTier}, this host runs {host.SimdTier} (use --contract any-simd)";
        if (host.KnownException == "amd-zen1") return "known-exception: first-generation AMD Zen is deterministic but not bit-identical to other machines";
        if (!inputs.SequenceEqual(reference.InputDigests)) return "input-differs: an input file is not the one the reference read";
        return null;
    }

    /// <summary>Where an observed document first differs from the reference document, with its distance in ulps, through
    /// the same field comparison <c>breaking-change validate</c> uses.</summary>
    private static JsonObject DivergenceOf(IntegrityWorkload w, string root, WorkloadReference reference, byte[] observed)
    {
        string verb = w.Kind == WorkloadKind.Cli ? w.Arguments(root)[0] : "integrity-reduction";
        FileComparison cmp = ResultCompare.Compare("result.json", Encoding.UTF8.GetBytes(reference.Document), observed, verb,
            s => s, s => s, VolatileFields.Default);
        List<FieldDifference> fields = cmp.Fields;
        if (fields.Count == 0 && w.Kind == WorkloadKind.Reduction)
        {
            // A reduction's values are 64-bit patterns written as hex text: compare them as the doubles they are.
            using JsonDocument a = JsonDocument.Parse(reference.Document), b = JsonDocument.Parse(observed);
            foreach (string k in new[] { "sum", "dot", "squares" })
            {
                double x = IntegrityWorkloads.FromBits(a.RootElement.GetProperty(k).GetString()!), y = IntegrityWorkloads.FromBits(b.RootElement.GetProperty(k).GetString()!);
                if (BitConverter.DoubleToInt64Bits(x) == BitConverter.DoubleToInt64Bits(y)) continue;
                ulong ulps = (ulong)Math.Abs(BitConverter.DoubleToInt64Bits(x) - BitConverter.DoubleToInt64Bits(y));
                fields.Add(new FieldDifference { File = "result.json", Field = "$." + k, Kind = "number", MaxUlps = ulps, MaxAbsDiff = Math.Abs(x - y), Count = 1 });
            }
        }
        FieldDifference? first = fields.FirstOrDefault();
        return new JsonObject
        {
            ["values_affected"] = fields.Sum(f => f.Count),
            ["fields_affected"] = fields.Count,
            ["first_field"] = first?.Field ?? "(bytes)",
            ["max_ulp"] = fields.Max(f => f.MaxUlps) is ulong u ? u.ToString(CultureInfo.InvariantCulture) : "undefined",
            ["max_abs_diff"] = fields.Max(f => f.MaxAbsDiff) is double d ? d.ToString("R", CultureInfo.InvariantCulture) : "undefined"
        };
    }

    // ---- show and export ---------------------------------------------------------------------------------------------

    private sealed record JournalRead(JsonObject Manifest, JsonObject Host, ChainVerification Chain, JsonObject? Summary, string? Problem);

    private static JournalRead ReadJournal(string dir)
    {
        string manifestPath = Path.Combine(dir, "manifest.json"), runs = Path.Combine(dir, "runs.jsonl");
        if (!File.Exists(manifestPath) || !File.Exists(runs) || !File.Exists(Path.Combine(dir, "host.json")))
            throw new Refused(CliExit.InputError, $"{dir} is not an integrity journal (manifest.json, host.json and runs.jsonl are required)");
        byte[] manifestBytes = File.ReadAllBytes(manifestPath);
        JsonObject manifest = JsonNode.Parse(manifestBytes) as JsonObject ?? throw new Refused(CliExit.InputError, "manifest.json is not a JSON object");
        if (manifest["schema"]?.GetValue<string>() != JournalSchema) throw new Refused(CliExit.InputError, $"{dir} is not a {JournalSchema} journal");
        JsonObject host = (JsonObject)JsonNode.Parse(File.ReadAllBytes(Path.Combine(dir, "host.json")))!;
        ChainVerification chain = ChainedJsonl.Verify(runs, ChainedJsonl.Hash(manifestBytes));
        string summaryPath = Path.Combine(dir, "summary.json");
        JsonObject? summary = File.Exists(summaryPath) ? JsonNode.Parse(File.ReadAllBytes(summaryPath)) as JsonObject : null;
        string? problem = !chain.Valid ? chain.Problem
            : !CanonicalJson.Encode(manifest).AsSpan().SequenceEqual(manifestBytes) ? "manifest.json is not in canonical form"
            : summary is null ? null
            : summary["journal_head"]?.GetValue<string>() != chain.HeadHash || summary["lines"]?.GetValue<long>() != chain.Count
                ? $"the summary closes the journal at {summary["lines"]} lines, head {summary["journal_head"]}, but runs.jsonl has {chain.Count} lines, head {chain.HeadHash} (lines were removed or added)"
            : null;
        return new JournalRead(manifest, host, chain, summary, problem);
    }

    private static int Show(List<string> a)
    {
        (List<string> pos, _, HashSet<string> sw) = Parse(a, [], ["--verify"], "show");
        if (pos.Count != 1) throw new Refused(CliExit.Usage, "integrity show needs one journal folder");
        JournalRead j = ReadJournal(pos[0]);
        Console.WriteLine($"journal   {Path.GetFullPath(pos[0])}");
        Console.WriteLine($"build     {j.Manifest["build"]}  ({j.Manifest["build_status"]})   contract {j.Manifest["contract"]}   reference set {j.Manifest["reference_set"]?.GetValue<string>()[..16]}");
        Console.WriteLine($"host      {j.Host["host_pseudonym"]}  {j.Host["os"]} {j.Host["arch"]}   label {j.Host["host_label"]?.ToString() ?? "none"}");
        Console.WriteLine($"lines     {j.Chain.Count}   chain {(j.Chain.Valid ? "intact" : "BROKEN: " + j.Chain.Problem)}");
        if (j.Summary is null)
            Console.WriteLine("verdict   Inconclusive  (no summary: the run ended before it finished; the lines above are the evidence it left)");
        else
            Console.WriteLine($"verdict   {j.Summary["verdict"]}   reproduced {j.Summary["reproduced"]}, divergent {j.Summary["divergent"]}, " +
                              $"outside {j.Summary["outside_contract"]}, inconclusive {j.Summary["inconclusive"]}   class-eligible {j.Summary["class_eligible"]}");
        if (!sw.Contains("--verify")) return CliExit.Ok;
        if (j.Problem is not null)
        {
            Console.WriteLine("verify    FAILED: " + j.Problem + ". Do not use this journal as evidence.");
            return CliExit.Verdict;
        }
        if (j.Summary is null)
        {
            Console.WriteLine("verify    the chain is intact, but the journal has no summary (an interrupted run): its lines cannot be shown complete.");
            return CliExit.Verdict;
        }
        Console.WriteLine($"verify    OK: {j.Chain.Count} lines chain from the manifest, and the summary closes them at head {j.Chain.HeadHash[..16]}.");
        return CliExit.Ok;
    }

    private static int Export(List<string> a)
    {
        (List<string> pos, Dictionary<string, string> v, _) = Parse(a, ["--out", "--omit"], [], "export");
        if (pos.Count != 1) throw new Refused(CliExit.Usage, "integrity export needs one journal folder");
        if (!v.TryGetValue("--out", out string? output)) throw new Refused(CliExit.Usage, "integrity export needs --out <file>");
        if (File.Exists(output)) throw new Refused(CliExit.InputError, $"{output} exists; an export never overwrites");
        JournalRead j = ReadJournal(pos[0]);
        string[] omit = (v.GetValueOrDefault("--omit") ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        foreach (string f in omit)
            if (!f.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '.')) throw new Refused(CliExit.Usage, $"--omit: '{f}' is not a field name");
        JsonObject host = (JsonObject)j.Host.DeepClone();
        JsonObject? summary = (JsonObject?)j.Summary?.DeepClone();
        List<JsonObject> lines = ChainedJsonl.Read(Path.Combine(pos[0], "runs.jsonl"));
        foreach (string f in omit)
        {
            Remove(host, f);
            if (summary is not null) Remove(summary, f);
            foreach (JsonObject l in lines) Remove(l, f);
        }
        var export = new JsonObject
        {
            ["schema"] = "gridsim-integrity-export/1",
            ["omitted"] = new JsonArray(omit.Select(o => (JsonNode)o).ToArray()),
            ["chain_verified"] = j.Problem is null,
            ["manifest"] = j.Manifest.DeepClone(),
            ["host"] = host,
            ["summary"] = summary,
            ["runs"] = new JsonArray(lines.Select(l => (JsonNode)l).ToArray())
        };
        using (var fs = new FileStream(output, FileMode.CreateNew, FileAccess.Write))
            fs.Write(Encoding.UTF8.GetBytes(export.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n"));
        Console.WriteLine($"exported {lines.Count} lines to {output}" + (omit.Length > 0 ? $" without {string.Join(", ", omit)}" : "") +
                          ". GridSim sends nothing; the file goes where you put it.");
        return CliExit.Ok;
    }

    private static void Remove(JsonObject o, string dotted)
    {
        string[] parts = dotted.Split('.');
        JsonObject? at = o;
        for (int i = 0; i < parts.Length - 1 && at is not null; i++) at = at[parts[i]] as JsonObject;
        at?.Remove(parts[^1]);
    }
}
