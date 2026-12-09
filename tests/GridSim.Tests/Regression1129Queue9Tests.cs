using System.Numerics;
using GridSim.Core.Dynamics.Emt;
using GridSim.Core.Dynamics.Emt.Machines;
using GridSim.Core.Dynamics.Emt.Nodal;
using GridSim.Core.Dynamics.Models;
using GridSim.Core.Dynamics.Models.Adaptive;
using GridSim.Core.Dynamics.SmallSignal.Full;
using GridSim.Core.Dynamics.UserModels;
using GridSim.Core.Estimation;
using GridSim.Core.Harmonics.Planning;
using GridSim.Core.IO;
using GridSim.Core.IO.Json;
using GridSim.Core.IO.Ucte;
using GridSim.Core.Journal;
using GridSim.Core.Model;
using GridSim.Core.PowerFlow;
using GridSim.Core.Protection.Devices;
using GridSim.Core.Qsts;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// Bug job, code-only pass 9 (2026-11-29): the low-severity fixes of the ninth pass.
/// </summary>
public sealed class Regression1129Queue9Tests
{
    // ---- EMT t = 0 samples (dynamics-012 #128, dynamics-013 #129, dynamics-007 #96) --------------------------------------

    private static (NodalNetwork Net, SynchronousInitialState Init) LoadedMachine(Complex vT, Complex iOut)
    {
        var p = new SubtransientMachine.Parameters(InertiaSeconds: 3.5, DampingPu: 0, Xd: 1.8, Xdp: .3, Xdpp: .2, Xq: 1.7, Xqp: .5, Xqpp: .2,
            Tdop: 6, Tdopp: .04, Tqop: .5, Tqopp: .05, ExternalReactance: .1, InfiniteBusVoltagePu: 1, Saturation: null, LeakageReactance: .15);
        var net = new NodalNetwork();
        int[] nodes = [net.Node("a"), net.Node("b"), net.Node("c")];
        var m = net.Add(new SynchronousMachineEmt("G", nodes[0], nodes[1], nodes[2], -1, new(p, 100, 13.8, 50, .003)));
        SynchronousInitialState init = m.InitialiseFromPhasors(vT, iOut);
        double peak = 13800 * Math.Sqrt(2.0 / 3), ang = vT.Phase, mag = vT.Magnitude;
        for (int k = 0; k < 3; k++)
        {
            int ph = k;
            net.Add(new NodalVoltageSource("V" + k, nodes[k], 0, t => mag * peak * Math.Cos(2 * Math.PI * 50 * t + ang - ph * 2 * Math.PI / 3)));
        }
        return (net, init);
    }

    /// <summary>dynamics-012 (#128): the t = 0 sample of torque, field current, power and terminal voltage is the state the machine
    /// was initialised to (it read 0, the zeros the run reset put in the probe workspace), on every run of the network.</summary>
    [Fact]
    public void Dynamics012_the_t0_machine_probes_read_the_initial_state_not_zero()
    {
        Complex vT = Complex.FromPolarCoordinates(1.02, 0.1), iOut = new(0.8, -0.25);
        (NodalNetwork net, SynchronousInitialState init) = LoadedMachine(vT, iOut);
        NodalProbe[] probes =
        [
            new("torque", NodalProbeKind.ElementState, "G", 2), new("field", NodalProbeKind.ElementState, "G", 3),
            new("power", NodalProbeKind.ElementState, "G", 6), new("voltage", NodalProbeKind.ElementState, "G", 7),
        ];
        double pOut = (vT * Complex.Conjugate(iOut)).Real;
        for (int run = 0; run < 2; run++)
        {
            NodalResult r = NodalSolver.Run(net, 1e-5, 1e-4, probes);
            Assert.Equal(NodalStatus.Completed, r.Status);
            Assert.True(init.MechanicalTorquePu > 0.5);
            Assert.True(Math.Abs(r.Series[0][0] - init.MechanicalTorquePu) < 1e-9, $"torque at t = 0: {r.Series[0][0]:R} vs {init.MechanicalTorquePu:R}");
            Assert.True(Math.Abs(r.Series[1][0] - init.FieldCurrentPu) < 1e-9, $"field current at t = 0: {r.Series[1][0]:R} vs {init.FieldCurrentPu:R}");
            Assert.True(Math.Abs(r.Series[2][0] - pOut) < 1e-9, $"power at t = 0: {r.Series[2][0]:R} vs {pOut:R}");
            Assert.True(Math.Abs(r.Series[3][0] - vT.Magnitude) < 1e-9, $"voltage at t = 0: {r.Series[3][0]:R} vs {vT.Magnitude:R}");
        }
    }

