using System.Numerics;
using GridSim.Core.Model;
using GridSim.Core.PowerFlow;
using Microsoft.Extensions.Configuration;
using Xunit;
using Analysis = GridSim.Core.Analysis;
using Assets = GridSim.Core.Assets;
using CaseEditing = GridSim.Core.IO.Json.CaseEditing;
using Cim = GridSim.Core.IO.Cim;
using Emt = GridSim.Core.Dynamics.Emt;
using Estimation = GridSim.Core.Estimation;
using Impedance = GridSim.Core.Dynamics.Impedance;
using Sched = GridSim.Core.Scheduling;

namespace GridSim.Tests;

/// <summary>
/// defect sweep, batch 13a (2026-12-06): 's first-pass findings #305-#344 (tracker #467-#506) in estimation, EMT,
/// harmonics, the web session services, the editor's committer, the reconnect supervisor, numerics and the CIM / CGMES
/// bridge. Each test names its tracker id. Valid ordinary inputs give what they gave; these are the inputs that used to be
/// accepted as something else, lose data, or report a wrong or falsely reassuring value.
/// </summary>
public sealed class RegressionBatch13aTests
{
    // ------------------------------------------------------------------------------------------------ EMT (#468)

    private const double EmtDt = 1e-4;

    private static Emt.EmtNetwork TheveninNet(double emf) => new(1, new List<Emt.EmtElement>
    {
        new Emt.VoltageSource(1, 0, 1.0, _ => emf),
        new Emt.ShuntElement(2, 0, G: 1.0),
    });

    private static Emt.EmtCase EmtCaseOf(Emt.EmtNetwork net) =>
        new(net, EmtDt, 3 * EmtDt, new[] { new Emt.EmtProbe("v0", Emt.EmtProbeKind.NodeVoltage, 0) }, Array.Empty<Emt.EmtEvent>());

    [Fact]
    public void Bug468_a_case_whose_source_waveform_differs_is_refused()
    {
        var engine = new Emt.EmtEngine(TheveninNet(1.0), EmtDt);
        var ex = Assert.Throws<ArgumentException>(() => engine.Simulate(EmtCaseOf(TheveninNet(2.0))));
        Assert.Contains("not the network this engine was built from", ex.Message, StringComparison.Ordinal);
        Assert.Contains("source 1", ex.Message, StringComparison.Ordinal);

        // A separately built network whose source gives the same values is still the same network (R077).
        Emt.EmtResult rebuilt = new Emt.EmtEngine(TheveninNet(1.0), EmtDt).Simulate(EmtCaseOf(TheveninNet(1.0)));
        Assert.Equal(0.5, rebuilt.Points[^1].Probe[0], 12);
    }

    // ------------------------------------------------------------------------------------------------ harmonics (#469)

