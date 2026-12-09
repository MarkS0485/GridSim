using System.Text;
using GridSim.Core.Analysis;
using GridSim.Core.Analysis.Opf;
using GridSim.Core.Assets;
using GridSim.Core.IO;
using GridSim.Core.IO.Cim;
using GridSim.Core.Model;
using GridSim.Core.PowerFlow;
using GridSim.Core.Protection;
using GridSim.Core.Protection.Devices;
using GridSim.Core.Protection.Placed;
using GridSim.Core.Protection.ShortCircuit;
using GridSim.Core.Protection.ShortCircuit.Ansi;
using GridSim.Core.Protection.ShortCircuit.Ena;
using GridSim.Core.Protection.ShortCircuit.Iec61363;
using GridSim.Core.Protection.Workflow;
using GridSim.Core.Scheduling;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// Deferred decisions batch D3 (2026-12-06): protection, contingency and OPF. P2 (a verdict needs evidence) for the
/// coordination and N-2 verbs, the SCOPF post-outage rows, distributed-slack limits, vector-shift latency, bypassed CIM line
/// shunts, explicit outage screens, unsettled taps, OPF fixing multipliers, shard branch identity and sidecar keys. Each test
/// names its tracker id.
/// </summary>
public sealed class RegressionDeferredD3Tests
{
    // ------------------------------------------------------------------------------------------ #474 distributed slack

    [Fact]
    public void Bug474_allocate_with_nothing_to_share_still_holds_a_unit_scheduled_above_its_range()
    {
        (double[] pg, double unplaced) = DistributedSlackPowerFlow.Allocate(
            new[] { 20.0, 0.0 }, new[] { 0.5, 0.5 }, new[] { 0.0, 0.0 }, new[] { 15.0, 15.0 }, 0.0);
        Assert.Equal(new[] { 15.0, 5.0 }, pg);
        Assert.Equal(0.0, unplaced);

        // Every unit within its range: the early stop, the schedule returned to the bit.
        double[] pg0 = { 7.25, -0.0, 3.0 };
        (double[] same, double left) = DistributedSlackPowerFlow.Allocate(pg0, new[] { 0.2, 0.3, 0.5 },
            new[] { 0.0, -1.0, 0.0 }, new[] { 10.0, 1.0, 5.0 }, 0.0);
        Assert.Equal(pg0.Select(BitConverter.DoubleToInt64Bits), same.Select(BitConverter.DoubleToInt64Bits));
        Assert.Equal(0.0, left);
    }

    [Fact]
    public void Bug474_a_balanced_two_bus_case_with_a_unit_above_pmax_is_dispatched_within_the_limits()
    {
        var m = new GridModel
        {
            BaseMva = 100,
            Buses = new[] { new Bus(1, BusType.Slack), new Bus(2, BusType.Pv, Pd: 20) },
            Generators = new[] { new Generator(1, 20, Pmin: 0, Pmax: 15), new Generator(2, 0, Pmin: 0, Pmax: 15) },
            Branches = new[] { new Branch(1, 2, 0, 0.1) },
        };
        var ds = new DistributedSlackPowerFlow(new NewtonRaphsonPowerFlow(), ParticipationRule.Equal);
        PowerFlowResult r = ds.Solve(m, new PowerFlowOptions());
        Assert.True(r.Converged, ds.LastNote);
        Assert.True(Math.Abs(ds.LastDispatchMw[0] - 15.0) <= 1e-3, $"unit 1 {ds.LastDispatchMw[0]:R}");
        Assert.True(Math.Abs(ds.LastDispatchMw[1] - 5.0) <= 1e-3, $"unit 2 {ds.LastDispatchMw[1]:R}");
        Assert.All(ds.LastDispatchMw, p => Assert.True(p <= 15.0 && p >= 0.0));
    }

    // ------------------------------------------------------------------------------------------ #464 SCOPF lower post rating

