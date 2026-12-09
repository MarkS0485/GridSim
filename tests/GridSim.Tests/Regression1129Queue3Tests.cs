using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;
using GridSim.Core.Analysis;
using GridSim.Core.Analysis.Opf;
using GridSim.Core.Analysis.Ras;
using GridSim.Core.Dynamics.Emt.Nodal;
using GridSim.Core.IO;
using GridSim.Core.IO.Cim;
using GridSim.Core.IO.Cim.Profiles;
using GridSim.Core.IO.Psse;
using GridSim.Core.Journal;
using GridSim.Core.Model;
using GridSim.Core.Model.Substations;
using GridSim.Core.Numerics;
using GridSim.Core.PowerFlow;
using GridSim.Core.PowerFlow.Equivalents;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// Fixes from the ranked bug queue of the 2026-11-28/29 sweep (bug job, pass 3). Each test fails without its fix.
/// </summary>
public sealed class Regression1129Queue3Tests
{
    // ---- #203 analysis-014: the AC-SCOPF screen reads its branch flows from the tap-regulated model ----------------

    // Two buses joined by two transformers T1 and T2 (R 0.005, X 0.1 pu each, base 100 MVA). Bus 1: slack, one unit at
    // 10 per MWh. Bus 2: 80 MW + 30 MVAr. T1's OLTC holds bus 2 at 0.95 pu (deadband 0.005), so once T2 is out the loop
    // moves T1's tap off 1.0 (the OPF and the base case hold every tap at its case value). T1's emergency rating (RATE_C)
    // is 1 MVA, so the screen on RATE_C fails on T1 and prints the flow it read.
    private static GridModel TwoTransformers() => new()
    {
        Name = "two-transformers", BaseMva = 100,
        Buses = new[] { new Bus(1, BusType.Slack, VminPu: 0.9, VmaxPu: 1.1), new Bus(2, BusType.Pq, Pd: 80, Qd: 30, VminPu: 0.9, VmaxPu: 1.1) },
        Generators = new[]
        {
            new Generator(1, 0, Qmin: -9999, Qmax: 9999, Pmin: 0, Pmax: 1000, Name: "G") { Cost = new GeneratorCost(GeneratorCostModel.Polynomial, 0, 0, new[] { 10.0, 0.0 }) },
        },
        Branches = new[]
        {
            new Branch(1, 2, 0.005, 0.1, Name: "T1", IsTransformer: true, RateCMva: 1),
            new Branch(1, 2, 0.005, 0.1, Name: "T2", IsTransformer: true),
        },
        Oltcs = new[] { new Oltc("T1", 2, TargetVpu: 0.95, DeadbandPu: 0.005) },
    };