    /// <summary>dynamics-013 (#129): the rotor-angle channel is the load angle the machines table reports: exactly
    /// <c>LoadAngleRad</c> at t = 0 (it was the d-axis angle in the synchronous frame, off by the terminal-voltage phase and 90 degrees).</summary>
    [Fact]
    public void Dynamics013_the_rotor_angle_channel_starts_at_the_reported_load_angle()
    {
        Complex vT = Complex.FromPolarCoordinates(1.0, -Math.PI / 2), iOut = Complex.FromPolarCoordinates(0.9, -Math.PI / 2 - 0.3);
        (NodalNetwork net, SynchronousInitialState init) = LoadedMachine(vT, iOut);
        NodalResult r = NodalSolver.Run(net, 1e-5, 1e-3, [new NodalProbe("delta", NodalProbeKind.ElementState, "G", 1)]);
        Assert.Equal(NodalStatus.Completed, r.Status);
        Assert.True(init.LoadAngleRad > 0.1);
        Assert.Equal(BitConverter.DoubleToInt64Bits(init.LoadAngleRad), BitConverter.DoubleToInt64Bits(r.Series[0][0]));
        // the machine is at its steady state on a matching source: the angle stays at the load angle
        Assert.True(Math.Abs(r.Series[0][^1] - init.LoadAngleRad) < 1e-3, $"end {r.Series[0][^1]:R} vs {init.LoadAngleRad:R}");
    }

    /// <summary>dynamics-007 (#96): the t = 0 sample of a source bus is the source's EMF at t = 0 (it read 0 V); a bus that is not a
    /// source still starts from rest.</summary>
    [Fact]
    public void Dynamics007_a_source_bus_t0_sample_is_its_emf()
    {
        static ThreePhaseNetwork Net() => new(
            BusCount: 2,
            Sources: new[] { new ThreePhaseSource(0, 1.0, 50.0) },
            Branches: new[] { new ThreePhaseBranch(0, 1, 1.0, 1e-3, 0.2, 0.3e-3) },
            Shunts: new[] { new ThreePhaseShunt(1, G: 0.1) },
            Faults: Array.Empty<ThreePhaseFault>());
        (_, double[][] src) = new ThreePhaseEmtEngine(Net(), 20e-6, 50.0).Simulate(0.001, probeBus: 0);
        Assert.Equal(1.0, src[0][0], 12);
        Assert.Equal(-0.5, src[0][1], 12);
        Assert.Equal(-0.5, src[0][2], 12);
        (_, double[][] far) = new ThreePhaseEmtEngine(Net(), 20e-6, 50.0).Simulate(0.001, probeBus: 1);
        Assert.Equal(new[] { 0.0, 0.0, 0.0 }, far[0]);
    }

    // ---- adaptive kernel step statistics (dynamics-022 #184) ------------------------------------------------------------

    private sealed class SmibNet : IRmsNetwork
    {
        public int Machines => 1;
        public int Converters => 0;
        public (Complex[] MachineCurrents, Complex[] ConverterVoltages) Solve(Complex[] emf, Complex[] converterCurrents) =>
            ([(emf[0] - 1.0) * new Complex(0.0, -2.0)], []);
    }

    private sealed class FaultNet : IRmsNetwork
    {
        public int Machines => 1;
        public int Converters => 0;
        public (Complex[] MachineCurrents, Complex[] ConverterVoltages) Solve(Complex[] emf, Complex[] converterCurrents) => ([Complex.Zero], []);
    }

    private sealed class OverloadAmps(IRmsNetwork overload) : IRelayCurrentSource
    {
        public void PrimaryCurrentsA(IRmsNetwork network, Complex[] emf, double[] amps) => amps[0] = ReferenceEquals(network, overload) ? 1200.0 : 0.0;
    }

