using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using GridSim.Core.Assets;
using GridSim.Core.Model;
using GridSim.Core.Numerics;
using GridSim.Core.PowerFlow;
using GridSim.Core.Qsts;
using GridSim.Core.Simulation;
using GridSim.Core.Storage;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// Deferred decisions batch D4 (2026-12-06): storage, QSTS and LiveSim. The LP's simultaneous charge and discharge is
/// flagged (#764), the peak-shave gap is shared across sites (#984), the charge path has its own converter efficiency
/// (#1025), an empty pack is no live source (#1352), an unsettled QSTS step records one consistent iterate (#518) and is not
/// certified by hosting capacity (#519), the QSTS digest carries the result's identity (#818, versioned), a failed LiveSim
/// step is rolled back bit for bit (#1288, #1293), and the QSTS result and CSV profile memory are capped (#1433, #526). Each
/// test names its tracker id.
/// </summary>
public sealed class RegressionDeferredD4Tests
{
    // ------------------------------------------------------------------------------------------------- #764 LP flag

    [Fact]
    public void D764_the_schedule_flags_a_step_that_charges_and_discharges_at_once()
    {
        // A full store (10 of 10 MWh) under a negative price, equal 0.9 one-way efficiencies, 1 MW each way, asked to end
        // full: the LP earns on consumption by charging 1 MW and discharging 0.81 MW (energy 10 - 0.81 / 0.9 + 0.9 = 10).
        var env = new StorageEnvelope(1.0, 1.0, 0.0, 10.0, 10.0, 0.9, 0.9);
        StorageLpScheduler.Plan plan = StorageLpScheduler.Solve(env, new[] { -100.0 }, 1.0);
        Assert.Equal(LpStatus.Optimal, plan.Status);
        Assert.True(plan.HasSimultaneousChargeAndDischarge);
        Assert.Equal(new[] { 0 }, plan.SimultaneousSteps);
        Assert.True(plan.ChargeMw[0] > 0.0 && plan.DischargeMw[0] > 0.0, $"charge {plan.ChargeMw[0]}, discharge {plan.DischargeMw[0]}");
        // Flag only: the net schedule is the same subtraction as before (no number moves).
        Assert.Equal(plan.DischargeMw[0] - plan.ChargeMw[0], plan.NetMw[0]);

        // An ordinary arbitrage day uses one leg per step: nothing flagged.
        double[] prices = Enumerable.Range(0, 24).Select(h => h < 12 ? 20.0 : 100.0).ToArray();
        StorageLpScheduler.Plan day = StorageLpScheduler.Solve(new StorageEnvelope(50, 50, 10, 90, 50, 0.95, 0.95), prices, 1.0);
        Assert.Equal(LpStatus.Optimal, day.Status);
        Assert.Empty(day.SimultaneousSteps);
        for (int t = 0; t < prices.Length; t++) Assert.Equal(day.DischargeMw[t] - day.ChargeMw[t], day.NetMw[t]);
    }

    // ------------------------------------------------------------------------------------------- #984 peak-shave gap

    private static StorageSite LfpSite(string name, int bus, double mw, double soc, IStorageDispatchPolicy policy, double? chargeEta = null) =>
        new(name, bus, mw, PackModel.Sized(BatteryChemistryLibrary.Lfp, 2.0 * mw * 1e6, 1000, soc, ratedPowerW: mw * 1e6), policy,
            ChargeConverterEfficiency: chargeEta);

    [Fact]
    public void D984_two_peak_shave_sites_share_the_gap_instead_of_each_taking_it_whole()
    {
        // 10 MW demand, a 9.5 MW threshold, two 1 MW sites: the gap is 0.5 MW. Each site used to see the gross 10 MW and
        // request 0.5 MW, so the fleet delivered about 1 MW and left the demand at 9 MW.
        var policy = new PeakShavePolicy(9.5, 0.0);
        var fleet = new StorageFleet(new[] { LfpSite("A", 2, 1.0, 0.5, policy), LfpSite("B", 2, 1.0, 0.5, policy) });
        IReadOnlyList<SiteStepRecord> r = fleet.Advance(0, 12.0, 0.5, 10.0, double.NaN);
        Assert.Equal(0.5, r[0].RequestedMw);   // the first site sees the gross demand, exactly as before
        double seen = 10.0 - r[0].DeliveredMw;  // the second sees what is left
        Assert.Equal(policy.Request(new DispatchContext(0, 12.0, 0.5, seen, double.NaN, 0.5, 1.0)), r[1].RequestedMw);
        Assert.True(r[1].RequestedMw <= Math.Max(0.0, seen - 9.5) + 1e-12, $"second site asked {r[1].RequestedMw} with {seen} MW left");
        Assert.True(10.0 - r[0].DeliveredMw - r[1].DeliveredMw >= 9.5 - 1e-6, "the fleet must not shave below the threshold");
    }