    // 's four-bus case: a triangle 1-2-3 and a radial 1-4 (RateA 100, RateB 50) feeding 80 MW at bus 4. The outage of
    // 2-3 does not touch 1-4 (LODF 0), so 1-4 still carries 80 MW after it, above the selected RateB of 50.
    private static GridModel Radial(double rateB) => new()
    {
        Name = "d3-464",
        BaseMva = 100,
        Buses = new[] { new Bus(1, BusType.Slack), new Bus(2, BusType.Pq), new Bus(3, BusType.Pq), new Bus(4, BusType.Pq, Pd: 80) },
        Generators = new[] { new Generator(1, 0, Pmin: 0, Pmax: 200) },
        Branches = new[]
        {
            new Branch(1, 2, 0, 0.1, RateAMva: 200), new Branch(2, 3, 0, 0.1, RateAMva: 200), new Branch(1, 3, 0, 0.1, RateAMva: 200),
            new Branch(1, 4, 0, 0.1, RateAMva: 100, RateBMva: rateB),
        },
    };

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Bug464_an_untouched_branch_still_meets_a_lower_post_outage_rating(bool generation)
    {
        var opt = new ScopfOptions { CostPerGen = new[] { 10.0 }, Contingencies = new[] { 1 }, PostContingencyRating = PostFaultRating.RateB, ConstraintGeneration = generation };
        ScopfResult low = DcScopf.Solve(Radial(50), opt);
        Assert.NotEqual(ScopfStatus.Optimal, low.Status);   // KCL at bus 4 needs 80 MW on 1-4; 50 MW is the limit after the outage

        // A post rating at or above RateA is implied by the base row: optimal, the pair not in the LP, as before.
        ScopfResult high = DcScopf.Solve(Radial(150), opt);
        Assert.Equal(ScopfStatus.Optimal, high.Status);
        Assert.Equal(80.0, high.BaseFlowsMw[3], 9);
        Assert.DoesNotContain(high.Bindings, x => x.Branch == 3 && x.Contingency == 1);
    }

    // ------------------------------------------------------------------------------------------ #1034 explicit screens

    [Fact]
    public void Bug1034_an_explicit_outage_of_a_branch_already_out_of_service_is_refused()
    {
        GridModel c9 = IeeeCases.Case9();
        GridModel m = c9.CopyWith(branches: c9.Branches.Select((b, k) => k == 4 ? b with { InService = false } : b).ToList());
        ArgumentException e = Assert.Throws<ArgumentException>(() => ContingencyAnalysis.ScreenOutage(m, new[] { 4 }));
        Assert.Contains("is out of service", e.Message, StringComparison.Ordinal);
        Assert.Throws<ArgumentException>(() => ContingencyAnalysis.ScreenOutageSetsBatched(m, new IReadOnlyList<int>[] { new[] { 2, 4 } }));
        Assert.NotNull(ContingencyAnalysis.ScreenOutage(m, new[] { 2 }));   // an in-service branch is screened as before
    }

    // ------------------------------------------------------------------------------------------ #1043 unsettled taps

    [Fact]
    public void Bug1043_a_converged_row_with_unsettled_taps_is_not_secure()
    {
        var settled = new ContingencyResult("L", true, 50, 0, 0.98, 1.02, Array.Empty<string>());
        Assert.True(settled.Secure);
        ContingencyResult unsettled = settled with { TapsUnsettled = true, Note = "tap changers not settled after 25 pass(es)" };
        Assert.False(unsettled.Secure);
        Assert.True(unsettled.Converged);
        Assert.False((unsettled with { NettedAgainstBase = true }).Secure);   // netting keeps the flag
    }

    // ------------------------------------------------------------------------------------------ #1283 shard identity

    [Fact]
    public void Bug1283_named_parallel_circuits_are_bound_by_name_when_a_frame_reorders_them()
    {
        GridModel c9 = IeeeCases.Case9();
        var baseBranches = c9.Branches.ToList();
        baseBranches.Add(c9.Branches[1] with { Name = "4-5 A", X = 0.1 });
        baseBranches.Add(c9.Branches[1] with { Name = "4-5 B", X = 0.3 });
        GridModel before = c9.CopyWith(branches: baseBranches);
        var swapped = c9.Branches.ToList();
        swapped.Add(c9.Branches[1] with { Name = "4-5 B", X = 0.3 });
        swapped.Add(c9.Branches[1] with { Name = "4-5 A", X = 0.1 });
        GridModel frame = c9.CopyWith(branches: swapped);

        AnalysisJobLibrary.BranchKey[] keys = AnalysisJobLibrary.BranchKey.ForEach(before);
        Dictionary<AnalysisJobLibrary.BranchKey, int> index = AnalysisJobLibrary.BranchKey.IndexOf(frame);
        int a = before.Branches.Count - 2, b = before.Branches.Count - 1;
        Assert.Equal("4-5 A", frame.Branches[index[keys[a]]].Name);
        Assert.Equal("4-5 B", frame.Branches[index[keys[b]]].Name);
        // The circuit is the branch name ("" when there is none); unnamed twins keep the occurrence rule (R288).
        Assert.Equal(new AnalysisJobLibrary.BranchKey(4, 5, c9.Branches[1].Name ?? "", 0), AnalysisJobLibrary.BranchKey.ForEach(c9)[1]);
    }