    /// <summary>dynamics-022 (#184): a step cut short by a relay event inside it is counted in the step statistics at the length
    /// it advanced the state (first event time - start), not at its full trial size, so MinStepSeconds and MaxStepSeconds are
    /// those of the steps between the recorded samples.</summary>
    [Fact]
    public void Dynamics022_the_step_statistics_describe_the_steps_actually_taken()
    {
        var fault = new FaultNet();
        var relay = new PlacedDevice("R1", DeviceType.Relay, "51", new DeviceLocation(0, 1, 2, "from"), 1.0, 1.0, 0.0, 0.0,
            [new ShotSetting("iec-si", 400.0, 0.1, 0.0)], null, [], null, null);
        var p = new AdaptiveSwingProblem
        {
            H = [5.0], D = [0.0], Pm = [1.2], Eqpp = [1.2], Edpp = [0.0], Delta0 = [Math.Asin(0.5)], F0 = 50.0, DurationSeconds = 2.0,
            Topology = new StageListTopology(new SmibNet(), [(0.1234, fault, "overload"), (2.0, fault, "end")], 1, _ => new SmibNet()),
            Options = new AdaptiveOptions(RelativeTolerance: 1e-10, AbsoluteTolerance: 1e-12, MaxStepSeconds: 0.05, EventTimeToleranceSeconds: 1e-6),
            Relays = new RelayInLoop([relay], new CurveLibrary(), 1e-6), CurrentSource = new OverloadAmps(fault),
        };
        AdaptiveSwingResult r = AdaptiveSwingKernel.Run(p);
        Assert.True(Assert.Single(r.Relays).Tripped);
        var steps = new List<double>();
        for (int i = 1; i < r.TimeSeconds.Count; i++) if (r.TimeSeconds[i] > r.TimeSeconds[i - 1]) steps.Add(r.TimeSeconds[i] - r.TimeSeconds[i - 1]);
        Assert.True(Math.Abs(r.MinStepSeconds - steps.Min()) <= 1e-12, $"min step {r.MinStepSeconds:R} vs shortest step taken {steps.Min():R}");
        Assert.True(Math.Abs(r.MaxStepSeconds - steps.Max()) <= 1e-12, $"max step {r.MaxStepSeconds:R} vs longest step taken {steps.Max():R}");
    }

    /// <summary>dynamics2-002 (#247): with the load limiter on and Vmax above 1, a fuel stroke above 1 pu is refused at the start
    /// (the limiter's 1 pu ceiling cut it from the first step); a stroke at or below 1 starts as before.</summary>
    [Fact]
    public void Dynamics2_002_a_ggov1_stroke_above_the_load_limiter_ceiling_is_refused()
    {
        static Ggov1 Gov() => new(1, 0, 0.04, 1.0, 0.05, -0.05, 10.0, 2.0, 0.0, 1.0,
            1.2, 0.15, 0.5, 1.5, 0.2, 0.1, 0.0, 0.0, 3.0, 2.0, 0.67, 2.0, 0.0, 1.0, -1.0, 0.0, 0.1, 0.0, 0.1, 0.0, 0.0, 4.0, 5.0, 99.0, -99.0);
        var ex = Assert.Throws<ArgumentOutOfRangeException>(() => Gov().Initialize(1.3));   // fsr0 = 1.3 / 1.5 + 0.2 = 1.067
        Assert.Contains("capped at 1 pu fuel", ex.Message, StringComparison.Ordinal);
        Ggov1 ok = Gov();
        ok.Initialize(0.6);
        Assert.Equal(0.6 / 1.5 + 0.2, ok.GovernorOutput, 15);
    }