    [Fact]
    public void Analysis_014_the_acscopf_screen_reads_branch_flows_at_the_taps_the_oltc_loop_settled()
    {
        GridModel model = TwoTransformers();
        AcOpfIpmResult baseCase = AcOpfInteriorPoint.Solve(model);
        Assert.True(baseCase.Converged, baseCase.Message);

        // The post-outage model the screen solves: each bus warm-started and each unit held at the base case, T2 out.
        var buses = new Bus[2];
        for (int i = 0; i < 2; i++) buses[i] = model.Buses[i] with { Vm = baseCase.Buses[i].VmPu, VaDeg = baseCase.Buses[i].VaDeg };
        var gens = new[] { model.Generators[0] with { Pg = baseCase.Generators[0].PgMw, Vg = baseCase.Buses[0].VmPu } };
        GridModel m = model.CopyWith(buses: buses, generators: gens, branches: new[] { model.Branches[0], model.Branches[1] with { InService = false } });
        var loop = (OltcLoopPowerFlow)ContingencyAnalysis.CreateStudySolver(m);
        PowerFlowResult pf = loop.Solve(m, ContingencyAnalysis.StudyOptions);
        Assert.True(pf.Converged);
        GridModel solved = loop.RegulatedModel!;
        Assert.NotEqual(1.0, solved.Branches[0].TapRatio); // the loop moved T1's tap

        Complex v1 = DetMath.FromPolar(pf.Vm[0], pf.VaDeg[0] * Math.PI / 180.0), v2 = DetMath.FromPolar(pf.Vm[1], pf.VaDeg[1] * Math.PI / 180.0);
        static double Worst(Branch b, Complex vf, Complex vt)
        {
            BranchStamp s = AdmittanceStamp.Branch(b.R, b.X, b.B, b.TapRatio, b.PhaseShiftDeg);
            return Math.Max((vf * Complex.Conjugate(s.Yff * vf + s.Yft * vt) * 100).Magnitude, (vt * Complex.Conjugate(s.Ytf * vf + s.Ytt * vt) * 100).Magnitude);
        }
        double regulated = Worst(solved.Branches[0], v1, v2), atCaseTap = Worst(model.Branches[0], v1, v2);
        Assert.True(Math.Abs(regulated - atCaseTap) > 1e-3, $"{regulated:R} vs {atCaseTap:R}");

        AcScopfScreen screen = AcScopf.Screen(model, baseCase, 1, PostFaultRating.RateC);
        Assert.False(screen.Passes);
        string reason = screen.Reason!;
        Assert.StartsWith("branch 0 (1-2) at ", reason, StringComparison.Ordinal);
        double read = double.Parse(reason["branch 0 (1-2) at ".Length..reason.IndexOf(" MVA", StringComparison.Ordinal)], CultureInfo.InvariantCulture);
        // Without the fix the screen stamped T1 at its case tap (1.0) and read atCaseTap.
        Assert.Equal(regulated, read);
    }

    // ---- #209 analysis-015: a RAS bus-outage state drops the devices on the removed bus, as the screen does -----------

    [Fact]
    public void Analysis_015_a_ras_bus_outage_state_drops_an_induction_machine_on_the_removed_bus()
    {
        // Bus 1 slack, bus 2 30 MW, bus 3 5 MW with an induction machine; bus 3 goes out. The screen's row (ANA-11) drops
        // the machine with the bus and solves. The RAS state kept it on a bus no longer in the model: its solve threw
        // (induction machine M3: bus 3 is not in the model), so the notConverged scheme fired on a state the screen
        // never had and shed load at bus 2.
        var m = new GridModel
        {
            Name = "ras-bus-device", BaseMva = 100,
            Buses = new[] { new Bus(1, BusType.Slack, BaseKv: 132), new Bus(2, BusType.Pq, Pd: 30, BaseKv: 132), new Bus(3, BusType.Pq, Pd: 5, BaseKv: 132) },
            Generators = new[] { new Generator(1, 30, Name: "GS") },
            Branches = new[] { new Branch(1, 2, 0.01, 0.1, Name: "L12"), new Branch(2, 3, 0.01, 0.1, Name: "L23") },
            InductionMachines = new[] { new InductionMachine(3, "M3", InductionPowerCode.Mechanical, 5, 10, 132, 0.01, 0.1, 3.0, 0.02, 0.1) },
        };
        const string json = """
            { "schema": "gridsim-ras/1", "schemes": [
              { "name": "UVLS", "arming": [ { "kind": "always" } ], "triggers": [ { "kind": "notConverged" } ],
                "actions": [ { "kind": "shedLoad", "bus": 2, "fraction": 0.3 } ] } ] }
            """;
        RasSet ras = RasFile.Parse(json).Resolve(m);
        RasScreenReport rep = ContingencyAnalysis.ScreenWithRas(m, new[] { new ElementOutage(OutageKind.Bus, 2) }, ras,
            ContingencyAnalysis.CreateStudySolver(m), ContingencyAnalysis.StudyOptions);
        Assert.True(rep.BaseCase.Converged);
        RasContingencyResult r = Assert.Single(rep.Results);
        Assert.True(r.PreRas.Converged);
        Assert.Contains("induction machine 'M3'", r.PreRas.Note ?? "", StringComparison.Ordinal);
        Assert.Empty(r.Actions);
        Assert.Empty(r.Levels);
        Assert.True(r.PostRas.Converged);
        Assert.NotEqual(RasStatus.NotConvergedAfterRas, r.Status);
    }