    // ---------------------------------------------------------------------------------------- #1025 charge efficiency

    [Fact]
    public void D1025_a_charge_efficiency_left_out_or_equal_to_the_discharge_value_gives_the_same_bits()
    {
        PackModel P() => PackModel.Sized(BatteryChemistryLibrary.Lfp, 2e6, 1000, 0.5, ratedPowerW: 1e6);
        var plain = new BatteryDcSource(P(), 0.98);
        var same = new BatteryDcSource(P(), 0.98, 0.98);
        Assert.Equal(0.98, plain.ChargeConverterEfficiency);
        foreach (double mw in new[] { -0.7, 0.4, -1.0, 0.0, 0.9 })
        {
            AssertBits(plain.Draw(mw, 60.0), same.Draw(mw, 60.0));
            AssertBits(plain.Pack.Soc, same.Pack.Soc);
            AssertBits(plain.Headroom().DownMw, same.Headroom().DownMw);
        }
        StorageEnvelope e0 = StorageEnvelope.FromPack(P(), 1.0, 0.98, 0.5);
        Assert.Equal(e0, StorageEnvelope.FromPack(P(), 1.0, 0.98, 0.5, chargeConverterEfficiency: 0.98));
    }

    [Fact]
    public void D1025_charging_uses_the_charge_efficiency_and_the_envelope_plans_with_it()
    {
        PackModel P() => PackModel.Sized(BatteryChemistryLibrary.Lfp, 2e6, 1000, 0.5, ratedPowerW: 1e6);
        var src = new BatteryDcSource(P(), 0.98, 0.90);
        src.Draw(-0.5, 1.0);
        PackStepResult chg = src.LastStep!;
        Assert.False(chg.Limited);
        Assert.True(Math.Abs(chg.DcPowerW - (-0.5 * 1e6 * 0.90)) <= 1e-6 * 0.45e6, $"DC {chg.DcPowerW} W");   // AC x etaC, not x 0.98
        var dis = new BatteryDcSource(P(), 0.98, 0.90);
        dis.Draw(0.5, 1.0);
        PackStepResult dch = dis.LastStep!;
        Assert.True(Math.Abs(dch.DcPowerW - 0.5 * 1e6 / 0.98) <= 1e-6 * 0.51e6, $"DC {dch.DcPowerW} W");   // discharge unchanged

        StorageEnvelope e0 = StorageEnvelope.FromPack(P(), 1.0, 0.98, 0.5);
        StorageEnvelope e1 = StorageEnvelope.FromPack(P(), 1.0, 0.98, 0.5, chargeConverterEfficiency: 0.90);
        Assert.Equal(e0.DischargeEfficiency, e1.DischargeEfficiency);
        Assert.Equal(e0.MaxDischargeMw, e1.MaxDischargeMw);
        Assert.True(e1.ChargeEfficiency < e0.ChargeEfficiency, $"{e1.ChargeEfficiency} vs {e0.ChargeEfficiency}");

        Assert.Throws<ArgumentOutOfRangeException>(() => new BatteryDcSource(P(), 0.98, 0.3));
        Assert.Throws<ArgumentOutOfRangeException>(() => StorageEnvelope.FromPack(P(), 1.0, 0.98, 0.5, chargeConverterEfficiency: double.NaN));
    }

    // ------------------------------------------------------------------------------------------- #1352 empty pack

    private static GridModel TwoBusSplit() => new()
    {
        BaseMva = 100, Name = "d4-split",
        Buses = new List<Bus> { new(1, BusType.Slack, Vm: 1.0, BaseKv: 33), new(2, BusType.Pq, Pd: 5, Qd: 1, BaseKv: 33) },
        Branches = new List<Branch> { new Branch(1, 2, 0.01, 0.1, Name: "L12") with { InService = false } },
        Generators = new List<Generator> { new(1, 0, Vg: 1.0) },
    };