    /// <summary>dynamics2-008 (#261): the RMS machine path refuses a reversed reactance order and a non-finite damping or inertia
    /// by generator, as the SMIB model does (they ran: an unphysical machine, NaN speeds, a frozen rotor); ordered data runs.</summary>
    [Fact]
    public void Dynamics2_008_the_rms_machine_path_refuses_a_reversed_reactance_order_and_non_finite_h_or_damping()
    {
        GridModel model = IeeeCases.Case9();
        PowerFlowResult pf = new NewtonRaphsonPowerFlow().Solve(model);
        Assert.True(pf.Converged);
        List<SubtransientInit.MachineData> Data(Func<int, SubtransientInit.MachineData, SubtransientInit.MachineData> edit) =>
            model.Generators.Select((g, k) => edit(k, new SubtransientInit.MachineData(H: g.H, Damping: 0.0, Xd: 1.0, Xdp: 0.30, Xdpp: 0.22,
                Xq: 0.65, Xqp: 0.40, Xqpp: 0.22, Tdop: 8.0, Tdopp: 0.03, Tqop: 0.40, Tqopp: 0.05))).ToList();
        SubtransientInit.Prepared ok = SubtransientInit.FromSolvedCase(model, pf, Data((k, d) => d), 7);
        Assert.Equal(3, ok.Machines.Count);
        foreach (Func<int, SubtransientInit.MachineData, SubtransientInit.MachineData> bad in new Func<int, SubtransientInit.MachineData, SubtransientInit.MachineData>[]
        {
            (k, d) => k == 1 ? d with { Xd = 0.25 } : d,        // Xd < X'd
            (k, d) => k == 1 ? d with { Xdp = 0.20 } : d,       // X'd < X''d
            (k, d) => k == 1 ? d with { Xqp = 0.70 } : d,       // X'q > Xq
        })
        {
            var ex = Assert.Throws<ArgumentException>(() => SubtransientInit.FromSolvedCase(model, pf, Data(bad), 7));
            Assert.Contains("ordered Xd >= X'd >= X''d and Xq >= X'q >= X''q", ex.Message, StringComparison.Ordinal);
            Assert.Contains("Generator 1 at bus", ex.Message, StringComparison.Ordinal);
        }
        var nan = Assert.Throws<ArgumentException>(() => SubtransientInit.FromSolvedCase(model, pf, Data((k, d) => k == 2 ? d with { Damping = double.NaN } : d), 7));
        Assert.Contains("must be finite", nan.Message, StringComparison.Ordinal);
        var inf = Assert.Throws<ArgumentException>(() => SubtransientInit.FromSolvedCase(model, pf, Data((k, d) => k == 0 ? d with { H = double.PositiveInfinity } : d), 7));
        Assert.Contains("must be finite", inf.Message, StringComparison.Ordinal);
    }

    /// <summary>dynamics3-002 (#318): a machine spec for a generator the full-model assembly holds as an admittance (here H = 0)
    /// lists its controllers as not linearised and says so in a note (the spec was silently unused and the model reported every
    /// controller linearised).</summary>
    [Fact]
    public void Dynamics3_002_a_spec_for_a_held_unit_lists_its_controllers_as_not_linearised()
    {
        GridModel c9 = IeeeCases.Case9();
        GridModel model = c9.CopyWith(generators: c9.Generators.Select((g, k) => k == 2 ? g with { H = 0.0 } : g).ToArray());
        PowerFlowResult pf = new NewtonRaphsonPowerFlow().Solve(model);
        Assert.True(pf.Converged);
        var spec = new FullMachineSpec(2, FullMachineModel.FluxDecay, Xdp: 0.3, Xd: 1.6, Xq: 1.5, Tdop: 5.0, Exciter: R412Fixtures.Sexs(50.0, 0.05));
        FullSmallSignalModel fm = FullModelAssembler.Assemble(model, pf, new[] { spec });
        Assert.False(fm.AllControllersLinearised);
        NotLinearisedController nl = Assert.Single(fm.NotLinearised);
        Assert.Equal(2, nl.GeneratorIndex);
        Assert.EndsWith("(exciter)", nl.Controller, StringComparison.Ordinal);
        Assert.Contains("held at its solved injection", nl.Reason, StringComparison.Ordinal);
        Assert.Contains(fm.Notes, n => n.Contains("generator 2 has a machine spec but is held", StringComparison.Ordinal));
    }

    // An exciter (the role's ports and initialisation, as SEXS) whose output is a fixed delay, which is not linearisable.
    private const string DelayExciterDoc = """
    {
      "format": "gridsim-model/1", "id": "DLYX", "title": "delayed exciter", "role": "exciter", "source": "test fixture",
      "parameters": [ { "name": "K", "unit": "pu", "value": 1.0, "min": 0, "minExclusive": true, "description": "gain" } ],
      "ports": {
        "inputs": [ { "name": "verr", "unit": "pu" }, { "name": "speed", "unit": "pu" } ],
        "outputs": [ { "name": "efd", "unit": "pu", "from": "d" } ]
      },
      "blocks": [ { "id": "d", "type": "delay", "inputs": ["verr"], "params": { "steps": 3 } } ],
      "initialisation": {
        "inputs": [ { "name": "efd0", "unit": "pu" } ],
        "equilibriumError": "verr0",
        "steps": [
          { "id": "verr0", "type": "div", "inputs": ["efd0"], "params": { "d": "@K" } },
          { "action": "initialise", "block": "d", "values": ["efd0"] }
        ]
      }
    }
    """;