    // ---- #126 dynamics-010: a non-finite node voltage on the linear nodal path fails the run -------------------------

    [Fact]
    public void Dynamics_010_a_nodal_run_whose_voltage_goes_non_finite_stops_at_that_step()
    {
        // A current source into a 10 ohm resistor: 1 A (10 V) until t > 0.45 ms, then NaN. Without the fix the linear path
        // accepted the NaN voltage, recorded it and returned Completed.
        const double dt = 1e-4;
        var net = new NodalNetwork();
        int a = net.Node("A");
        net.Add(new NodalCurrentSource("J", a, t => t > 4.5e-4 ? double.NaN : 1.0));
        net.Add(NodalBranch.Resistor("R", a, NodalNetwork.Ground, 10.0));
        NodalResult res = NodalSolver.Run(net, dt, 1e-3, new[] { new NodalProbe("v:A", NodalProbeKind.NodeVoltage, "A") });
        Assert.Equal(NodalStatus.NonFinite, res.Status);
        Assert.True(res.FailedAtSeconds > 4.5e-4 && res.FailedAtSeconds < 5.5e-4, res.FailedAtSeconds.ToString("R", CultureInfo.InvariantCulture));
        Assert.Contains("not a finite number", res.StatusMessage, StringComparison.Ordinal);
        Assert.All(res.Series[0], x => Assert.True(double.IsFinite(x)));
        Assert.True(res.Stats.Steps < 10);
    }

    // ---- #83 io-001: the RAW writer's branch order lists only the branches the reader rebuilds -------------------------

    [Fact]
    public void Io_001_an_out_of_service_branch_is_not_in_the_raw_writer_branch_order()
    {
        // case9 with branch 2 (the 5-6 line) opened: the writer writes it with ST 0 and the reader skips it, so the read-back has
        // one branch fewer. BranchOrder used to list it, so InFileOrder held 9 branches against the read-back's 8.
        GridModel c9 = IeeeCases.Case9();
        GridModel m = c9.CopyWith(branches: c9.Branches.Select((b, k) => k == 2 ? b with { InService = false } : b).ToList());
        PsseWriteResult w = PsseRawWriter.Write(m);
        Assert.DoesNotContain(2, w.BranchOrder);
        GridModel back = PsseRawParser.Parse(w.Text, "c9-open");
        GridModel expected = PsseRawWriter.InFileOrder(m, w);
        Assert.Equal(back.Branches.Count, expected.Branches.Count);
        Assert.Equal(m.Branches.Count - 1, back.Branches.Count);
    }

    // ---- #276 numerics2-006: a short-circuit equivalent row sum is judged per boundary bus -----------------------------

    [Fact]
    public void Numerics2_006_a_machine_less_pocket_on_its_own_boundary_bus_gives_no_source_there()
    {
        // Kept 1 (slack), 2 and 3; behind boundary 2 an external machine at bus 4; behind boundary 3 a machine-less radial
        // pocket 5-6-7 with load. Bus 3's row sum of the reduced positive-sequence matrix is zero in exact arithmetic, but
        // the elimination of 7, 6 and 5 rounds; the machine at 4 made the flag global, so bus 3 got a fictitious 'SC:3'
        // source from that noise (or a 'not inductive' refusal) and a finite Thevenin impedance.
        var m = new GridModel
        {
            Name = "sc-pocket", BaseMva = 100,
            Buses = new[]
            {
                new Bus(1, BusType.Slack, BaseKv: 132), new Bus(2, BusType.Pq, Pd: 10, BaseKv: 132), new Bus(3, BusType.Pq, Pd: 10, BaseKv: 132),
                new Bus(4, BusType.Pv, BaseKv: 132), new Bus(5, BusType.Pq, Pd: 7, BaseKv: 132), new Bus(6, BusType.Pq, Pd: 3, BaseKv: 132),
                new Bus(7, BusType.Pq, Pd: 2, BaseKv: 132),
            },
            Generators = new[] { new Generator(1, 30, MBase: 100, Name: "G1"), new Generator(4, 20, MBase: 100, Name: "G4") },
            Branches = new[]
            {
                new Branch(1, 2, 0.011, 0.093), new Branch(1, 3, 0.013, 0.117), new Branch(2, 4, 0.007, 0.061),
                new Branch(3, 5, 0.017, 0.131), new Branch(5, 6, 0.023, 0.157), new Branch(6, 7, 0.031, 0.173),
            },
        };
        ShortCircuitEquivalentResult r = ShortCircuitEquivalent.Reduce(m, new[] { 1, 2, 3 });
        Assert.Equal(new[] { 2, 3 }, r.Network.BoundaryBusIds);
        Assert.DoesNotContain(r.Network.Model.Branches, b => b.Name == "SC:3");
        Assert.Contains(r.Network.Model.Branches, b => b.Name == "SC:2");
        SequenceTheveninImpedance t3 = r.Thevenin.Single(t => t.BusId == 3), t2 = r.Thevenin.Single(t => t.BusId == 2);
        Assert.True(double.IsPositiveInfinity(t3.Z1Pu.Real) && double.IsPositiveInfinity(t3.Z1Pu.Imaginary), t3.Z1Pu.ToString());
        Assert.True(double.IsFinite(t2.Z1Pu.Imaginary) && t2.Z1Pu.Imaginary > 0);
    }