    // ------------------------------------------------------------------------------------------ #1336 sidecar keys

    private const string AnsiSource = """{"bus":1,"name":"G1","class":"test","xOverR":40,"local":true,"firstCycleMultiplier":1,"interruptingMultiplier":1.0}""";
    private const string G74Gen = """{"bus":1,"name":"G1","xdTransPu":0.3,"xdSyncPu":1.2,"tdSubS":0.05,"tdTransS":1.0}""";
    private const string I61363Gen = """{"bus":1,"name":"G1","xdTransPu":0.3,"xdSyncPu":1.2,"tdSubS":0.05,"tdTransS":1.0,"taS":0.04}""";

    [Fact]
    public void Bug1336_a_duplicate_generator_key_in_a_sidecar_is_refused()
    {
        FormatException a = Assert.Throws<FormatException>(() => AnsiData.Parse("{\"schema\":\"gridsim-ansi-data/1\",\"sources\":[" + AnsiSource + "," + AnsiSource + "]}"));
        Assert.Contains("sources[1]: a second entry for 'G1' at bus 1", a.Message, StringComparison.Ordinal);
        FormatException g = Assert.Throws<FormatException>(() => G74Data.Parse("{\"schema\":\"gridsim-g74-data/1\",\"generators\":[" + G74Gen + "," + G74Gen + "],\"motors\":[]}"));
        Assert.Contains("generators[1]: a second entry", g.Message, StringComparison.Ordinal);
        FormatException i = Assert.Throws<FormatException>(() => Iec61363Data.Parse("{\"schema\":\"gridsim-iec61363-data/1\",\"generators\":[" + I61363Gen + "," + I61363Gen + "],\"motors\":[]}"));
        Assert.Contains("generators[1]: a second entry", i.Message, StringComparison.Ordinal);

        // Two names at one bus are two keys: accepted.
        AnsiData ok = AnsiData.Parse("{\"schema\":\"gridsim-ansi-data/1\",\"sources\":[" + AnsiSource + "," + AnsiSource.Replace("G1", "G2", StringComparison.Ordinal) + "]}");
        Assert.Equal(2, ok.Sources.Count);
    }

    // ------------------------------------------------------------------------------------------ #497 vector-shift latency

    [Fact]
    public void Bug497_the_phase_window_ends_on_the_delayed_sample()
    {
        // 20 ms samples, phase 0 deg until t = 0.1 s, then 20 deg. With a 0.1 s detection latency the jump is seen at 0.2 s.
        var d = new MeasurementDelay();
        var seen = new List<(double T, double Step0, double Step)>();
        for (int k = 0; k <= 15; k++)
        {
            double t = k * 0.02;
            d.Push(t, 50.0, 0.0, t >= 0.1 - 1e-12 ? 20.0 : 0.0);
            seen.Add((t, d.PhaseStep(t, 0.02), d.PhaseStep(t, 0.02, 0.1)));
        }
        Assert.Equal(20.0, seen.Single(s => Math.Abs(s.T - 0.1) < 1e-9).Step0);   // undelayed: seen at once
        Assert.Equal(0.0, seen.Single(s => Math.Abs(s.T - 0.1) < 1e-9).Step);     // delayed: not yet
        double firstDelayed = seen.First(s => s.Step != 0.0).T;
        Assert.True(Math.Abs(firstDelayed - 0.2) < 1e-9, $"delayed detection at {firstDelayed:R} s");
        // A zero latency is the old reading, bit for bit.
        Assert.Equal(BitConverter.DoubleToInt64Bits(d.PhaseStep(0.3, 0.02)), BitConverter.DoubleToInt64Bits(d.PhaseStep(0.3, 0.02, 0.0)));
    }

