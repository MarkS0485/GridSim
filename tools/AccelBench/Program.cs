// experiment/accel-tier measurement harness. Commands:
//
//   probe
//       What the stock driver stack offers (GridSim.Drivers), then what ILGPU brought up (GridSim.Gpu).
//
//   pairscreen <case.m> [--mode n2|n11] [--backend cpu|cuda|opencl|rocm|all] [--chunk ROWS] [--candidates N]
//              [--rating-scale X] [--synthetic-ratings X] [--verify-rows N] [--threads N] [--layout branch|cand|tiled]
//              [--no-corrective] [--no-overlap] [--repeat N] [--telemetry-ms N]
//       --no-overlap runs a device backend one chunk at a time (the A/B for double buffering); --repeat N re-binds and re-runs
//       N times (the second and later runs show the device frame reusing its buffers: "frame reallocations 0");
//       --telemetry-ms samples the device every N ms during each device run (default 250; 0 = off) and prints the peaks:
//       NVML for cuda / opencl, amd-smi (else rocm-smi) for rocm (one tool run per sample, so the real rate is the tool's).
//       rocm is the native AMD path: the hipRTC-compiled kernel of RocmPairScreenBackend, no OpenCL needed (--layout does
//       not apply to it; its kernel is branch-major).
//       n11 builds each first state with the corrective redispatch (one DC LP and DC solve per first outage, on every
//       core; the time is in "problem build"); --no-corrective drops it (N-1-1 then equals N-2: a check, not a study).
//       Build the LODF pair-screen problem once, then time it on each backend. --candidates N keeps the first N in-service
//       branches (default: all). --synthetic-ratings X rates every unrated in-service branch at X times its base DC flow
//       (cases with no ratings screen nothing otherwise). --verify-rows N re-runs the first N rows on the CPU reference
//       and checks the device against it within the machine-epsilon bound (status, violations, worst branch, loading to
//       1e-12 relative); a disagreement exits 2. --layout picks the device LODF layout (branch-major, coalesced, the
//       default; or the candidate-major original) so the two can be timed on the same card.
//
// Exit codes: 0 ok, 1 usage or input error, 2 device disagreed with the CPU reference.

using System.Diagnostics;
using System.Globalization;
using GridSim.Core.Analysis;
using GridSim.Core.Analysis.Contingency;
using GridSim.Core.IO.Matpower;
using GridSim.Core.Model;
using GridSim.Drivers;
using GridSim.Gpu;
using ILGPU.Runtime;

CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

if (args.Length == 0 || args[0] is "-h" or "--help")
{
    Console.WriteLine("usage: AccelBench probe | pairscreen <case.m> [--mode n2|n11] [--backend cpu|cuda|opencl|rocm|all] [--chunk ROWS]");
    Console.WriteLine("                  [--candidates N] [--rating-scale X] [--synthetic-ratings X] [--verify-rows N] [--threads N] [--layout branch|cand|tiled] [--no-corrective]");
    Console.WriteLine("                  [--no-overlap] [--repeat N] [--telemetry-ms N]");
    return 1;
}

try
{
    return args[0].ToLowerInvariant() switch
    {
        "probe" => Probe(),
        "pairscreen" => PairScreen(args.Skip(1).ToList()),
        _ => Usage($"unknown command '{args[0]}'"),
    };
}
catch (Exception ex) when (ex is ArgumentException or FormatException or IOException or InvalidOperationException)
{
    Console.Error.WriteLine($"error: {ex.Message}");
    return 1;
}

static int Usage(string why)
{
    Console.Error.WriteLine($"error: {why}. Run AccelBench --help.");
    return 1;
}