    // ---- #432: B62 claims no exit 0 -> 1 that no file or flag can reach ----------------------------------------------

    [Fact]
    public void B62_claims_no_unreachable_refusal_exit()
    {
        // Its tap-ratio and UKF-variance refusals are library-only (every case loader refuses such a tap first; no verb
        // takes a UKF initial variance), so an exit 0 -> 1 on its verbs is not explained by it; 'now runs' (* -> 0) stays.
        Assert.Empty(BreakingChangeMap.Default.ExitClaims(new[] { "B62" }, 0, 1));
        Assert.Empty(BreakingChangeMap.Default.ExitClaims(new[] { "B62" }, 0, 2));
        Assert.Equal(new[] { "B62" }, BreakingChangeMap.Default.ExitClaims(new[] { "B62" }, 1, 0));
    }

    // ---- #312 io-024: a CGMES 3.0 SC document's machine sequence impedances are ohms ---------------------------------

    [Fact]
    public void Io_024_cgmes_3_0_machine_x2_r0_x0_are_read_as_ohms()
    {
        // The 2.4.15 SC document of the WP10 case (case9 at 345 kV, MBase 100: Zbase 1190.25 ohm) holds x2 = 0.2 and
        // x0 = 0.05 pu. The same document in the CIM100 namespace with the ohm values a 3.0 writer gives (x Zbase) must
        // read back to the same per unit; Apply used to take 238.05 ohm as 238.05 pu.
        GridModel m = GridSim.Tests.Rc5Wp10CgmesProfilesTests.Wp10Case();
        CgmesWriteResult w = CgmesWriter.Write(m);
        string sc = Assert.Single(CgmesExtraProfiles.Write(m, w, new CgmesExtraOptions(new[] { CgmesProfileKind.SC })).Files).Text;
        double zb = 345.0 * 345.0 / 100.0;
        Assert.All(m.Generators, g => Assert.True(g.MBase == 100.0 && m.Buses.Single(b => b.Id == g.Bus).BaseKv == 345.0));
        string Ohm(Match x) => x.Groups[1].Value + (double.Parse(x.Groups[2].Value, CultureInfo.InvariantCulture) * zb).ToString("R", CultureInfo.InvariantCulture) + "<";
        string sc30 = Regex.Replace(sc, @"(<cim:SynchronousMachine\.(?:x2|x0|r0)>)([^<]*)<", Ohm);
        Assert.NotEqual(sc, sc30);
        sc30 = sc30.Replace("http://iec.ch/TC57/2013/CIM-schema-cim16#", "http://iec.ch/TC57/CIM100#", StringComparison.Ordinal);
        Assert.Contains("http://iec.ch/TC57/CIM100#", sc30, StringComparison.Ordinal);
        CimBridgeResult b = CimGridModelBridge.Bridge(CimImporter.Parse(w.Text, CgmesWriter.ReadBackOptions), m.BaseMva, "back");
        GridModel got = CgmesShortCircuitProfile.Apply(b, new[] { w.Text, sc30 }).Model;
        foreach (Generator g in got.Generators)
        {
            Assert.Equal(0.2, g.NegativeSeqXPu, 1e-12);
            Assert.Equal(0.05, g.ZeroSequenceZPu!.Value.XPu, 1e-12);
        }
        // 2.4.15 is read in per unit, as before.
        Assert.All(CgmesShortCircuitProfile.Apply(b, new[] { w.Text, sc }).Model.Generators, g => Assert.Equal(0.2, g.NegativeSeqXPu));
    }

