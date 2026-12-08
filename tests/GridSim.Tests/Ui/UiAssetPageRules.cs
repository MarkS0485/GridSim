using System.Globalization;
using GridSim.Core.Model;
using GridSim.Core.PowerFlow;
using GridSim.Core.Simulation;
using GridSim.Ui.Presentation;
using Xunit;

namespace GridSim.Tests.Ui;

/// <summary>
/// The asset pages' rules, worked out independently of the pages, which UiAssetFixesTests checks the shared pages
/// against. They lived in UiAssetPagesParityTests, which compared the shared pages with the old WPF pages; that parity
/// test and its WPF oracle were retired on 2026-12-01 (WPF is deprecated; parity was reached), and these rules, which
/// never read the WPF code, moved here unchanged.
/// </summary>
internal static class UiAssetPageRules
{
    /// <summary>
    /// The GENERATOR PHASORS page's spread rule, worked out here independently of either page (test changed 2026-10-20,
    /// ASSETS fix S5): the first-wins angle of each bus id, over the buses of the non-interconnector generators that are
    /// in the result; null when no such bus is found.
    /// </summary>
    internal static double? GeneratorBusSpread(GridModel m, PowerFlowResult r)
    {
        var vaById = new Dictionary<int, double>(r.BusIds.Count);
        for (int i = 0; i < r.BusIds.Count; i++) vaById.TryAdd(r.BusIds[i], r.VaDeg[i]);
        double min = double.MaxValue, max = double.MinValue;
        foreach (Generator g in m.Generators)
        {
            if (UiFuels.Classify(g.Type).Category == GridSim.Core.Presentation.FuelCategory.Interconnector) continue;
            if (!vaById.TryGetValue(g.Bus, out double va)) continue;
            if (va < min) min = va;
            if (va > max) max = va;
        }
        return min < double.MaxValue ? max - min : null;
    }

    /// <summary>The GB ladder the circuit bands snap to (ASSETS fix S10 keeps it for voltages on it).</summary>
    private static readonly int[] GbLadder = { 400, 275, 132, 66, 33, 11 };

    /// <summary>The circuit band BEFORE the fix, worked out here (the old rule): the nearest GB ladder level, the first
    /// level in ladder order winning a tie.</summary>
    internal static int OldCircuitBand(double kv)
    {
        int best = GbLadder[0];
        double bestErr = double.MaxValue;
        foreach (int lvl in GbLadder)
            if (Math.Abs(kv - lvl) < bestErr) { bestErr = Math.Abs(kv - lvl); best = lvl; }
        return best;
    }

    /// <summary>The circuit band AFTER the fix, worked out here independently of the page (ASSETS fix S10, plan Q11):
    /// the nearest ladder level when within (strictly) 0.5 kV of it; otherwise the kV rounded half away from zero to a
    /// whole kV, unless that is below 1 kV (or NaN), which keeps the old snap.</summary>
    internal static int NewCircuitBand(double kv)
    {
        int ladder = OldCircuitBand(kv);
        if (Math.Abs(kv - ladder) < 0.5) return ladder;
        double exact = Math.Round(kv, MidpointRounding.AwayFromZero);
        return exact >= 1 && exact <= int.MaxValue ? (int)exact : ladder;
    }

    /// <summary>The kV a circuit is banded by: the higher of its two ends' base kV (first bus with the id; 0 when the id
    /// is missing), as the pages take it.</summary>
    internal static double CircuitKv(GridModel m, Branch b) =>
        Math.Max(m.Buses.FirstOrDefault(x => x.Id == b.From)?.BaseKv ?? 0, m.Buses.FirstOrDefault(x => x.Id == b.To)?.BaseKv ?? 0);

    /// <summary>The substation fleet's voltage table BEFORE the fix, worked out here (the old rule): bus id -> solved
    /// Vm, LAST entry wins for a repeated id (an indexer assignment).</summary>
    internal static Dictionary<int, double> LastWinsVm(PowerFlowResult r)
    {
        var d = new Dictionary<int, double>(r.BusIds.Count);
        for (int i = 0; i < r.BusIds.Count; i++) d[r.BusIds[i]] = r.Vm[i];
        return d;
    }