    [Fact]
    public void D1352_an_empty_pack_is_not_a_live_source_but_a_charged_one_still_is()
    {
        GridModel m = TwoBusSplit();
        var empty = new StorageFleet(new[] { LfpSite("E", 2, 10.0, BatteryChemistryLibrary.Lfp.SocMin, new IdlePolicy()) });
        empty.Advance(0, 0.0, 0.5, 5.0, double.NaN);
        GridModel withEmpty = empty.Apply(m);
        Generator unit = withEmpty.Generators.Single(g => g.Type == "storage");
        Assert.Equal(Math.Max(0.0, empty.Last[0].DeliveredMw), unit.Pmax);   // was the 10 MW rating
        (_, IslandReport rep) = IslandPartition.Prepare(withEmpty);
        Assert.Contains(2, rep.BlackedOutBuses);          // was elected the island's slack, carrying 5 MW from no energy
        Assert.True(rep.LostLoadMw >= 5.0, $"lost load {rep.LostLoadMw}");

        var charged = new StorageFleet(new[] { LfpSite("C", 2, 10.0, 0.5, new IdlePolicy()) });
        charged.Advance(0, 0.0, 0.5, 5.0, double.NaN);
        GridModel withCharged = charged.Apply(m);
        Assert.Equal(10.0, withCharged.Generators.Single(g => g.Type == "storage").Pmax);   // unchanged
        (_, IslandReport rep2) = IslandPartition.Prepare(withCharged);
        Assert.Contains(2, rep2.ElectedSlackBuses);
    }

    // ------------------------------------------------------------------------------------- #518 / #519 unsettled

    /// <summary>'s two-bus volt-var fixture (#356 / #357): source at 1.05 pu, 20 MW + 10 MVAr at bus 2 through R 0.01,
    /// X 0.2 pu, a 10 MW / 20 MVA Category B volt-var PV unit there, one 60 s step, the continuous cap 1 and tolerance 1e-15
    /// (measured this one unsettled, the reported Q 0.027 MVAr from the solved one).</summary>
    private static GridModel RegressionTwoBus() => new()
    {
        BaseMva = 100, Name = "d4-vv",
        Buses = new List<Bus> { new(1, BusType.Slack, Vm: 1.05, BaseKv: 11), new(2, BusType.Pq, Pd: 20, Qd: 10, BaseKv: 11) },
        Branches = new List<Branch> { new(1, 2, 0.01, 0.2, Name: "L12") },
        Generators = new List<Generator> { new(1, 0, Vg: 1.05) },
    };

    private static QstsStudy RegressionStudy(bool withPv) => new()
    {
        StepSeconds = 60, Steps = 1, OltcEnabled = false, MaxContinuousIterations = 1, ContinuousTolerance = 1e-15,
        Limits = new QstsLimits(0.5, 1.5, 100),
        Pv = withPv ? new[] { new QstsPvUnit("PV", 2, 10, 20, null, new InverterSettings(InverterFunction.VoltVar)) } : Array.Empty<QstsPvUnit>(),
    };

    [Fact]
    public void D518_an_unsettled_step_records_the_set_points_its_solve_used()
    {
        QstsResult q = new QstsEngine(new NewtonRaphsonPowerFlow(), QstsEngineTests.Opt).Run(RegressionTwoBus(), RegressionStudy(withPv: true));
        Assert.True(q.Completed);
        Assert.False(q.Steps[0].Settled);
        PowerFlowResult last = q.LastResult!;
        int i2 = last.BusIds.ToList().IndexOf(2);
        // The PV is folded into bus 2 as a negative load, so the solved net reactive injection there is Q_pv - 10 MVAr.
        double solvedQ = last.QInjMvar[i2] + 10.0;
        Assert.True(Math.Abs(solvedQ - q.Steps[0].PvQ[0]) <= 1e-4, $"recorded Q {q.Steps[0].PvQ[0]}, solved Q {solvedQ}");   // was 0.027 MVAr apart
        Assert.Equal(q.Steps[0].PvQ[0], q.Steps[0].PvMvar);
    }

    [Fact]
    public void D519_hosting_capacity_does_not_certify_a_size_whose_controls_did_not_settle()
    {
        var study = new HostingStudy
        {
            Resource = HostedResource.Pv, Method = HostingMethod.Qsts, Candidates = new[] { 2 }, MaxMw = 10, ToleranceMw = 1,
            MvaPerMw = 2, Inverter = new InverterSettings(InverterFunction.VoltVar), Base = RegressionStudy(withPv: false),
        };
        HostingResult r = HostingCapacity.Run(RegressionTwoBus(), study, () => new NewtonRaphsonPowerFlow(), QstsEngineTests.Opt);
        HostingLocationResult l = r.Locations[0];
        // measured hostingMw 10, failingMw +Infinity, primary None: the 10 MW run is unsettled and was certified.
        Assert.True(l.LimitedWithinRange, $"hosting {l.HostingMw}, failing {l.FailingMw}");
        Assert.Contains(l.Limiting, v => v.Constraint == HostingConstraint.Unsettled);
        Assert.DoesNotContain(l.BaseViolations, v => v.Constraint == HostingConstraint.Unsettled);   // the base settles
    }