    [Fact]
    public void Bug469_a_non_finite_measured_harmonic_voltage_is_refused()
    {
        GridModel model = GridSim.Core.IO.IeeeCases.Case9();
        int source = model.Buses[4].Id;
        var meas = model.Buses.Select(b => new GridSim.Core.Harmonics.HarmonicVoltageMeasurement(b.Id, new Complex(0.01, 0.0), 1e-4)).ToList();
        meas[2] = meas[2] with { Voltage = new Complex(double.NaN, 0.0) };
        var opt = new GridSim.Core.Harmonics.HarmonicModelOptions { Orders = new[] { 5 } };
        var ex = Assert.Throws<ArgumentException>(() => GridSim.Core.Harmonics.HarmonicStateEstimator.Estimate(model, 5, meas, new[] { source }, opt));
        Assert.Contains("has voltage", ex.Message, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------------ GDA (#480)

    [Fact]
    public void Bug480_an_out_of_service_branch_does_not_join_two_infeed_islands()
    {
        var m = new GridModel
        {
            BaseMva = 100,
            Buses = new[]
            {
                new Bus(1, BusType.Slack, Pd: 100, BaseKv: 132, Name: "GSP A"),
                new Bus(2, BusType.Slack, Pd: 2000, BaseKv: 132, Name: "GSP B"),
            },
            Branches = new[] { new Branch(1, 2, 0.01, 0.1, InService: false) },
            Generators = Array.Empty<Generator>(),
        };
        IReadOnlyDictionary<int, double> isl = GridSim.Gda.GdaModelWriter.IslandDemandBySlack(m);
        Assert.Equal(100.0, isl[1]);
        Assert.Equal(2000.0, isl[2]);
    }

    // ------------------------------------------------------------------------------------------------ editor (#481)

    [Fact]
    public void Bug481_a_save_never_overwrites_a_leftover_from_an_interrupted_save()
    {
        using var copy = new Editor.EditorTestSupport.TempCopy(Editor.EditorTestSupport.CaseDir("uk"));
        string leftover = Path.Combine(copy.Dir, "generation.json" + CaseEditing.CaseSession.NewFileSuffix);
        const string Recoverable = "[\"the only copy of an interrupted edit\"]";
        File.WriteAllText(leftover, Recoverable);
        CaseEditing.CaseSession s = CaseEditing.CaseSession.OpenV1(copy.Dir, Editor.CaseSessionTests.Unlimited());
        Assert.True(CaseEditing.CaseOps.SetField(s, s.Doc("generation.json").Id, "/0", "capacityMva", "1400").Changed);

        CaseEditing.SaveReport r = CaseEditing.SaveGate.Run(s);
        Assert.Equal(CaseEditing.SaveOutcome.CommitFailed, r.Outcome);
        Assert.Contains("interrupted save", r.Headline, StringComparison.Ordinal);
        Assert.Equal(Recoverable, File.ReadAllText(leftover));   // kept, byte for byte
        Assert.True(s.IsDirty);                                    // the edit is still in memory

        // Once the leftover is dealt with, the same edit saves.
        File.Delete(leftover);
        Assert.True(CaseEditing.SaveGate.Run(s).Saved);
    }

    // ------------------------------------------------------------------------------------------------ web (#482-#484, #506)

    private static IConfiguration UsageConfig(string logPath) => new ConfigurationBuilder()
        .AddInMemoryCollection(new[]
        {
            new KeyValuePair<string, string?>("Analytics:LogPath", logPath),
            new KeyValuePair<string, string?>(GridSim.Web.Sessions.PresenceService.MaxLogBytesKey, "4096"),
        })
        .Build();

    [WindowsFact("an open handle without FileShare.Delete is what makes the rename fail (POSIX renames it anyway)")]
    public void Bug482_a_failed_rotation_does_not_count_the_same_visits_twice()
    {
        string dir = TestTemp.Under("gridsim-gr482-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string log = Path.Combine(dir, "usage.jsonl");
            // One visit, padded above the 4096-byte rotation size.
            File.WriteAllText(log, "{\"t\":\"2026-10-01T00:00:00Z\",\"ev\":\"visit\",\"id\":\"guest-0001\",\"case\":\"gb-full\",\"raw\":true,\"dur_s\":30}\n"
                + new string(' ', 5000) + "\n");
            using (new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                using (var first = new GridSim.Web.Sessions.PresenceService(UsageConfig(log)))
                    Assert.Equal(1, first.TotalVisits);
                using (var second = new GridSim.Web.Sessions.PresenceService(UsageConfig(log)))
                    Assert.Equal(1, second.TotalVisits);   // was 2: the sidecar kept the visit the live log still held
            }
            using (var third = new GridSim.Web.Sessions.PresenceService(UsageConfig(log)))
                Assert.Equal(1, third.TotalVisits);
            using (var fourth = new GridSim.Web.Sessions.PresenceService(UsageConfig(log)))
                Assert.Equal(1, fourth.TotalVisits);         // rotated once, counted once
        }
        finally { try { Directory.Delete(dir, recursive: true); } catch (IOException) { } }
    }

    [Fact]
    public void Bug483_scada_points_of_a_frame_that_did_not_converge_are_invalid_not_good()
    {
        // A light two-bus case that converges (MixedFleet's 2,500 MW load over one line does not, so it cannot be the control).
        var small = new GridModel
        {
            BaseMva = 100,
            Buses = new[] { new Bus(1, BusType.Slack, BaseKv: 400), new Bus(2, BusType.Pq, Pd: 100, BaseKv: 400) },
            Branches = new[] { new Branch(1, 2, 0.01, 0.1) },
            Generators = new[] { new Generator(1, 150, MBase: 200, H: 5, Type: "CCGT", Name: "G") },
        };
        GridSim.Core.Simulation.SimFrame f = WebProjectionFixtures.Solve(small);
        PowerFlowResult r = f.Result;
        Assert.True(r.Converged, "the control frame must converge");
        var failed = new PowerFlowResult
        {
            Converged = false,
            Iterations = r.Iterations,
            MaxMismatch = double.NaN,
            BusIds = r.BusIds,
            Vm = r.Vm.Select(_ => double.NaN).ToArray(),
            VaDeg = r.VaDeg,
            PInjMw = r.PInjMw,
            QInjMvar = r.QInjMvar,
            TotalLossMw = 0.0,
            TotalLossMvar = 0.0,
            LineFlows = Array.Empty<LineFlow>(),
        };
        GridSim.Web.Projection.ScadaDto d = new GridSim.Web.Sessions.ScadaService().Project(f with { Result = failed });
        Assert.Contains(d.Points, p => p.Tag != "SYS.FREQ");
        Assert.All(d.Points.Where(p => p.Tag != "SYS.FREQ"), p => Assert.Equal("INVALID", p.Quality));
        Assert.Equal("GOOD", d.Points.Single(p => p.Tag == "SYS.FREQ").Quality);
        Assert.Equal(1, d.GoodCount);
        Assert.Equal(0, d.AlarmCount);
        Assert.Empty(d.Events);

        // A converged frame reads as before.
        GridSim.Web.Projection.ScadaDto ok = new GridSim.Web.Sessions.ScadaService().Project(f);
        Assert.DoesNotContain(ok.Points, p => p.Quality == "INVALID");
    }

    [Fact]
    public void Bug484_held_error_frames_are_bounded_and_none_is_held_after_completion()
    {
        var q = new GridSim.Web.Api.SimOutbound();
        q.BeginSession();
        for (int i = 0; i < GridSim.Web.Api.SimOutbound.MaxHeldErrors; i++)
            Assert.True(q.TryWriteError("error " + i));
        Assert.False(q.ErrorOverflow);
        Assert.False(q.TryWriteError("one too many"));
        Assert.True(q.ErrorOverflow);

        // Draining the held errors makes room again (the overflow stays reported: the socket handler closes on it).
        var sent = new List<object>();
        while (q.Reader.TryRead(out GridSim.Web.Api.SimOutbound.Item item)) sent.AddRange(q.PrepareSend(item));
        Assert.Equal(GridSim.Web.Api.SimOutbound.MaxHeldErrors, sent.Count);
        Assert.True(q.TryWriteError("after the drain"));

        var done = new GridSim.Web.Api.SimOutbound();
        done.BeginSession();
        done.Complete();
        Assert.False(done.TryWriteError("late"));
    }

    [Fact]
    public void Bug506_a_cycle_with_no_contingency_result_is_not_called_all_secure()
    {
        static Sched.JobResult Job(Sched.JobOutcome outcome, object? payload) =>
            new("n-1:hot", "n-1:hot", Sched.JobPriority.High, outcome, 1.0, payload, false);
        var deferred = new Sched.CycleResult(1, 1.0, 2.0, 1, 0, 0, 0, 0, 0, 100, 0, 0, false,
            new List<Sched.JobResult> { Job(Sched.JobOutcome.Deferred, null) });
        var secure = new Sched.CycleResult(2, 1.0, 2.0, 1, 1, 0, 0, 0, 0, 100, 1, 0, true,
            new List<Sched.JobResult> { Job(Sched.JobOutcome.Completed, Array.Empty<Analysis.ContingencyResult>()) });

        Assert.Equal("none - not analysed this cycle", GridSim.Ui.Tabs.Cycle.CycleModel.WorstContingency(deferred).text);
        Assert.Equal("none - all secure", GridSim.Ui.Tabs.Cycle.CycleModel.WorstContingency(secure).text);

        GridSim.Web.Projection.CycleDto none = GridSim.Web.Projection.CycleProjection.Project(deferred, 0, 1, 1);
        Assert.Null(none.WorstContingency);
        Assert.False(none.ContingencyAnalysed);
        Assert.True(GridSim.Web.Projection.CycleProjection.Project(secure, 1, 1, 1).ContingencyAnalysed);
    }

    // ------------------------------------------------------------------------------------------------ reconnect (#485)

    [Fact]
    public async Task Bug485_a_loss_while_a_success_is_being_reported_is_not_reported_as_connected()
    {
        int calls = 0;
        bool injected = false;
        bool? accepted = null;
        var supervisor = new GridSim.Core.Net.BridgeReconnectSupervisor(
            GridSim.Core.Net.ResilienceOptions.Default with { MaxReconnectAttempts = 5 },
            (_, _) => { Interlocked.Increment(ref calls); return Task.CompletedTask; },
            (_, _) => Task.CompletedTask);
        supervisor.AttemptCompleted += a =>
        {
            if (injected || !a.Succeeded) return;
            injected = true;
            accepted = supervisor.ConnectionLost(new GridSim.Core.Net.BridgeStreamException("lost right after reconnecting"));
        };
        try
        {
            Assert.True(supervisor.ConnectionLost(new GridSim.Core.Net.BridgeStreamException("lost")));
            await supervisor.Outage.WaitAsync(TimeSpan.FromSeconds(30));
            Assert.False(accepted);   // no second schedule: the running one takes the loss
            Assert.Equal(2, Volatile.Read(ref calls));   // the loss was not forgotten: a second reconnect was made
            Assert.Equal(GridSim.Core.Net.BridgeReconnectState.Connected, supervisor.State);
        }
        finally { await supervisor.DisposeAsync(); }
    }

    // ------------------------------------------------------------------------------------------------ RTU map (#486)

    [Fact]
    public void Bug486_a_copy_with_new_bindings_resolves_through_its_own_bindings()
    {
        var map = new GridSim.Core.Interpose.RtuPointMap
        {
            Bindings = new[] { new GridSim.Core.Interpose.RtuPointBinding { Address = "A", Kind = Estimation.MeasurementKind.VmPu, Bus = 1 } },
        };
        Assert.True(map.TryResolve("A", out GridSim.Core.Interpose.RtuPointBinding first));
        Assert.Equal(1, first.Bus);

        GridSim.Core.Interpose.RtuPointMap copy = map with
        {
            Bindings = new[] { new GridSim.Core.Interpose.RtuPointBinding { Address = "B", Kind = Estimation.MeasurementKind.VmPu, Bus = 2 } },
        };
        Assert.False(copy.TryResolve("A", out _));
        Assert.True(copy.TryResolve("B", out GridSim.Core.Interpose.RtuPointBinding second));
        Assert.Equal(2, second.Bus);
        Assert.True(map.TryResolve("A", out _));   // the original is untouched
    }

    // ------------------------------------------------------------------------------------------------ cycle runner (#487)

    [Fact]
    public void Bug487_run_with_no_callback_still_runs_its_cycles()
    {
        int runs = 0;
        var job = new Sched.AnalysisJob
        {
            Id = "count", Name = "count", Priority = Sched.JobPriority.High,
            Run = (_, _) => { Interlocked.Increment(ref runs); return null; },
        };
        var runner = new Sched.CycleRunner(GridSim.Core.IO.IeeeCases.Case9(),
            new Sched.CycleOptions { Workers = 1, WindowMs = double.MaxValue }, new[] { job }, holdSteady: true);
        runner.Run(2);
        Assert.Equal(2, Volatile.Read(ref runs));
    }

    // ------------------------------------------------------------------------------------------------ induction machine (#489)

    [Fact]
    public void Bug489_a_schedule_reached_only_between_two_slip_samples_is_found()
    {
        // Ra = Xa = 0, Xm = 1, R1 = 0.01, X1 = 0.1: P(s) peaks at 5 MW near s = 0.1. 4.95 MW is reached on the stable
        // branch between two doubling samples (0.067 and 0.134), both below it; it used to be refused as a stall.
        var m = new InductionMachine(2, "synthetic near peak", InductionPowerCode.Electrical, 4.95, 1.0, 0.0,
            0.0, 0.0, 1.0, 0.01, 0.1);
        InductionMachineResult r = InductionMachines.Solve(m, 1.0, 0.0);
        Assert.InRange(r.Slip, 0.0, 0.1);
        Assert.Equal(4.95, r.Mw, 9);
    }

    // ------------------------------------------------------------------------------------------------ estimation (#495)

    [Fact]
    public void Bug495_the_measured_injection_prior_holds_the_measured_injection_at_constant_power()
    {
        GridModel model = GridSim.Core.IO.IeeeCases.Case14();
        PowerFlowResult truth = new NewtonRaphsonPowerFlow().Solve(model);
        Estimation.MeasurementSet set = Estimation.SyntheticMeasurements.Sample(model, truth,
            new Estimation.SyntheticMeasurementOptions { NoiseScale = 0 });
        var constantZ = new ZipLoad(Ap: 1, Bp: 0, Cp: 0, Aq: 1, Bq: 0, Cq: 0);
        GridModel zipModel = model.CopyWith(buses: model.Buses.Select(b => b.Type == BusType.Slack ? b : b with { Zip = constantZ }).ToArray());

        var solver = new NewtonRaphsonPowerFlow();
        PowerFlowResult plain = Estimation.MeasuredInjectionPrior.Solve(model, set, solver);
        PowerFlowResult withZip = Estimation.MeasuredInjectionPrior.Solve(zipModel, set, solver);
        Assert.True(plain.Converged);
        // The measured rows are the whole net injection: the bus's load model no longer scales them.
        for (int i = 0; i < model.BusCount; i++)
        {
            Assert.Equal(BitConverter.DoubleToInt64Bits(plain.Vm[i]), BitConverter.DoubleToInt64Bits(withZip.Vm[i]));
            Assert.Equal(BitConverter.DoubleToInt64Bits(plain.VaDeg[i]), BitConverter.DoubleToInt64Bits(withZip.VaDeg[i]));
        }
    }

    // ------------------------------------------------------------------------------------------------ CIM / CGMES (#500, #501)

    private const string CimHead = """<rdf:RDF xmlns:cim="http://iec.ch/TC57/2013/CIM-schema-cim16#" xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">""";

    private static string CimName(string n) => $"<cim:IdentifiedObject.name>{n}</cim:IdentifiedObject.name>";

    private static string Cn(string id) =>
        $"""<cim:ConnectivityNode rdf:ID="_{id}">{CimName(id.ToUpperInvariant())}<cim:ConnectivityNode.ConnectivityNodeContainer rdf:resource="#_vl1"/></cim:ConnectivityNode>""";

    private static string Tc(string id, string equip, string cn, int seq = 0) =>
        $"""<cim:Terminal rdf:ID="_{id}"><cim:Terminal.ConductingEquipment rdf:resource="#_{equip}"/><cim:Terminal.ConnectivityNode rdf:resource="#_{cn}"/>{(seq > 0 ? $"<cim:ACDCTerminal.sequenceNumber>{seq}</cim:ACDCTerminal.sequenceNumber>" : "")}</cim:Terminal>""";

    [Fact]
    public void Bug500_a_retained_switch_carries_the_line_conductance_beyond_it()
    {
        // bba (G1, the slack) = retained BC = bbb - L1 (gch 1e-4 S) - far (LD). What BC carries from bba to bbb is what
        // leaves bbb: L1's series flow AND the half of its gch the model puts on bbb's bus.
        string doc = CimHead
            + """<cim:BaseVoltage rdf:ID="_bv132"><cim:BaseVoltage.nominalVoltage>132</cim:BaseVoltage.nominalVoltage></cim:BaseVoltage>"""
            + """<cim:VoltageLevel rdf:ID="_vl1"><cim:VoltageLevel.BaseVoltage rdf:resource="#_bv132"/></cim:VoltageLevel>"""
            + Cn("bba") + Cn("bbb") + Cn("far")
            + $"""<cim:Breaker rdf:ID="_BC">{CimName("BC")}<cim:Switch.normalOpen>false</cim:Switch.normalOpen><cim:Switch.open>false</cim:Switch.open><cim:Switch.retained>true</cim:Switch.retained></cim:Breaker>"""
            + Tc("BC_t1", "BC", "bba", 1) + Tc("BC_t2", "BC", "bbb", 2)
            + $"""<cim:ACLineSegment rdf:ID="_L1">{CimName("L1")}<cim:ACLineSegment.r>1.7424</cim:ACLineSegment.r><cim:ACLineSegment.x>17.424</cim:ACLineSegment.x><cim:ACLineSegment.gch>0.0001</cim:ACLineSegment.gch></cim:ACLineSegment>"""
            + Tc("L1_t1", "L1", "bbb", 1) + Tc("L1_t2", "L1", "far", 2)
            + $"""<cim:SynchronousMachine rdf:ID="_G1">{CimName("G1")}<cim:RotatingMachine.p>-50</cim:RotatingMachine.p></cim:SynchronousMachine>""" + Tc("G1_t", "G1", "bba")
            + $"""<cim:EnergyConsumer rdf:ID="_LD">{CimName("LD")}<cim:EnergyConsumer.p>50</cim:EnergyConsumer.p><cim:EnergyConsumer.q>10</cim:EnergyConsumer.q></cim:EnergyConsumer>""" + Tc("LD_t", "LD", "far")
            + "</rdf:RDF>";
        Cim.CimBridgeResult bridged = Cim.CimGridModelBridge.Bridge(Cim.CimImporter.Parse(doc));
        PowerFlowResult r = new NewtonRaphsonPowerFlow().Solve(bridged.Model);
        Assert.True(r.Converged);
        Cim.CimSwitchFlow f = Assert.Single(bridged.SwitchFlows(r));
        int k = r.BusIds.ToList().IndexOf(bridged.BusIdOfNode["bbb"]);
        double v = r.Vm[k];
        double halfGch = 0.0001 / 2.0 * (132.0 * 132.0) * v * v;
        Assert.True(halfGch > 0.8);
        Assert.NotNull(f.PMw);
        Assert.Equal(r.LineFlows[0].PFromMw + halfGch, f.PMw!.Value, 9);
    }

    [Fact]
    public void Bug501_a_cgmes_read_back_keeps_the_frequency_it_is_given()
    {
        GridModel source = S10TestSupport.LoadMatpower("lib/case30.m").Model.CopyWith(frequencyHz: 60.0);
        string text = Cim.CgmesWriter.Write(source).Text;
        Assert.Equal(60.0, Cim.CgmesWriter.ReadBack(text, source.BaseMva, "back", source.FrequencyHz).FrequencyHz);
        // Without one, the bridge's default as before.
        Assert.Equal(50.0, Cim.CgmesWriter.ReadBack(text, source.BaseMva, "back").FrequencyHz);
    }

    // ------------------------------------------------------------------------------------------------ impedance (#502, #503)

    [Fact]
    public void Bug502_a_contour_through_the_critical_point_is_not_stable()
    {
        double[] f = { 1.0, 2.0, 3.0 };
        Impedance.NyquistVerdict critical = Impedance.MinorLoopNyquist.FromReturnRatio(f,
            new[] { new Complex(-0.5, 0), new Complex(-1.0, 0), new Complex(-0.5, 0) });
        Assert.Equal(0.0, critical.MinDistToMinusOne);
        Assert.False(critical.Stable);

        Impedance.NyquistVerdict clear = Impedance.MinorLoopNyquist.FromReturnRatio(f,
            new[] { new Complex(-0.5, 0), new Complex(-0.5, 0), new Complex(-0.5, 0) });
        Assert.True(clear.Stable);
    }

    [Fact]
    public void Bug503_a_grid_forming_override_is_never_labelled_recorded()
    {
        var cls = new Assets.AssetClass("gfm-recorded", Assets.AssetKind.GridFormingInverter, "grid-forming",
            new Dictionary<string, double> { [Assets.AssetParams.VirtualReactancePu] = 0.2 },
            new Dictionary<string, Assets.AssetClassProvenance>
            {
                [Assets.AssetClass.DefaultKey] = new(GridSim.Core.Diagnostics.ProvenanceTag.Recorded, "test: recorded"),
            });
        var op = new Impedance.ConverterOperatingPoint(1.0, 0.0, 1.0, 0.2, 1.0, -0.2);
        Impedance.GridFormingImpedance Build(double? xv, double? pl) => Impedance.GridFormingImpedance.FromAssetClass(
            cls, 2, 50.0, op, Impedance.ImpedanceModelDetail.PllOuter, 100.0, virtualReactancePuOverride: xv, powerLoopBandwidthHzOverride: pl);

        Assert.Equal(GridSim.Core.Diagnostics.ProvenanceTag.Recorded, Build(null, null).Provenance);
        Assert.Equal(GridSim.Core.Diagnostics.ProvenanceTag.CuratedPlaceholder, Build(0.4, null).Provenance);
        Assert.Equal(GridSim.Core.Diagnostics.ProvenanceTag.CuratedPlaceholder, Build(null, 12.0).Provenance);
    }

    // ------------------------------------------------------------------------------------------------ bus frequency (#504)

    [Fact]
    public void Bug504_a_nan_frequency_sample_is_not_erased_by_later_samples()
    {
        Assert.True(double.IsNaN(GridSim.Core.Dynamics.Models.BusFrequencyMeter.WorstWindowedRocof(
            new[] { 50.0, 49.0, double.NaN, 50.0, 50.0, 50.0 }, 1, 0.1)));
        Assert.Equal(10.0, GridSim.Core.Dynamics.Models.BusFrequencyMeter.WorstWindowedRocof(
            new[] { 50.0, 49.0, 50.0, 50.0, 50.0, 50.0 }, 1, 0.1), 9);
    }

    // ------------------------------------------------------------------------------------------------ tap optimiser (#505)

    [Fact]
    public void Bug505_the_tap_schedule_is_evaluated_with_the_impedance_correction_table()
    {
        var ic = new TapImpedanceCorrection(0.004, 0.06, 1.0, new[]
        {
            new ImpedanceCorrectionPoint(0.9, 5.0, 0.0), new ImpedanceCorrectionPoint(1.0, 1.0, 0.0), new ImpedanceCorrectionPoint(1.1, 5.0, 0.0),
        });
        var model = new GridModel
        {
            BaseMva = 100,
            Name = "gr505",
            Buses = new[] { new Bus(1, BusType.Slack, Vm: 1.0, BaseKv: 400), new Bus(2, BusType.Pq, Pd: 85, Qd: 28, BaseKv: 132) },
            Generators = new[] { new Generator(1, 0, Vg: 1.0, Qmin: -500, Qmax: 500) },
            Branches = new[] { new Branch(1, 2, 0.004, 0.06, 0.0, TapRatio: 1.0, Name: "T1", IsTransformer: true) },
            Oltcs = new[] { new Oltc("T1", ControlsBus: 2, TargetVpu: 1.0, MinTap: 0.9, MaxTap: 1.1, StepPu: 0.0125) { ImpedanceCorrection = ic } },
        };
        Analysis.TapSchedule s = Analysis.TapOptimizer.Flatten(model);
        Assert.True(s.Solved);

        // The reported objective is the one of the schedule as it would be applied: the table's R and X at the
        // recommended tap (the case's own branch at the case's own ratio).
        double rec = s.Taps[0].RecommendedTap;
        Branch b0 = model.Branches[0];
        Branch applied = rec != b0.TapRatio ? b0 with { TapRatio = rec, R = ic.At(rec).R, X = ic.At(rec).X } : b0;
        GridModel m = model.CopyWith(branches: new[] { applied });
        PowerFlowResult r = SolverSelector.CreateNewton(m).Solve(m, new PowerFlowOptions());
        double expected = 0.0;
        foreach (double vm in r.Vm) { double d = vm - 1.0; expected += d * d; }
        Assert.Equal(expected, s.ObjectiveAfter, 15);
    }
}