    /// <summary>The table AFTER the fix, worked out here independently of the page (the rule every other page already
    /// used): bus id -> solved Vm, FIRST entry wins for a repeated id.</summary>
    internal static Dictionary<int, double> FirstWinsVm(PowerFlowResult r)
    {
        var d = new Dictionary<int, double>(r.BusIds.Count);
        for (int i = 0; i < r.BusIds.Count; i++) d.TryAdd(r.BusIds[i], r.Vm[i]);
        return d;
    }

    /// <summary>The ids that appear more than once, in id order (where the two rules can differ).</summary>
    internal static List<int> RepeatedIds(IEnumerable<int> ids) =>
        ids.GroupBy(i => i).Where(g => g.Count() > 1).Select(g => g.Key).OrderBy(i => i).ToList();

    /// <summary>The substation fleet's OUT OF BAND count by a voltage table: the model's buses whose voltage is in the
    /// table and outside the shared 0.94 / 1.06 pu band (the page's own loop, worked out here).</summary>
    internal static int OutOfBandBy(GridModel m, IReadOnlyDictionary<int, double> vmById) =>
        m.Buses.Count(b => vmById.TryGetValue(b.Id, out double vm) && !double.IsNaN(vm)
                           && (vm < GridSim.Core.Presentation.ScadaThresholds.VoltageBandLowPu
                               || vm > GridSim.Core.Presentation.ScadaThresholds.VoltageBandHighPu));

    /// <summary>
    /// A built case with a repeated bus id (test changed 2026-10-20, ASSETS fix S3): four buses, two of them carrying id 2
    /// ("Centre 400 A" and "Centre 400 B"), and a hand-made solved result whose two id-2 entries carry different voltages
    /// (1.02 pu first, in band; 0.90 pu second, below the 0.94 pu band). The loaders refuse such a case (GR-147), so it is
    /// built here, never loaded.
    /// </summary>
    internal static SimFrame RepeatedBusIdFrame()
    {
        var m = new GridModel
        {
            Name = "repeated bus id (built)",
            BaseMva = 100,
            Buses = new[]
            {
                new Bus(1, BusType.Slack, BaseKv: 400, Name: "North 400"),
                new Bus(2, BusType.Pq, Pd: 120, BaseKv: 400, Name: "Centre 400 A"),
                new Bus(2, BusType.Pq, Pd: 80, BaseKv: 400, Name: "Centre 400 B"),
                new Bus(3, BusType.Pq, Pd: 50, BaseKv: 132, Name: "South 132"),
            },
            Branches = new[]
            {
                new Branch(1, 2, 0.01, 0.10, Name: "North - Centre"),
                new Branch(2, 3, 0.01, 0.10, Name: "Centre - South"),
            },
            Generators = new[] { new Generator(1, 250) },
        };
        var r = new PowerFlowResult
        {
            Converged = true,
            Iterations = 1,
            MaxMismatch = 0,
            BusIds = new[] { 1, 2, 2, 3 },
            Vm = new[] { 1.00, 1.02, 0.90, 0.97 },
            VaDeg = new[] { 0.0, -2.0, -3.0, -5.0 },
            PInjMw = new double[4],
            QInjMvar = new double[4],
            TotalLossMw = 0,
            TotalLossMvar = 0,
            LineFlows = Array.Empty<LineFlow>(),
        };
        return new SimFrame(m, r, Hour: 0, Tick: 1, FrequencyHz: 50, GenerationMw: 250, DemandMw: 250);
    }

    /// <summary>The five demo rows of the PROTECTION panel (label, value, status), exactly as the old page seeds them.</summary>
    internal static readonly (string Label, string Value, string Status)[] DemoProtectionRows =
    {
        ("Buchholz relay", "healthy", "OK"),
        ("Differential (87T)", "healthy", "OK"),
        ("Overcurrent (51)", "healthy", "OK"),
        ("Restricted earth fault (64)", "healthy", "OK"),
        ("Pressure relief (63)", "healthy", "OK"),
    };