    // ------------------------------------------------------------------------------------------- #818 digest v2

    private static QstsResult RunWithStorageNamed(string name)
    {
        var unit = new QstsStorageUnit(name, 3, 0.5, 1.0, 0.5, 0.1, 0.9, 0.95, 0.95, StorageMode.SelfConsumption);
        var study = new QstsStudy { StepSeconds = 60, Steps = 3, OltcEnabled = false, Storage = new[] { unit } };
        return new QstsEngine(new BackwardForwardSweep(), QstsEngineTests.Opt).Run(QstsEngineTests.Feeder(oltc: false), study);
    }

    [Fact]
    public void D818_two_different_studies_collided_under_digest_v1_and_differ_under_v2()
    {
        QstsResult a = RunWithStorageNamed("battery-north"), b = RunWithStorageNamed("battery-south");
        Assert.True(a.Completed && b.Completed);
        Assert.NotEqual(a.StorageNames, b.StorageNames);
        // The proof that v1 was wrong: two studies with different devices, one digest. The contract says equal digests
        // mean equal results; these results name different units.
        Assert.Equal(a.Digest(1), b.Digest(1));
        Assert.NotEqual(a.Digest(2), b.Digest(2));
        Assert.NotEqual(a.Digest(), b.Digest());

        // Versioned: the default is v2 (prefixed); a v1 digest recorded before D4 still verifies as v1.
        Assert.Equal(2, QstsResult.DigestVersion);
        Assert.StartsWith(QstsResult.DigestV2Prefix, a.Digest(), StringComparison.Ordinal);
        Assert.Equal(a.Digest(2), a.Digest());
        Assert.Matches("^[0-9a-f]{64}$", a.Digest(1));
        Assert.True(a.VerifyDigest(a.Digest(1)));
        Assert.True(a.VerifyDigest(a.Digest(2)));
        Assert.False(a.VerifyDigest(b.Digest(2)));
        Assert.True(a.VerifyDigest(b.Digest(1)));   // the v1 collision, still accepted as what v1 said
        Assert.False(a.VerifyDigest("not-a-digest"));
        Assert.Throws<ArgumentOutOfRangeException>(() => a.Digest(3));

        // Deterministic: the same study gives the same v2 digest.
        Assert.Equal(a.Digest(), RunWithStorageNamed("battery-north").Digest());
    }

    // ---------------------------------------------------------------------------------- #1288 / #1293 LiveSim rollback

    /// <summary>Two buses, a synchronous slack and a load bus with a bound grid-following storage unit whose detection
    /// latency (30 s) is longer than its 512-sample history holds at the live substep: GR-620 refuses it part way through
    /// the first one-minute tick, after the storage site has advanced, the network has solved and the responders and the
    /// fleet have stepped.</summary>
    private static (LiveSim Sim, StorageFleet Fleet) LiveWithRefusingAsset()
    {
        AssetClass cls = AssetTestHelpers.GflClass("late", detectionLatencyS: 30.0);
        AssetDynamicsModel bundle = AssetTestHelpers.Bundle(new[] { cls }, new AssetBinding("storage", cls.Name));
        var m = new GridModel
        {
            BaseMva = 100, Name = "d4-live",
            Buses = new List<Bus> { new(1, BusType.Slack, BaseKv: 400, Name: "A"), new(2, BusType.Pq, Pd: 500, Qd: 50, BaseKv: 400, Name: "B") },
            Branches = new List<Branch> { new(1, 2, 0.001, 0.01) },
            Generators = new List<Generator>
            {
                new(1, Pg: 400, MBase: 10_000, H: 4.0, Name: "sync", Type: "ccgt"),
                new(2, Pg: 100, MBase: 400, H: 0, Name: "bess", Type: "storage"),
            },
            AssetDynamics = bundle,
        };
        var fleet = new StorageFleet(new[] { LfpSite("site", 2, 10.0, 0.5, new SchedulePolicy(new[] { 8.0, 8.0, 8.0 })) });
        return (new LiveSim(m, holdSteady: true, dynamicsConfig: LiveSim.AuthoredBundleConfig(m), storage: fleet), fleet);
    }