static int Probe()
{
    Console.WriteLine($"machine: {Environment.MachineName}, {Environment.ProcessorCount} logical cores, {Environment.OSVersion}, .NET {Environment.Version}");
    Console.WriteLine("== stock driver stack (GridSim.Drivers) ==");
    Console.Write(AcceleratorProbe.Probe().Format());
    Console.Write(HipProbe.Probe().Format());
    Console.WriteLine("== ILGPU (GridSim.Gpu) ==");
    Console.WriteLine($"cuda  : {GpuContext.DescriptionFor(AcceleratorType.Cuda)}");
    Console.WriteLine($"opencl: {GpuContext.DescriptionFor(AcceleratorType.OpenCL)}");
    Console.WriteLine("== ROCm (GridSim.Gpu, native) ==");
    Console.WriteLine($"rocm  : {RocmContext.DeviceDescription}");
    Console.WriteLine($"rocm batched LU: {RocmBatchedDenseSolver.AvailabilityNote}");
    if (RocmContext.IsAvailable)
    {
        using RocmPairScreenBackend? ps = RocmPairScreenBackend.TryCreate(out string psNote);
        Console.WriteLine($"rocm pair screen: {(ps is null ? "UNAVAILABLE - " : "")}{psNote}");
    }
    return 0;
}