    /// <summary>dynamics3-003 (#319): a stabiliser whose exciter is not linearised is listed as not linearised and is not among the
    /// blocks used (it was listed among them, with its notes, and then left out of A).</summary>
    [Fact]
    public void Dynamics3_003_a_stabiliser_without_a_linearised_exciter_is_listed_not_linearised_and_not_used()
    {
        (GridModel model, PowerFlowResult pf) = R412Fixtures.Smib(80.0, 1.0, 0.3, 1.0, 3.5);
        UserModel pssModel = UserModelLibrary.Load("PSS1A");
        var specs = new List<FullMachineSpec>
        {
            new(0, FullMachineModel.Classical, Xdp: R412Fixtures.XInf, InfiniteBus: true),
            new(1, FullMachineModel.FluxDecay, Xdp: 0.3, Xd: 1.6, Xq: 1.5, Tdop: 5.0,
                Exciter: UserModel.FromDocument(R412Fixtures.Doc(DelayExciterDoc)), Stabiliser: pssModel),
        };
        FullSmallSignalModel fm = FullModelAssembler.Assemble(model, pf, specs);
        Assert.Contains(fm.NotLinearised, n => n.Controller == "DLYX (exciter)");
        Assert.Contains(fm.NotLinearised, n => n.Controller == pssModel.Id + " (stabiliser)" && n.Reason.Contains("its exciter is not linearised", StringComparison.Ordinal));
        Assert.DoesNotContain(fm.Blocks, b => b.Block.ModelId == pssModel.Id);
        Assert.DoesNotContain(fm.States, st => st.Category == FullStateCategory.Stabiliser);
    }

    /// <summary>numerics-011 (#207): the measured-injection prior keeps every island's slack bus as a source with its own units;
    /// the second island's slack was rebuilt as a PQ bus, so that island had no angle reference and the prior did not solve.</summary>
    [Fact]
    public void Numerics011_the_measured_injection_prior_keeps_a_slack_per_island()
    {
        var model = new GridModel
        {
            Name = "two-islands",
            BaseMva = 100,
            Buses = new[]
            {
                new Bus(1, BusType.Slack, BaseKv: 132, Name: "a-grid"), new Bus(2, BusType.Pq, Pd: 50, Qd: 20, BaseKv: 132, Name: "a-town"),
                new Bus(3, BusType.Slack, BaseKv: 132, Name: "b-grid"), new Bus(4, BusType.Pq, Pd: 30, Qd: 10, BaseKv: 132, Name: "b-town"),
            },
            Generators = new[] { new Generator(1, Pg: 0, Vg: 1.0, Name: "a-slack"), new Generator(3, Pg: 0, Vg: 1.01, Name: "b-slack") },
            Branches = new[] { new Branch(1, 2, 0.01, 0.1, 0.02, Name: "a-feeder"), new Branch(3, 4, 0.01, 0.1, 0.02, Name: "b-feeder") },
        };
        var set = new MeasurementSet
        {
            Case = "two-islands",
            BaseMva = 100,
            Measurements = new[]
            {
                new Measurement(MeasurementKind.PInjMw, -50.0, 1.0, Bus: 2), new Measurement(MeasurementKind.QInjMvar, -20.0, 1.0, Bus: 2),
                new Measurement(MeasurementKind.PInjMw, -30.0, 1.0, Bus: 4), new Measurement(MeasurementKind.QInjMvar, -10.0, 1.0, Bus: 4),
            },
        };
        PowerFlowResult prior = MeasuredInjectionPrior.Solve(model, set, new NewtonRaphsonPowerFlow());
        Assert.True(prior.Converged, prior.Status.ToString());
        Assert.Equal(1.01, prior.Vm[2], 12);   // bus 3 holds its own slack set point
    }