    private static object StepState(LiveSim sim) =>
        typeof(LiveSim).GetMethod("CaptureStep", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(sim, null)!;

    [Fact]
    public void D1288_D1293_a_step_that_throws_leaves_the_live_loop_bit_for_bit_as_it_was()
    {
        (LiveSim sim, StorageFleet fleet) = LiveWithRefusingAsset();
        double soc0 = fleet.Sites[0].Pack.Soc;
        List<string> before = Flatten(StepState(sim), skip: "CarriedAmbient");

        var ex = Assert.Throws<InvalidOperationException>(() => sim.Step(0, 1.0));
        Assert.Contains("detection latency", ex.Message, StringComparison.Ordinal);
        // Storage, the frequency integrator (responders and every fleet controller), the deficit, the warm start, the
        // passive state and the clock are the pre-step state, bit for bit. Before, the site had discharged over the minute.
        Assert.Equal(before, Flatten(StepState(sim), skip: "CarriedAmbient"));
        AssertBits(soc0, fleet.Sites[0].Pack.Soc);
        Assert.Empty(fleet.Last);

        // A retry starts from that same state and fails the same way, moving nothing (the ambient draw the first attempt
        // made is carried, not drawn again).
        List<string> afterOne = Flatten(StepState(sim), skip: "");
        Assert.Throws<InvalidOperationException>(() => sim.Step(0, 1.0));
        Assert.Equal(afterOne, Flatten(StepState(sim), skip: ""));
    }

    // ---------------------------------------------------------------------------------------- #1433 result memory cap

    [Fact]
    public void D1433_a_study_whose_records_would_pass_the_memory_cap_is_refused_by_name()
    {
        GridModel m = QstsEngineTests.Feeder();
        var huge = new QstsStudy { StepSeconds = 1, Steps = QstsStudy.MaxSteps };
        Assert.True(huge.EstimatedResultBytes(m) > QstsStudy.DefaultMaxResultBytes);
        var ex = Assert.Throws<InvalidDataException>(() => huge.Validate(m));
        Assert.Contains("QSTS result memory cap maxResultMegabytes = 8192 MiB", ex.Message, StringComparison.Ordinal);
        // The override lifts it; and an ordinary day is nowhere near the default.
        (huge with { MaxResultBytes = long.MaxValue }).Validate(m);
        var day = new QstsStudy { StepSeconds = 900, Steps = 96 };
        Assert.True(day.EstimatedResultBytes(m) < 1024 * 1024);
        day.Validate(m);
        Assert.Throws<InvalidDataException>(() => (day with { MaxResultBytes = 0 }).Validate(m));

        // The study file's setting (MiB).
        string json = """{ "format": "gridsim-qsts/1", "stepSeconds": 1, "steps": 100000, "maxResultMegabytes": 1 }""";
        QstsStudy fromFile = QstsFile.Parse(json, "d4.json", ".", m);
        Assert.Equal(1024L * 1024, fromFile.MaxResultBytes);
        Assert.Contains("maxResultMegabytes = 1 MiB", Assert.Throws<InvalidDataException>(() => fromFile.Validate(m)).Message, StringComparison.Ordinal);
        Assert.Equal(QstsStudy.DefaultMaxResultBytes, QstsFile.Parse("""{ "format": "gridsim-qsts/1", "stepSeconds": 1, "steps": 2 }""", "d4.json", ".", m).MaxResultBytes);
    }

    // ------------------------------------------------------------------------------------------ #526 CSV streaming

    private static double[] Csv(string content, string? columnJson, long? cap = null)
    {
        string path = TestTemp.Under("gridsim-d4-" + Guid.NewGuid().ToString("N") + ".csv");
        File.WriteAllText(path, content);
        try
        {
            JsonElement? column = null;
            if (columnJson is not null) { using JsonDocument d = JsonDocument.Parse(columnJson); column = d.RootElement.Clone(); }
            return cap is long c ? QstsFile.ReadCsvColumn(path, column, "profile 'p'", null, c) : QstsFile.ReadCsvColumn(path, column, "profile 'p'");
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void D526_the_csv_profile_reader_streams_with_a_sample_cap_and_keeps_its_answers_and_messages()
    {
        const string csv = "# comment\ntime,load\n0,0.5\n\n1,0.6\n2,0.7\n3,0.8\n";
        Assert.Equal(new[] { 0.5, 0.6, 0.7, 0.8 }, Csv(csv, "\"load\""));
        Assert.Equal(new[] { 0.5, 0.6, 0.7, 0.8 }, Csv(csv, "1"));
        Assert.Equal(new[] { 0.5, 0.6, 0.7, 0.8 }, Csv(csv, "1", cap: 4));
        var capped = Assert.Throws<InvalidDataException>(() => Csv(csv, "1", cap: 3));
        Assert.Contains("above the QSTS profile sample cap of 3", capped.Message, StringComparison.Ordinal);
        Assert.Equal(GridSim.Core.Security.SideFile.CsvMaxBytes / 2, QstsFile.DefaultMaxProfileSamples);

        // The old precedence: a line that cannot be split is reported before an earlier bad number (every line was split
        // first), and a bad number names its file line.
        var quote = Assert.Throws<InvalidDataException>(() => Csv("a,b\n1,x\n2,3\n4,\"5\n", "1"));
        Assert.Contains("line 4", quote.Message, StringComparison.Ordinal);
        var number = Assert.Throws<InvalidDataException>(() => Csv("a,b\n1,2\n3,x\n", "1"));
        Assert.Contains("line 3: column 1 is not a finite number", number.Message, StringComparison.Ordinal);
        Assert.Contains("has no rows", Assert.Throws<InvalidDataException>(() => Csv("# only\n\n", "0")).Message, StringComparison.Ordinal);
        Assert.Contains("has no data rows", Assert.Throws<InvalidDataException>(() => Csv("a,b\n", "\"b\"")).Message, StringComparison.Ordinal);
        Assert.Contains("has 2 columns; name one", Assert.Throws<InvalidDataException>(() => Csv("1,2\n3,4\n", null)).Message, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------------------ helpers

    private static void AssertBits(double expected, double actual) =>
        Assert.True(BitConverter.DoubleToInt64Bits(expected) == BitConverter.DoubleToInt64Bits(actual), $"expected {expected:R}, got {actual:R}");

    /// <summary>Every field of <paramref name="o"/>, recursively, as text (doubles as their bits), skipping fields whose
    /// name contains <paramref name="skip"/> (empty: none). Two captures flatten alike exactly when they hold the same
    /// values.</summary>
    private static List<string> Flatten(object o, string skip)
    {
        var acc = new List<string>();
        Walk(o, acc, new HashSet<object>(ReferenceEqualityComparer.Instance), skip, 0);
        return acc;
    }

    private static void Walk(object? o, List<string> acc, HashSet<object> seen, string skip, int depth)
    {
        if (depth > 24) { acc.Add("deep"); return; }
        switch (o)
        {
            case null: acc.Add("null"); return;
            case double d: acc.Add("d" + BitConverter.DoubleToInt64Bits(d).ToString(CultureInfo.InvariantCulture)); return;
            case float f: acc.Add("f" + BitConverter.SingleToInt32Bits(f).ToString(CultureInfo.InvariantCulture)); return;
            case string s: acc.Add("s" + s); return;
            case Delegate dl: acc.Add("fn" + RuntimeHelpers.GetHashCode(dl).ToString(CultureInfo.InvariantCulture)); return;
            case Enum e: acc.Add("e" + e); return;
            case Type ty: acc.Add("t" + ty.FullName); return;
            // Immutable reference data shared by every copy (and free to cache derived values lazily): named, not walked.
            case ChemistryParameters c: acc.Add("chem" + c.Name); return;
        }
        Type t = o.GetType();
        if (t.IsPrimitive || o is decimal) { acc.Add(Convert.ToString(o, CultureInfo.InvariantCulture)!); return; }
        if (!t.IsValueType && !seen.Add(o)) { acc.Add("seen"); return; }
        if (o is Array arr)
        {
            acc.Add("n" + arr.Length.ToString(CultureInfo.InvariantCulture));
            foreach (object? x in arr) Walk(x, acc, seen, skip, depth + 1);
            return;
        }
        for (Type? tt = t; tt is not null && tt != typeof(object); tt = tt.BaseType)
            foreach (FieldInfo fi in tt.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                         .OrderBy(f => f.Name, StringComparer.Ordinal))
            {
                if (skip.Length > 0 && fi.Name.Contains(skip, StringComparison.Ordinal)) continue;
                acc.Add(fi.Name);
                Walk(fi.GetValue(o), acc, seen, skip, depth + 1);
            }
    }
}
