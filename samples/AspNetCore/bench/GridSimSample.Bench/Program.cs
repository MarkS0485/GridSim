using System.Diagnostics;
using System.Globalization;
using System.Runtime;
using System.Text.Json.Nodes;
using GridSim.Core.IO.Matpower;
using GridSim.Core.Model;
using GridSim.Core.Numerics;
using GridSim.Core.PowerFlow;
using GridSimSample;
using GridSimSample.OutOfProcess;

// The numbers in docs/integration chapter 9. Usage:
//   dotnet run -c Release --project bench/GridSimSample.Bench -- <repo root> [gridsim.dll]
// Each case: parse once, warm up, then time `runs` solves in process (median and allocation per solve) and, when a CLI
// is given, the same solve through `gridsim rpc --listen` (median round trip, the case held by handle).
CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
string root = args.Length > 0 ? args[0] : throw new ArgumentException("pass the repository root");
string? cli = args.Length > 1 ? args[1] : null;
string[] cases = ["lib/case9.m", "lib/case118.m", "lib/case300.m", "pegase/case1354pegase.m", "pegase/case2869pegase.m", "pegase/case9241pegase.m"];

Console.WriteLine($"GridSim {GridSim.Core.BuildInfo.Version}, {Environment.ProcessorCount} logical processors, tier {SimdCapabilities.Tier}, "
    + $"{(GCSettings.IsServerGC ? "server" : "workstation")} GC, {RuntimeInformationText()}");
Console.WriteLine("| case | buses | parse ms | solve median ms | allocated per solve MB | rpc solve median ms | same hash |");
Console.WriteLine("|---|---|---|---|---|---|---|");

var licence = GridSim.Core.Licensing.LicenceGate.Resolve();
Console.WriteLine("licence: " + licence.Describe());
string work = Path.Combine(Path.GetTempPath(), "gridsim-bench-rpc");
Directory.CreateDirectory(work);
RpcConnection? rpc = cli is null ? null : await RpcConnection.StartAsync(cli, work, CancellationToken.None);
try
{
    foreach (string rel in cases)
    {
        string path = Path.Combine(root, "data", "matpower", rel);
        var sw = Stopwatch.StartNew();
        GridModel model = MatpowerParser.Parse(File.ReadAllText(path), Path.GetFileNameWithoutExtension(path));
        double parseMs = sw.Elapsed.TotalMilliseconds;
        // The licence gate first, exactly as a host must: GridSim.Core does not refuse a case by itself.
        GridSim.Core.Licensing.GateResult admitted = licence.Check(model.BusCount, GridSim.Core.Licensing.BundledNetworks.IsBundledPath(path));
        if (!admitted.Allowed)
        {
            Console.WriteLine($"| {Path.GetFileNameWithoutExtension(path)} | {model.BusCount} | {parseMs:0.0} | not run: the licence in force does not cover it | | | |");
            continue;
        }
        var options = PowerFlowService.OptionsFor(new PowerFlowRequest(rel), CancellationToken.None);
        PowerFlowResult Solve() => SolverSelector.Create(SolverKind.Auto, model).solver.Solve(model, options);

        int runs = model.BusCount > 5000 ? 5 : model.BusCount > 1000 ? 15 : 50;
        PowerFlowResult first = Solve();   // warm-up (JIT)
        var times = new List<double>();
        long allocated = 0;
        for (int i = 0; i < runs; i++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            sw.Restart();
            Solve();
            times.Add(sw.Elapsed.TotalMilliseconds);
            allocated += GC.GetAllocatedBytesForCurrentThread() - before;
        }

        string rpcCell = "-", same = "-";
        if (rpc is not null)
        {
            string name = Path.GetFileName(path);
            File.Copy(path, Path.Combine(work, name), overwrite: true);
            (System.Text.Json.JsonElement load, _) = await rpc.CallAsync("load", new JsonObject { ["case"] = name }, CancellationToken.None);
            string handle = load.GetProperty("handle").GetString()!;
            var rpcTimes = new List<double>();
            System.Text.Json.JsonElement last = default;
            for (int i = 0; i < runs + 1; i++)
            {
                sw.Restart();
                (last, _) = await rpc.CallAsync("solve", new JsonObject { ["handle"] = handle }, CancellationToken.None);
                if (i > 0) rpcTimes.Add(sw.Elapsed.TotalMilliseconds);   // the first call is the warm-up
            }
            double[] Col(string n) => last.GetProperty(n).EnumerateArray().Select(RpcConnection.Number).ToArray();
            string socketHash = StateHash.Of(last.GetProperty("converged").GetBoolean(), last.GetProperty("iterations").GetInt32(),
                RpcConnection.Number(last.GetProperty("max_mismatch_pu")), RpcConnection.Number(last.GetProperty("loss_mw")),
                RpcConnection.Number(last.GetProperty("loss_mvar")), last.GetProperty("bus").EnumerateArray().Select(e => e.GetInt32()).ToArray(),
                Col("vm_pu"), Col("va_deg"), Col("p_inj_mw"), Col("q_inj_mvar"));
            rpcCell = Median(rpcTimes).ToString("0.00", CultureInfo.InvariantCulture);
            same = socketHash == StateHash.Of(first) ? "yes" : "NO";
            await rpc.CallAsync("release", new JsonObject { ["handle"] = handle }, CancellationToken.None);
        }
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"| {Path.GetFileNameWithoutExtension(path)} | {model.BusCount} | {parseMs:0.0} | {Median(times):0.00} | {allocated / (double)runs / (1024 * 1024):0.00} | {rpcCell} | {same} |"));
    }
}
finally
{
    if (rpc is not null) await rpc.DisposeAsync();
}

static double Median(List<double> xs)
{
    xs.Sort();
    return xs.Count % 2 == 1 ? xs[xs.Count / 2] : (xs[xs.Count / 2 - 1] + xs[xs.Count / 2]) / 2;
}

static string RuntimeInformationText() =>
    System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription + " " + System.Runtime.InteropServices.RuntimeInformation.OSArchitecture;