    /// <summary>The unit of each protection-class parameter, written out here independently of the page (the unit each
    /// key's name carries; a loading fraction is a multiple of RateA, the RoCoF uplift a plain multiplier).</summary>
    internal static readonly Dictionary<string, string> ProtectionUnits = new(StringComparer.Ordinal)
    {
        ["rocofTripHzPerS"] = "Hz/s", ["rocofTripConfirmS"] = "s", ["dfDtTripHzPerS"] = "Hz/s", ["dfDtTripDwellS"] = "s",
        ["localRocofUpliftFactor"] = "x", ["ufTripHz"] = "Hz", ["ufTripDwellS"] = "s", ["ofTripHz"] = "Hz",
        ["ofTripDwellS"] = "s", ["uvTripPu"] = "pu", ["uvTripDwellS"] = "s", ["ovTripPu"] = "pu", ["ovTripDwellS"] = "s",
        ["lvrtVoltagePu"] = "pu", ["vectorShiftTripDeg"] = "deg", ["detectionLatencyS"] = "s",
        ["overloadTripFraction"] = "x RateA", ["overloadTripDwellS"] = "s", ["lfddStageHz"] = "Hz", ["lfddBlockMw"] = "MW",
        ["lfddDwellS"] = "s", ["autoRecloseDelayS"] = "s", ["settingsNominalHz"] = "Hz",
    };

    /// <summary>
    /// The PROTECTION panel's real rows for one transformer, worked out here independently of the page (ASSETS fix S7):
    /// for each device of the case's protections, in order, that monitors one of the transformer's terminal buses or
    /// targets the transformer by name: the device row (name, class, "OPENS THIS UNIT" / "HV BUS" / "LV BUS"), the
    /// monitored bus (name and id; "HV END" / "LV END" / "OTHER BUS"), the capacity in MW, the target branch when named
    /// ("THIS UNIT" / "OTHER BRANCH"), the class mode when it has one, then one row per class parameter (key, value and
    /// unit, provenance tag); a class missing from the library gives one "MISSING" row instead. Numbers are the shortest
    /// round-trip text, invariant culture. Empty when the case has no protections or none applies.
    /// </summary>
    internal static List<(string Label, string Value, string Status)> ExpectedProtectionRows(GridModel m, Branch b, int hv, int lv)
    {
        static string N(double v) => v.ToString("R", CultureInfo.InvariantCulture);
        string BusName(int id) => m.Buses.FirstOrDefault(x => x.Id == id)?.Name ?? $"bus {id}";
        var rows = new List<(string Label, string Value, string Status)>();
        if (m.Protections is null) return rows;
        foreach (GridSim.Core.Assets.Protection.ProtectionInstance d in m.Protections.Instances)
        {
            bool opens = d.TargetBranch != null && b.Name != null && d.TargetBranch == b.Name;
            if (!opens && d.MonitorBus != hv && d.MonitorBus != lv) continue;
            rows.Add((d.Name, d.ClassName, opens ? "OPENS THIS UNIT" : d.MonitorBus == hv ? "HV BUS" : "LV BUS"));
            rows.Add(("Monitored bus", $"{BusName(d.MonitorBus)} (bus {d.MonitorBus})",
                d.MonitorBus == hv ? "HV END" : d.MonitorBus == lv ? "LV END" : "OTHER BUS"));
            rows.Add(("Capacity", N(d.CapacityMw) + " MW", "AUTHORED"));
            if (d.TargetBranch != null) rows.Add(("Target branch", d.TargetBranch, opens ? "THIS UNIT" : "OTHER BRANCH"));
            if (!m.Protections.Library.Contains(d.ClassName))
            {
                rows.Add(("Class", d.ClassName + " is not in the class library", "MISSING"));
                continue;
            }
            GridSim.Core.Assets.AssetClass c = m.Protections.Library.Get(d.ClassName);
            if (c.Mode != "") rows.Add(("Mode", c.Mode, "AUTHORED"));
            foreach (KeyValuePair<string, double> p in c.Params)
            {
                Assert.True(ProtectionUnits.ContainsKey(p.Key), $"protection parameter {p.Key} has no unit in the test's table");
                rows.Add((p.Key, N(p.Value) + " " + ProtectionUnits[p.Key], c.ProvenanceFor(p.Key).Tag.ToString()));
            }
        }
        return rows;
    }
}