    // ------------------------------------------------------------------------------------------ #499 bypassed line shunts

    private const string Head = """<rdf:RDF xmlns:cim="http://iec.ch/TC57/2013/CIM-schema-cim16#" xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">""";
    private static string Nm(string n) => $"<cim:IdentifiedObject.name>{n}</cim:IdentifiedObject.name>";
    private static string Cn(string id) =>
        $"""<cim:ConnectivityNode rdf:ID="_{id}">{Nm(id)}<cim:ConnectivityNode.ConnectivityNodeContainer rdf:resource="#_vl1"/></cim:ConnectivityNode>""";
    private static string Tc(string id, string equip, string cn, int seq = 0) =>
        $"""<cim:Terminal rdf:ID="_{id}"><cim:Terminal.ConductingEquipment rdf:resource="#_{equip}"/><cim:Terminal.ConnectivityNode rdf:resource="#_{cn}"/>{(seq > 0 ? $"<cim:ACDCTerminal.sequenceNumber>{seq}</cim:ACDCTerminal.sequenceNumber>" : "")}</cim:Terminal>""";

    [Fact]
    public void Bug499_a_line_bypassed_by_closed_switches_keeps_its_shunts_on_the_joined_bus()
    {
        // Line L1 (bch 1e-4 S, gch 1e-5 S at 132 kV) in parallel with a closed breaker: one bus, no branch, and the bus
        // carries the line's whole shunt: Bs = 1e-4 x 132^2 = 1.7424 MVAr, Gs = 1e-5 x 132^2 = 0.17424 MW.
        string doc = Head + string.Concat(
            """<cim:BaseVoltage rdf:ID="_bv132"><cim:BaseVoltage.nominalVoltage>132</cim:BaseVoltage.nominalVoltage></cim:BaseVoltage>""",
            """<cim:VoltageLevel rdf:ID="_vl1"><cim:VoltageLevel.BaseVoltage rdf:resource="#_bv132"/></cim:VoltageLevel>""",
            Cn("a"), Cn("b"),
            $"""<cim:Breaker rdf:ID="_BYP">{Nm("BYP")}<cim:Switch.normalOpen>false</cim:Switch.normalOpen><cim:Switch.retained>false</cim:Switch.retained></cim:Breaker>""",
            Tc("BYP_t1", "BYP", "a", 1), Tc("BYP_t2", "BYP", "b", 2),
            $"""<cim:ACLineSegment rdf:ID="_L1">{Nm("L1")}<cim:ACLineSegment.r>1.7424</cim:ACLineSegment.r><cim:ACLineSegment.x>17.424</cim:ACLineSegment.x><cim:ACLineSegment.bch>0.0001</cim:ACLineSegment.bch><cim:ACLineSegment.gch>0.00001</cim:ACLineSegment.gch></cim:ACLineSegment>""",
            Tc("L1_t1", "L1", "a", 1), Tc("L1_t2", "L1", "b", 2),
            $"""<cim:SynchronousMachine rdf:ID="_G1">{Nm("G1")}<cim:RotatingMachine.p>-50</cim:RotatingMachine.p></cim:SynchronousMachine>""",
            Tc("G1_t", "G1", "a")) + "</rdf:RDF>";
        CimNetwork net = CimImporter.Parse(doc);
        Assert.Single(net.Buses);
        Assert.Empty(net.Branches);
        CimBranch kept = Assert.Single(net.Bypassed);
        Assert.Equal(1e-4, kept.B);
        Assert.Equal(1e-5, kept.G);
        GridModel m = CimGridModelBridge.ToGridModel(net);
        Bus bus = Assert.Single(m.Buses);
        Assert.Empty(m.Branches);
        Assert.True(Math.Abs(bus.Bs - 1.7424) <= 1e-12, $"Bs {bus.Bs:R}");
        Assert.True(Math.Abs(bus.Gs - 0.17424) <= 1e-12, $"Gs {bus.Gs:R}");
    }

    // ------------------------------------------------------------------------------------------ #998 OPF fixing multipliers