    // ---- #216 io-016: the CGMES node-breaker reader's transformers ------------------------------------------------------

    private static List<(CgmesProfileKind Kind, string Name, string Text)> RichDocs() =>
        CgmesSubstationExporter.Export(GridSim.Tests.Substations.CgmesProfilesTests.Rich()).Files.Select(f => (f.Kind, f.FileName, f.Text)).ToList();

    private static List<(CgmesProfileKind Kind, string Name, string Text)> Edit(List<(CgmesProfileKind Kind, string Name, string Text)> docs, string pattern, string replacement)
    {
        var edited = docs.Select(d => (d.Kind, d.Name, Text: Regex.Replace(d.Text, pattern, replacement))).ToList();
        Assert.NotEqual(docs.Select(d => d.Text), edited.Select(d => d.Text));   // the edit found its target
        return edited;
    }

    [Fact]
    public void Io_016_a_transformer_winding_takes_the_node_of_its_own_terminal_not_the_terminal_order()
    {
        // T1's terminals EQ.T1.1 (HV node A.t) and EQ.T1.2 (LV node A.lv) with their sequence numbers swapped: each
        // PowerTransformerEnd still names its own terminal. The reader used to put winding 1 on the first terminal in
        // sequence order, so T1 came out from A.lv to A.t.
        var docs = RichDocs();
        NbTransformer expected = CgmesSubstationReader.Read(docs).Model.Transformers.Single();
        Assert.Equal(("A.t", "A.lv"), (expected.NodeHv, expected.NodeLv));
        var swapped = Edit(docs, @"(IdentifiedObject\.name>EQ\.T1\.1<[\s\S]*?ACDCTerminal\.sequenceNumber>)1<", "${1}2<");
        swapped = Edit(swapped, @"(IdentifiedObject\.name>EQ\.T1\.2<[\s\S]*?ACDCTerminal\.sequenceNumber>)2<", "${1}1<");
        Assert.Equal(expected, CgmesSubstationReader.Read(swapped).Model.Transformers.Single());
    }

    [Fact]
    public void Io_016_a_ratio_tap_changer_off_neutral_with_no_increment_is_refused()
    {
        // T1's ratio changer sits at step 1 (SSH) over neutral 0; without its stepVoltageIncrement (as a tabular changer
        // reads) the ratio is unknown. It used to be left at 1.0 without a word.
        var docs = Edit(RichDocs(), @"<cim:RatioTapChanger\.stepVoltageIncrement>[^<]*</cim:RatioTapChanger\.stepVoltageIncrement>", "");
        var ex = Assert.Throws<InvalidDataException>(() => CgmesSubstationReader.Read(docs));
        Assert.Contains("is off its neutral step but gives no step increment", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Io_016_with_require_ssh_off_a_missing_ssh_value_is_noted()
    {
        // No SSH document: with RequireSsh false the load, machine, shunt and tap changers default as documented, each noted.
        var docs = RichDocs().Where(d => d.Kind != CgmesProfileKind.SSH).ToList();
        CgmesReadResult r = CgmesSubstationReader.Read(docs, new CgmesReadOptions(RequireSsh: false));
        Assert.Contains(r.Notes, n => n.StartsWith("load 'LD' has no SSH value", StringComparison.Ordinal));
        Assert.Contains(r.Notes, n => n.StartsWith("machine 'G1' has no SSH value", StringComparison.Ordinal));
    }
}