    /// <summary>protection-028 (#265): a resonance on an unequally spaced order grid is refined by the vertex of the parabola through
    /// the three points (the equal-spacing formula scaled by the forward step gave order 2 for a peak at 2.5); an equally spaced grid
    /// gives the same vertex as before, and orders that do not ascend are refused.</summary>
    [Fact]
    public void Protection028_the_resonance_vertex_on_an_unequal_grid_is_the_parabola_vertex()
    {
        static Complex[] Z(double[] x, Func<double, double> f) => x.Select(v => new Complex(f(v), 0.0)).ToArray();
        double[] unequal = [1.0, 2.0, 4.0];
        (IReadOnlyList<double> peaks, _) = FilterDesign.ExtremaOrders(unequal, Z(unequal, x => 10.0 - (x - 2.5) * (x - 2.5)));
        Assert.Equal(2.5, Assert.Single(peaks), 12);
        double[] equal = [1.0, 2.0, 3.0];
        (_, IReadOnlyList<double> valleys) = FilterDesign.ExtremaOrders(equal, Z(equal, x => 1.0 + (x - 2.25) * (x - 2.25)));
        Assert.Equal(2.25, Assert.Single(valleys), 12);
        Assert.Throws<ArgumentException>(() => FilterDesign.ExtremaOrders(new[] { 1.0, 3.0, 2.0 }, Z(new[] { 1.0, 3.0, 2.0 }, x => x)));
    }