    [Fact]
    public void Bug998_reactive_power_optimisation_reports_the_held_p_as_a_fixing_multiplier_not_a_limit()
    {
        // case9's non-slack units (163 MW in 10..300, 85 MW in 10..270) are interior: no Pmin or Pmax can bind there.
        GridModel m = S10TestSupport.LoadMatpower("lib/case9.m").Model;
        AcOpfExtendedResult r = AcOpfExtended.Solve(m, new AcOpfExtendedOptions { Objective = AcOpfObjective.ReactivePower });
        Assert.True(r.Converged, r.Base.Message);
        foreach (int g in new[] { 1, 2 })
        {
            AcOpfGenResult u = r.Base.Generators[g];
            Assert.Equal(0.0, u.MuPmin);
            Assert.Equal(0.0, u.MuPmax);
            string who = $"generator {g} at bus {u.Bus}";
            Assert.DoesNotContain(r.Base.Binding, b => b.Element == who && b.Kind is "Pmin" or "Pmax");
        }
        Assert.Contains(r.Base.Binding, b => b.Kind == "Pfix");
    }

    // ------------------------------------------------------------------------------------------ #841 tabulated 50N/51N

    private const string TabulatedCurves = """
    { "format": "gridsim-protection-curve/1",
      "source": { "kind": "synthetic", "title": "GridSim synthetic test fixture - NOT vendor data", "publisher": "GridSim tests",
                  "url": "n/a (synthetic)", "locator": "this file", "retrieved": "2026-12-06" },
      "curves": [ { "id": "T-ef", "kind": "operate", "points": [[10, 100.0], [100000, 50.0]] } ] }
    """;

    [Fact]
    public void Bug841_a_tabulated_earth_fault_shot_with_no_g5_pickup_leaves_the_study_incomplete()
    {
        // T4 of RC5 WP4: 1-2-3 radial, earthed source at 1. A (iec-si 51N on 2-3) is graded; B (51N on 1-2) runs on a
        // tabulated curve with pickupA 0 and no instantaneous element, so its earth-fault sensitivity (G5) has no pickup.
        var m = new GridModel
        {
            Name = "d3-841",
            BaseMva = 100,
            Buses = Enumerable.Range(1, 3).Select(i => new Bus(i, i == 1 ? BusType.Slack : BusType.Pq, BaseKv: 132)).ToArray(),
            Generators = new[] { new Generator(1, 0.0, Vg: 1.0, MBase: 100.0, SubtransientXdPu: 0.2, NegativeSeqXPu: 0.2) { ZeroSequenceZPu = new MachineZeroSequence(0.0, 0.05) } },
            Branches = new[] { new Branch(1, 2, R: 0.0, X: 0.2, X0: 0.6), new Branch(2, 3, R: 0.0, X: 0.4, X0: 1.2) },
        };
        const string ct = "\"ct\": { \"primaryA\": 400, \"secondaryA\": 1 }, \"vt\": { \"primaryV\": 132000, \"secondaryV\": 110 }";
        string doc = "{ \"manifestVersion\": \"gridsim-devices/1\", \"devices\": [ "
            + "{ \"id\": \"A\", \"type\": \"relay\", \"function\": \"51N\", \"branch\": { \"index\": 1, \"from\": 2, \"to\": 3, \"end\": \"from\" }, " + ct
            + ", \"shots\": [ { \"curve\": \"iec-si\", \"pickupA\": 0.2, \"timeDial\": 0.05 } ] }, "
            + "{ \"id\": \"B\", \"type\": \"relay\", \"function\": \"51N\", \"branch\": { \"index\": 0, \"from\": 1, \"to\": 2, \"end\": \"from\" }, " + ct
            + ", \"shots\": [ { \"curve\": \"T-ef\", \"pickupA\": 0, \"timeDial\": 1 } ] } ] }";
        var lib = new CurveLibrary();
        lib.Load(Encoding.UTF8.GetBytes(TabulatedCurves), "d3-841.json");
        BoundDeviceSet b = DeviceSetValidator.Bind(DeviceSet.Parse(Encoding.UTF8.GetBytes(doc)), m, lib);
        PlacedCoordinationResult r = PlacedCoordination.Run(b, new[] { FaultSpec.AtBus(3) }, new[] { FaultType.SingleLineToGround }, 0.4);
        Assert.Contains(r.NotEvaluated, n => n.Subject == "B" && n.Check == "earth-fault sensitivity (G5)");
        Assert.NotEqual(PlacedVerdict.Coordinated, r.Verdict);
        if (!r.Pairs.Any(p => p.Evaluated && !p.Coordinated) && r.Checks.All(c => c.Passed))
            Assert.Equal(PlacedVerdict.Incomplete, r.Verdict);
    }