static int PairScreen(List<string> a)
{
    if (a.Count == 0 || a[0].StartsWith("--", StringComparison.Ordinal)) return Usage("pairscreen needs a case file");
    string path = a[0];
    string mode = Flag(a, "--mode") ?? "n2";
    string backend = Flag(a, "--backend") ?? "all";
    int chunk = int.Parse(Flag(a, "--chunk") ?? PairOutageScreen.DefaultChunkRows.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
    int? candidates = Flag(a, "--candidates") is string c ? int.Parse(c, CultureInfo.InvariantCulture) : null;
    double ratingScale = double.Parse(Flag(a, "--rating-scale") ?? "1", CultureInfo.InvariantCulture);
    double? synthetic = Flag(a, "--synthetic-ratings") is string s ? double.Parse(s, CultureInfo.InvariantCulture) : null;
    int verifyRows = int.Parse(Flag(a, "--verify-rows") ?? "0", CultureInfo.InvariantCulture);
    int threads = int.Parse(Flag(a, "--threads") ?? "-1", CultureInfo.InvariantCulture);
    GpuPairScreenBackend.LodfLayout layout = (Flag(a, "--layout") ?? "branch") switch
    {
        "branch" => GpuPairScreenBackend.LodfLayout.BranchMajor,
        "cand" => GpuPairScreenBackend.LodfLayout.CandidateMajor,
        "tiled" => GpuPairScreenBackend.LodfLayout.BranchMajorTiled,
        string x => throw new ArgumentException($"--layout must be branch, cand or tiled, not '{x}'"),
    };
    PairScreenMode m = mode switch
    {
        "n2" => PairScreenMode.NMinus2,
        "n11" => PairScreenMode.NMinus1Minus1,
        _ => throw new ArgumentException($"--mode must be n2 or n11, not '{mode}'"),
    };

    var sw = Stopwatch.StartNew();
    MatpowerParseResult parsed = MatpowerParser.ParseWithDiagnostics(File.ReadAllText(path), Path.GetFileNameWithoutExtension(path));
    GridModel model = MatpowerUnitNormalizer.Normalize(parsed.Model);
    model = Rate(model, ratingScale, synthetic);
    int[] inService = ContingencyAnalysis.InServiceBranchIndices(model);
    IReadOnlyList<int>? set = candidates is int n ? inService.Take(n).ToArray() : null;
    double loadMs = sw.Elapsed.TotalMilliseconds;

    sw.Restart();
    bool noCorrective = a.Contains("--no-corrective");
    bool noOverlap = a.Contains("--no-overlap");
    int repeat = int.Parse(Flag(a, "--repeat") ?? "1", CultureInfo.InvariantCulture);
    int telemetryMs = int.Parse(Flag(a, "--telemetry-ms") ?? "250", CultureInfo.InvariantCulture);
    if (repeat < 1) throw new ArgumentException("--repeat must be at least 1");
    Func<int, double[]>? firstState = m == PairScreenMode.NMinus1Minus1 && !noCorrective ? PairScreenProblem.CorrectiveFirstState(model) : null;
    PairScreenProblem p = PairScreenProblem.Build(model, m, candidates: set, firstState: firstState);
    double buildMs = sw.Elapsed.TotalMilliseconds;
    int monitored = p.Limit.Count(double.IsFinite);
    Console.WriteLine($"case {Path.GetFileName(path)}: {model.BusCount} buses, {model.Branches.Count} branches, {monitored} monitored");
    Console.WriteLine($"{m}: {p.CandidateCount} candidates, {p.PairCount:N0} pairs, ~{(double)p.PairCount * monitored:E2} branch evaluations");
    Console.WriteLine($"load {loadMs:F0} ms; problem build on CPU (LODF, and the N-1-1 first states) {buildMs:F0} ms; LODF {p.Lodf.Length * 8.0 / 1048576:F0} MiB");
    // Limits are absolute (RC3, as the DC N-1 screen): a branch already over its post-fault rating in the intact state
    // flags every pair that leaves it loaded, so say how many there are before reading the flagged count.
    int intactOver = 0;
    for (int l = 0; l < p.BranchCount; l++)
        if (double.IsFinite(p.Limit[l]) && Math.Abs(p.BaseFlow[l]) > p.Limit[l] * (1.0 + PairScreenMath.LimitTolerance)) intactOver++;
    Console.WriteLine($"intact DC state: {intactOver} monitored branches already over their post-fault rating" +
        (intactOver > 0 ? " (they flag almost every pair; consider --rating-scale or a case with consistent ratings)" : ""));

    var backends = new List<(string Name, Func<IPairScreenBackend?> Make)>();
    if (backend is "cpu" or "all") backends.Add(("cpu", () => new CpuPairScreenBackend(threads)));
    if (backend is "cuda" or "all") backends.Add(("cuda", () => GpuPairScreenBackend.TryCreate(AcceleratorType.Cuda, layout)));
    if (backend is "opencl" or "all") backends.Add(("opencl", () => GpuPairScreenBackend.TryCreate(AcceleratorType.OpenCL, layout)));
    string rocmNote = "";
    if (backend is "rocm" or "all") backends.Add(("rocm", () => RocmPairScreenBackend.TryCreate(out rocmNote)));
    if (backends.Count == 0) throw new ArgumentException($"--backend must be cpu, cuda, opencl, rocm or all, not '{backend}'");

    int exit = 0;
    foreach ((string name, Func<IPairScreenBackend?> make) in backends)
    {
        IPairScreenBackend? be = make();
        if (be is null)
        {
            string why = name switch
            {
                "cuda" => GpuContext.DescriptionFor(AcceleratorType.Cuda),
                "rocm" => rocmNote,
                _ => GpuContext.DescriptionFor(AcceleratorType.OpenCL),
            };
            Console.WriteLine($"{name,-7} absent ({why})");
            continue;
        }
        using (be)
        {
            if (be is GpuPairScreenBackend g)
                Console.WriteLine($"{name,-7} stream: {g.StreamNote}; frame: {g.Frame.Note}; overlap: {(noOverlap ? "off (--no-overlap)" : $"{g.Depth} chunks in flight")}");
            if (be is RocmPairScreenBackend rb)
            {
                Console.WriteLine($"{name,-7} kernel: {rb.KernelNote}");
                Console.WriteLine($"{name,-7} stream: {rb.StreamNote}; overlap: {(noOverlap ? "off (--no-overlap)" : $"{rb.Depth} chunks in flight")}");
            }
            IPairScreenBackend run = noOverlap ? new OneChunkAtATime(be) : be;
            for (int rep = 1; rep <= repeat; rep++)
            {
                using TelemetrySampler? tel = name == "cpu" || telemetryMs <= 0 ? null
                    : name == "rocm" ? TelemetrySampler.StartAmd(telemetryMs) : TelemetrySampler.Start(telemetryMs);
                int reallocBefore = (be as GpuPairScreenBackend)?.Frame.Reallocations ?? (be as RocmPairScreenBackend)?.Reallocations ?? 0;
                sw.Restart();
                PairScreenResult r = PairOutageScreen.Run(p, run, chunk);
                double ms = sw.Elapsed.TotalMilliseconds;
                string tag = repeat > 1 ? $"{name}#{rep}" : name;
                Console.WriteLine($"{tag,-7} {ms,10:F0} ms  {r.PairsScreened / (ms / 1000.0),14:N0} pairs/s  flagged {r.Flagged:N0}  pair-islanded {r.Islanded:N0}  radial-member {r.MemberIslanded:N0}  secure {r.Secure:N0}");
                if (be is GpuPairScreenBackend gf)
                    Console.WriteLine($"        frame: {gf.Frame.DeviceBytes / 1048576.0:F0} MiB resident; reallocations this run {gf.Frame.Reallocations - reallocBefore}; staging page-locked {(gf.Frame.AllStagingPageLocked ? "yes" : "NO")}");
                if (be is RocmPairScreenBackend rf)
                    Console.WriteLine($"        frame: {rf.DeviceBytes / 1048576.0:F0} MiB resident; reallocations this run {rf.Reallocations - reallocBefore}; outputs page-locked {(rf.AllOutputsPageLocked ? "yes" : "NO")}");
                if (tel is not null) foreach (string l in tel.StopAndSummarise()) Console.WriteLine("        " + l);
            }
            if (verifyRows > 0 && name != "cpu")
            {
                int bad = Verify(p, be, Math.Min(verifyRows, p.CandidateCount), out string first);
                Console.WriteLine(bad == 0 ? $"        verify: first {Math.Min(verifyRows, p.CandidateCount)} rows agree with the CPU reference within the bound"
                                           : $"        verify: {bad} pairs DISAGREE; first: {first}");
                if (bad > 0) exit = 2;
            }
        }
    }
    return exit;
}

static int Verify(PairScreenProblem p, IPairScreenBackend dev, int rows, out string first)
{
    int kc = p.CandidateCount;
    var cpu = new PairScreenChunk(rows, kc);
    var got = new PairScreenChunk(rows, kc);
    using (var be = new CpuPairScreenBackend()) { be.Bind(p); be.RunChunk(0, rows, cpu); }
    dev.Bind(p);
    dev.RunChunk(0, rows, got);
    int bad = 0;
    first = "";
    for (int s = 0; s < rows * kc; s++)
    {
        double x = cpu.WorstLoadingPct[s], y = got.WorstLoadingPct[s];
        bool ok = cpu.Status[s] == got.Status[s] && cpu.Violations[s] == got.Violations[s] && cpu.WorstBranch[s] == got.WorstBranch[s]
            && Math.Abs(x - y) <= 1e-12 * Math.Max(1.0, Math.Abs(x));
        if (ok) continue;
        if (bad++ == 0) first = $"pair ({s / kc},{s % kc}): cpu {(PairStatus)cpu.Status[s]}/{cpu.Violations[s]}/{cpu.WorstBranch[s]}/{x:R} vs device {(PairStatus)got.Status[s]}/{got.Violations[s]}/{got.WorstBranch[s]}/{y:R}";
    }
    return bad;
}

static GridModel Rate(GridModel model, double scale, double? synthetic)
{
    if (scale == 1.0 && synthetic is null) return model;
    double[]? flow = null;
    if (synthetic is not null)
    {
        DistributionFactors df = DistributionFactors.Build(model);
        var inj = new Dictionary<int, double>();
        foreach (Generator g in model.Generators) inj[g.Bus] = inj.GetValueOrDefault(g.Bus) + g.Pg;
        foreach (Bus b in model.Buses) inj[b.Id] = inj.GetValueOrDefault(b.Id) - b.Pd;
        flow = df.DcFlows(inj, model.BaseMva);
    }
    var br = new List<Branch>(model.Branches.Count);
    for (int l = 0; l < model.Branches.Count; l++)
    {
        Branch b = model.Branches[l];
        if (flow is not null && b.InService && !(b.RateAMva > 0)) b = b with { RateAMva = Math.Max(1.0, synthetic!.Value * Math.Abs(flow[l])) };
        br.Add(b with { RateAMva = b.RateAMva * scale, RateBMva = b.RateBMva * scale, RateCMva = b.RateCMva * scale });
    }
    return model.CopyWith(branches: br);
}

static string? Flag(List<string> a, string name)
{
    int i = a.IndexOf(name);
    if (i < 0) return null;
    if (i + 1 >= a.Count) throw new ArgumentException($"{name} needs a value");
    return a[i + 1];
}

/// <summary>Hides a backend's pipelining so PairOutageScreen.Run takes the one-chunk loop: the A/B for double buffering.</summary>
sealed class OneChunkAtATime(IPairScreenBackend inner) : IPairScreenBackend
{
    public string Name => inner.Name + "/serial";
    public void Bind(PairScreenProblem problem) => inner.Bind(problem);
    public void RunChunk(int rowStart, int rowCount, PairScreenChunk output) => inner.RunChunk(rowStart, rowCount, output);
    public void Dispose() { /* the caller disposes the inner backend */ }
}

/// <summary>Samples every device on a background thread while a device run is timed, then reports the peaks (utilisation,
/// power, temperature) and the lowest core clock: a throttled or shared card shows up here. NVIDIA devices are read through
/// NVML (<see cref="Start"/>), AMD devices through amd-smi / rocm-smi (<see cref="StartAmd"/>); the summary lines have the
/// same shape for both, with the clock named as the vendor names it (SM for NVIDIA, gfx for AMD).</summary>
sealed class TelemetrySampler : IDisposable
{
    private readonly Func<IEnumerable<DeviceTelemetry>> _sampleAll;
    private readonly Action _close;
    private readonly string _clockName;
    private readonly List<DeviceTelemetry> _samples = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly Thread _thread;

    private TelemetrySampler(Func<IEnumerable<DeviceTelemetry>> sampleAll, Action close, string clockName, int periodMs)
    {
        _sampleAll = sampleAll;
        _close = close;
        _clockName = clockName;
        _thread = new Thread(() =>
        {
            while (!_stop.IsCancellationRequested)
            {
                foreach (DeviceTelemetry t in _sampleAll()) lock (_samples) _samples.Add(t);
                _stop.Token.WaitHandle.WaitOne(periodMs);
            }
        }) { IsBackground = true, Name = "AccelBench telemetry" };
        _thread.Start();
    }

    /// <summary>Start sampling NVML, or null when NVML or an NVIDIA device is absent.</summary>
    public static TelemetrySampler? Start(int periodMs)
    {
        AcceleratorReport rep = AcceleratorProbe.Probe();
        if (rep.Devices.Count == 0) return null;
        NvmlTelemetry? nvml = NvmlTelemetry.TryOpen(out _);
        if (nvml is null) return null;
        string[] busIds = rep.Devices.Select(d => d.PciBusId).ToArray();
        IEnumerable<DeviceTelemetry> All()
        {
            foreach (string id in busIds)
                if (nvml.Sample(id) is { } t) yield return t;
        }
        return new TelemetrySampler(All, nvml.Dispose, "SM", periodMs);
    }

    /// <summary>Start sampling AMD devices with amd-smi (else rocm-smi), or null with the reason printed when neither answers.</summary>
    public static TelemetrySampler? StartAmd(int periodMs)
    {
        AmdSmiTelemetry? smi = AmdSmiTelemetry.TryOpen(out string note);
        Console.WriteLine($"        telemetry: {note}");
        return smi is null ? null : new TelemetrySampler(() => smi.Sample(out _), () => { }, "gfx", periodMs);
    }

    public IEnumerable<string> StopAndSummarise()
    {
        _stop.Cancel();
        _thread.Join();
        List<DeviceTelemetry> all;
        lock (_samples) all = _samples.ToList();
        foreach (IGrouping<string, DeviceTelemetry> d in all.GroupBy(t => t.PciBusId))
        {
            var ci = CultureInfo.InvariantCulture;
            string util = d.Max(t => t.GpuUtilPct) is uint u ? string.Create(ci, $"util peak {u}%") : "util -";
            string power = d.Max(t => t.PowerW) is double w ? string.Create(ci, $", power peak {w:F0} W") : "";
            string temp = d.Max(t => t.TemperatureC) is uint c ? string.Create(ci, $", temp peak {c} C") : "";
            string clk = d.Min(t => t.SmClockMHz) is uint mhz ? string.Create(ci, $", {_clockName} clock low {mhz} MHz") : "";
            string vram = d.Max(t => t.MemoryUsedBytes) is ulong used ? string.Create(ci, $", VRAM peak {used / 1048576.0:F0} MiB") : "";
            yield return $"telemetry {d.Key}: {d.Count()} samples, {util}{power}{temp}{clk}{vram}";
        }
    }

    public void Dispose()
    {
        if (!_stop.IsCancellationRequested) { _stop.Cancel(); _thread.Join(); }
        _stop.Dispose();
        _close();
    }
}