    /// <summary>io-012 (#189): the JSON v1 and v2 case writers say that an OLTC's impedance correction table is not written (it
    /// was dropped without a word, so the written case's tap loop solved with a fixed R/X).</summary>
    [Fact]
    public void Io012_the_case_writers_note_an_oltc_impedance_correction_table_they_cannot_hold()
    {
        var table = new TapImpedanceCorrection(0.005, 0.1, 1.0, new[] { new ImpedanceCorrectionPoint(0.9, 1.1, 0.0), new ImpedanceCorrectionPoint(1.1, 0.9, 0.0) });
        var model = new GridModel
        {
            Name = "oltc-table", BaseMva = 100,
            Buses = new[] { new Bus(1, BusType.Slack, BaseKv: 132, Name: "hv"), new Bus(2, BusType.Pq, Pd: 80, Qd: 30, BaseKv: 33, Name: "lv") },
            Generators = new[] { new Generator(1, 0, Vg: 1.0, Name: "G") },
            Branches = new[] { new Branch(1, 2, 0.005, 0.1, Name: "T1", IsTransformer: true) },
            Oltcs = new[] { new Oltc("T1", 2, TargetVpu: 1.0) { ImpedanceCorrection = table } },
        };
        string dir = TestTemp.Under("gridsim-q9-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            IReadOnlyList<string> v1 = JsonCaseWriter.WriteDirectory(model, Path.Combine(dir, "v1"));
            Assert.Contains(v1, n => n.Contains("1 OLTC(s) carry an impedance correction table, which JSON v1 cannot hold", StringComparison.Ordinal));
            V2CaseWriteResult v2 = V2CaseWriter.Write(model, Path.Combine(dir, "case.manifest.json"));
            Assert.Contains(v2.Notes, n => n.Contains("1 OLTC(s) carry an impedance correction table, which JSON v2 cannot hold", StringComparison.Ordinal));
        }
        finally
        {
            try { Directory.Delete(dir, true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>io-004 (#116): the UCTE writer counts a line's neutral reactance and a transformer's length in its "cannot hold"
    /// note (they were dropped without a word).</summary>
    [Fact]
    public void Io004_the_ucte_writer_notes_neutral_reactances_and_transformer_lengths()
    {
        GridModel m = S10TestSupport.LoadMatpower("lib/case14.m").Model;
        m = m.CopyWith(buses: m.Buses.Select(b => b with { BaseKv = b.Id <= 5 ? 220.0 : 110.0 }).ToList());
        static bool BranchNote(string n) => n.Contains("branch(es) carry sequence data", StringComparison.Ordinal);
        // case14 has no source node codes, so the writer needs the country it synthesises them for.
        var gb = new UcteWriteOptions { Country = "GB" };
        Assert.DoesNotContain(UcteWriter.Write(m, gb).Notes, BranchNote);
        int line = m.Branches.ToList().FindIndex(b => !b.IsTransformer), xf = m.Branches.ToList().FindIndex(b => b.IsTransformer);
        Assert.True(line >= 0 && xf >= 0);
        Branch[] edited = m.Branches.ToArray();
        edited[line] = edited[line] with { FromNeutralXPu = 0.1 };
        edited[xf] = edited[xf] with { LengthKm = 2.0 };
        string note = Assert.Single(UcteWriter.Write(m.CopyWith(branches: edited), gb).Notes, BranchNote);
        Assert.StartsWith("2 branch(es)", note, StringComparison.Ordinal);
    }

    /// <summary>corerest-006 (#102): a change from a non-finite recorded value is not "from 0", and a change between the signed
    /// zeros carries the ratio -1 (it carried none, so a sign-flip transform claim could not explain it).</summary>
    [Fact]
    public void Corerest006_non_finite_and_signed_zero_changes_are_told_apart()
    {
        static FieldDifference One(string a, string b)
        {
            FileComparison c = ResultCompare.Compare("r.json", System.Text.Encoding.UTF8.GetBytes(a), System.Text.Encoding.UTF8.GetBytes(b), "pf",
                s => s, s => s, VolatileFields.Default);
            return Assert.Single(c.Fields);
        }
        FieldDifference nan = One("""{"summary":{"x":"NaN"}}""", """{"summary":{"x":1.5}}""");
        Assert.True(nan.FromNonFinite);
        Assert.False(nan.FromZero);
        Assert.Null(nan.MinRatio);
        FieldDifference zero = One("""{"summary":{"x":-0.0}}""", """{"summary":{"x":0.0}}""");
        Assert.False(zero.FromZero);
        Assert.Equal(-1.0, zero.MinRatio);
        Assert.Equal(-1.0, zero.MaxRatio);
        FieldDifference fromZero = One("""{"summary":{"x":0.0}}""", """{"summary":{"x":2.0}}""");
        Assert.True(fromZero.FromZero);
        Assert.False(fromZero.FromNonFinite);
    }

    /// <summary>corerest-007 (#103): merging two acceptances of one job keeps the finite size when one was NaN (Math.Max made it
    /// NaN, so no later finite movement was within it) and keeps both transitions when they differ (they merged to null, which
    /// no later run matched).</summary>
    [Fact]
    public void Corerest007_accept_merges_keep_a_finite_size_and_both_transitions()
    {
        var file = new AcceptFile();
        file.Add(new AcceptRecord("B1", 3, "2026-11-29T00:00:00Z", "pf", "2.1.100", "2.1.176", new[]
        {
            new AcceptedField("r.json", "$.summary.x", "number", double.NaN, double.NaN, 1, null),
            new AcceptedField("r.json", "$.summary.s", "string", null, null, 1, "a->b"),
        }));
        file.Add(new AcceptRecord("B1", 3, "2026-11-29T00:00:00Z", "pf", "2.1.100", "2.1.176", new[]
        {
            new AcceptedField("r.json", "$.summary.x", "number", 0.5, 0.125, 1, null),
            new AcceptedField("r.json", "$.summary.s", "string", null, null, 1, "a->c"),
        }));
        AcceptRecord merged = Assert.Single(file.Records);
        AcceptedField x = merged.Fields.Single(f => f.Field == "$.summary.x");
        Assert.Equal(0.5, x.MaxAbs);
        Assert.Equal(0.125, x.MaxRel);
        AcceptedField str = merged.Fields.Single(f => f.Field == "$.summary.s");
        Assert.Equal("a->b\na->c", str.Transition);
        Assert.Equal("a->b or a->c", str.Describe());
    }

    /// <summary>protection-014 (#190): a steady-mode QSTS study refuses line drop compensation in the OLTC default timing, as it
    /// refuses it in a per-transformer setting (the steady solve applies none, so it was ignored without a word).</summary>
    [Fact]
    public void Protection014_steady_qsts_refuses_ldc_in_the_oltc_default()
    {
        GridModel m = IeeeCases.Case9();
        const string Message = "oltc default: line drop compensation needs the timed mode.";
        var ex = Assert.Throws<InvalidDataException>(() => new QstsStudy
        {
            StepSeconds = 1, Steps = 1, Mode = QstsControlMode.Steady, OltcDefault = new OltcTiming(LdcRPu: 0.02, LdcXPu: 0.05),
        }.Validate(m));
        Assert.Contains(Message, ex.Message, StringComparison.Ordinal);
        Exception? plain = Record.Exception(() => new QstsStudy { StepSeconds = 1, Steps = 1, Mode = QstsControlMode.Steady }.Validate(m));
        Assert.True(plain is null || !plain.Message.Contains(Message, StringComparison.Ordinal));
    }

    /// <summary>numerics2-002 (#257): the slip search reaches |s| = 1, so a high-rotor-resistance machine whose schedule needs a slip
    /// between 0.537 and 1 is solved (the doubling stopped at 0.536870912 and it was refused as "the motor would stall").</summary>
    [Fact]
    public void Numerics2_002_the_slip_search_reaches_slip_one()
    {
        var m = new InductionMachine(1, "M", InductionPowerCode.Electrical, 0.0, 10.0, 0.0, 0.01, 0.1, 3.0, 1.0, 0.1);
        InductionMachineSlipPoint at = InductionMachines.AtSlip(m, 1.0, 0.8);
        InductionMachineResult r = InductionMachines.Solve(m with { ScheduledMw = at.PPu * m.MBase }, 1.0, 0.0);
        Assert.True(Math.Abs(r.Slip - 0.8) < 1e-6, $"slip {r.Slip:R}");
    }

    /// <summary>corerest-017 (#169): GridModel.Validate reports a non-finite ZIP coefficient, a negative tap ratio and a NaN rating
    /// as errors (they reached the solve: NaN voltages, an exception deep in the admittance stamp, a branch never overloaded).</summary>
    [Fact]
    public void Corerest017_validate_reports_nan_zip_negative_tap_and_nan_rating()
    {
        GridModel c9 = IeeeCases.Case9();
        Assert.DoesNotContain(c9.Validate(), d => d.Severity == ValidationSeverity.Error);
        GridModel zip = c9.CopyWith(buses: c9.Buses.Select((b, k) => k == 4 ? b with { Zip = new ZipLoad(Ap: double.NaN, Cp: 1.0) } : b).ToArray());
        Assert.Contains(zip.Validate(), d => d.Severity == ValidationSeverity.Error && d.Message.Contains("ZIP Ap is not a finite number", StringComparison.Ordinal));
        GridModel tap = c9.CopyWith(branches: c9.Branches.Select((b, k) => k == 0 ? b with { TapRatio = -1.0 } : b).ToArray());
        Assert.Contains(tap.Validate(), d => d.Severity == ValidationSeverity.Error && d.Message.Contains("TapRatio -1 is negative", StringComparison.Ordinal));
        GridModel rate = c9.CopyWith(branches: c9.Branches.Select((b, k) => k == 1 ? b with { RateAMva = double.NaN } : b).ToArray());
        Assert.Contains(rate.Validate(), d => d.Severity == ValidationSeverity.Error && d.Message.Contains("RateA is NaN", StringComparison.Ordinal));
    }

    /// <summary>leftovers-005 (#352): the constrained and feasible methods refuse a distrusted 'virtual-zero-injection' (their rows
    /// are hard equalities whose sigma is never read, so the run recorded a demotion that changed nothing).</summary>
    [Theory]
    [InlineData(EstimationMethod.Constrained)]
    [InlineData(EstimationMethod.Feasible)]
    public void Leftovers005_constrained_methods_refuse_distrusting_the_zero_injection_constraints(EstimationMethod method)
    {
        GridModel model = IeeeCases.Case14();
        PowerFlowResult truth = new NewtonRaphsonPowerFlow().Solve(model);
        MeasurementSet set = SyntheticMeasurements.Sample(model, truth, new SyntheticMeasurementOptions { NoiseScale = 0 });
        var options = new EstimationOptions { Method = method, DistrustedSources = new DistrustedSources(new[] { "virtual-zero-injection" }) };
        var ex = Assert.Throws<ArgumentException>(() => new WlsStateEstimator().Estimate(model, set, options));
        Assert.Contains("hard equalities", ex.Message, StringComparison.Ordinal);
    }
}