    // ------------------------------------------------------------------------------------------ #628 / #648 / #814 CLI (P2)

    private const string R407Devices = """
    { "manifestVersion": "gridsim-devices/1", "devices": [
      { "id": "R1", "type": "relay", "branch": { "index": 0, "from": 1, "to": 4, "end": "from" },
        "ct": { "primaryA": 1000, "secondaryA": 1 }, "shots": [ { "curve": "iec-si", "pickupA": 0.1, "timeDial": 0.2 } ] },
      { "id": "R2", "type": "relay", "branch": { "index": 1, "from": 4, "to": 5, "end": "from" },
        "shots": [ { "curve": "ieee-vi", "pickupA": 50, "timeDial": 0.1 } ] } ] }
    """;

    private static string Work(string tag)
    {
        string d = TestTemp.Under("gridsim-d3-" + tag + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(d);
        return d;
    }

    [Fact]
    public void Bug648_628_sc_trace_and_fault_line_with_no_graded_pair_are_not_evaluated_exit_3()
    {
        // case9: R2 sits on 4-5, inside the 4-5-6-7-8-9 loop, so its direction is unresolved and it is in no pair; R1 alone
        // has no upstream device. No pair is graded at bus 5 or along 1-4.
        string dev = Path.Combine(Work("trace"), "devices.json");
        File.WriteAllText(dev, R407Devices);
        CliProcess.Result t = CliProcess.RunBuilt("sc-trace", "case9", "--devices", dev, "--bus", "5");
        Assert.True(t.ExitCode == 3, t.ToString());
        Assert.Contains("coordination: not evaluated", t.StdOut, StringComparison.Ordinal);
        CliProcess.Result fl = CliProcess.RunBuilt("fault-line", "case9", "--devices", dev, "--branch", "0", "--fractions", "0,0.5,1");
        Assert.True(fl.ExitCode == 3, fl.ToString());
        Assert.Contains("NOT EVALUATED (no pair graded)", fl.StdOut, StringComparison.Ordinal);
    }

    // #814: a model with one branch. An N-2 screen needs two branches, so no pair can be formed (the TooFewBranches
    // note). Box run 1 showed the first version of this test was wrong: it used a ring of three with "--candidates 1",
    // but the pruned screen always ranks at least k = 2 candidates (RankCandidates takes max(candidateCount, k)), so
    // the ring formed one pair, which islands a bus: a screened, failing pair, exit 3 as NOT SECURE, and no note.
    private const string Line2 = """
    function mpc = line2
    mpc.version = '2';
    mpc.baseMVA = 100;
    mpc.bus = [
    	1	3	0	0	0	0	1	1	0	132	1	1.1	0.9;
    	2	1	20	5	0	0	1	1	0	132	1	1.1	0.9;
    ];
    mpc.gen = [
    	1	20	0	100	-100	1	100	1	200	0;
    ];
    mpc.branch = [
    	1	2	0.01	0.1	0	200	200	200	0	0	1	-360	360;
    ];
    """;

    [Fact]
    public void Bug814_an_n2_screen_that_forms_no_pair_is_not_evaluated_exit_3()
    {
        // One branch: no 2-outage combination exists, the base case is clean, and nothing was screened.
        string line = Path.Combine(Work("n2"), "line2.m");
        File.WriteAllText(line, Line2);
        CliProcess.Result r = CliProcess.RunBuilt("nminus2", line, "--candidates", "1");
        Assert.True(r.ExitCode == 3, r.ToString());
        Assert.Contains("No pairs screened", r.StdOut, StringComparison.Ordinal);
        Assert.Contains("Verdict: NOT EVALUATED, no outage was screened (exit 3).", r.StdOut, StringComparison.Ordinal);
    }
}
