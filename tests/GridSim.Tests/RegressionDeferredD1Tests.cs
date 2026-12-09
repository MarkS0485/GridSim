using GridSim.Core.Analysis;
using GridSim.Core.Dispatch;
using GridSim.Core.Dynamics.Distributed;
using GridSim.Core.Dynamics.Models;
using GridSim.Core.Estimation;
using GridSim.Core.Model;
using GridSim.Core.PowerFlow;
using GridSim.Core.Qsts;
using GridSim.Core.Storage;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// Deferred decisions batch D1 (2026-12-06), demand consistency (P1): a bus's real demand after a solve is its load under
/// its ZIP law at the solved voltage plus Gs V^2, and that is the demand every consumer of a result uses. Each test names
/// its tracker id. A bus with no voltage-varying ZIP and Gs 0 keeps its historical numbers bit for bit (the existing tests).
/// </summary>
public sealed class RegressionDeferredD1Tests
{
    private static readonly ZipLoad ConstantZ = new(Ap: 1, Bp: 0, Cp: 0, Aq: 1, Bq: 0, Cq: 0);

    // ------------------------------------------------------------------------------------------------ #467 feasible WLS

    [Fact]
    public void Bug467_the_feasible_q_row_reads_the_zip_reactive_load_at_the_current_voltage()
    {
        // Bus 2 PV at 1.05 pu with 100 MVAr of constant-impedance load: it draws 110.25 MVAr, so the unit makes 110.25 MVAr
        // against a 105 MVAr Qmax. With the nominal 100 MVAr the row was never activated and the step was zero.
        var m = new GridModel
        {
            Name = "d1-467",
            BaseMva = 100,
            Buses = new[] { new Bus(1, BusType.Slack, BaseKv: 132), new Bus(2, BusType.Pv, Qd: 100, BaseKv: 132, Zip: ConstantZ) },
            Generators = new[] { new Generator(1, 0, Vg: 1.05), new Generator(2, 0, Vg: 1.05, Qmax: 105) },
            Branches = new[] { new Branch(1, 2, 0.0, 0.1, Name: "L12") },
        };
        PowerFlowResult truth = new NewtonRaphsonPowerFlow().Solve(m, new PowerFlowOptions { EnforceQLimits = false });
        Assert.True(truth.Converged);
        MeasurementSet exact = WlsEstimatorTests.ExactFullSet(m, truth);
        var mm = new MeasurementModel(m, exact with { Measurements = exact.Measurements.Select(x => x with { Sigma = x.Sigma * 50.0 }).ToList() });
        var w = new double[mm.MeasurementCount];
        for (int r = 0; r < w.Length; r++) w[r] = 1.0 / (mm.SigmaPu[r] * mm.SigmaPu[r]);
        double[] vm = truth.Vm.ToArray();
        double[] va = truth.VaDeg.Select(d => d * Math.PI / 180.0).ToArray();

        var step = new FeasibleWlsStep(new DenseLuSolver(), new FeasibilityConstraints { EnforceGeneratorQ = true });
        step.Begin(m, mm, w);
        var dx = new double[mm.StateSize];
        Assert.True(step.TrySolve(vm, va, dx));

        // The active row is Qinj(x) + Qd V^2 = Qmax, linearised: Qinj0 + dQinj/dx . dx + Qd V0^2 + 2 Qd V0 dV = Qmax (pu).
        int i2 = truth.BusIds.ToList().IndexOf(2);
        var row = new double[mm.StateSize];
        double qInj0 = mm.InjectionQRow(i2, vm, va, row);
        double lin = qInj0;
        for (int c = 0; c < row.Length; c++) lin += row[c] * dx[c];
        double v0 = vm[i2];
        lin += 1.0 * v0 * v0 + 2.0 * 1.0 * v0 * dx[mm.VmColumn(i2)];
        Assert.Equal(1.05, lin, 9);
        Assert.Contains(dx, d => Math.Abs(d) > 1e-6);
    }

    // ------------------------------------------------------------------------------------------------ #512 dynamics init

    private static GridModel OneBusZip(ZipLoad? zip, double pd, double qd) => new()
    {
        Name = "d1-512",
        BaseMva = 100,
        Buses = new[] { new Bus(1, BusType.Slack, Pd: pd, Qd: qd, Vm: 1.05, BaseKv: 132, Zip: zip) },
        Generators = new[] { new Generator(1, 0, Vg: 1.05, MBase: 100, H: 5) },
        Branches = Array.Empty<Branch>(),
    };

    [Fact]
    public void Bug512_classical_init_takes_the_zip_load_at_the_solved_voltage()
    {
        // 100 + j30 MVA of constant-impedance load at 1.05 pu draws 110.25 + j33.075 MVA; the lone machine makes exactly that.
        GridModel zip = OneBusZip(new ZipLoad(Ap: 1, Bp: 0, Cp: 0, Aq: 1, Bq: 0, Cq: 0), 100, 30);
        GridModel control = OneBusZip(null, 110.25, 33.075);
        PowerFlowResult rz = new NewtonRaphsonPowerFlow().Solve(zip), rc = new NewtonRaphsonPowerFlow().Solve(control);
        Assert.True(rz.Converged && rc.Converged);
        ClassicalInit.Prepared pz = ClassicalInit.FromSolvedCase(zip, rz);
        ClassicalInit.Prepared pc = ClassicalInit.FromSolvedCase(control, rc);
        Assert.Equal(110.25, pz.Pm[0] * zip.BaseMva, 9);       // was 100: d(omega)/dt != 0 at t = 0
        Assert.Equal(pc.Pm[0], pz.Pm[0], 12);
        Assert.Equal(pc.Eq[0], pz.Eq[0], 12);
    }

    [Fact]
    public void Bug512_rms_init_takes_the_zip_load_at_the_solved_voltage()
    {
        GridModel zip = OneBusZip(new ZipLoad(Ap: 1, Bp: 0, Cp: 0, Aq: 1, Bq: 0, Cq: 0), 100, 30);
        GridModel control = OneBusZip(null, 110.25, 33.075);
        PowerFlowResult rz = new NewtonRaphsonPowerFlow().Solve(zip), rc = new NewtonRaphsonPowerFlow().Solve(control);
        Assert.True(rz.Converged && rc.Converged);
        var data = new[]
        {
            new SubtransientInit.MachineData(H: 5, Damping: 0, Xd: 1.8, Xdp: 0.3, Xdpp: 0.2, Xq: 1.7, Xqp: 0.55, Xqpp: 0.2,
                Tdop: 8, Tdopp: 0.03, Tqop: 0.4, Tqopp: 0.05),
        };
        SubtransientInit.Prepared pz = SubtransientInit.FromSolvedCase(zip, rz, data);
        SubtransientInit.Prepared pc = SubtransientInit.FromSolvedCase(control, rc, data);
        Assert.Equal(110.25, pz.Pm[0] * zip.BaseMva, 9);       // was 100
        Assert.Equal(pc.Pm[0], pz.Pm[0], 12);
        Assert.Equal(pc.Efd[0], pz.Efd[0], 12);
    }

    // ------------------------------------------------------------------------------------------------ #517 QSTS energy

    [Fact]
    public void Bug517_qsts_load_and_energy_are_the_load_consumed_at_the_solved_voltage()
    {
        var m = new GridModel
        {
            Name = "d1-517",
            BaseMva = 100,
            Buses = new[]
            {
                new Bus(1, BusType.Slack, BaseKv: 33),
                new Bus(2, BusType.Pq, Pd: 100, Qd: 20, BaseKv: 33, Zip: new ZipLoad(Ap: 1, Bp: 0, Cp: 0, Aq: 0, Bq: 0, Cq: 1)),
            },
            Generators = new[] { new Generator(1, 0, Vg: 1.05) },
            Branches = new[] { new Branch(1, 2, 0.01, 0.1, Name: "L12") },
        };
        QstsResult q = new QstsEngine(new NewtonRaphsonPowerFlow(), new PowerFlowOptions())
            .Run(m, new QstsStudy { StepSeconds = 3600, Steps = 1, Mode = QstsControlMode.Steady, OltcEnabled = false });
        Assert.True(q.Completed);
        QstsStepRecord s = Assert.Single(q.Steps);
        PowerFlowResult r = q.LastResult!;
        double v2 = r.Vm[r.BusIds.ToList().IndexOf(2)];
        double drawn = LoadAtVoltage.Mw(m.Buses[1], v2).PMw;
        Assert.NotEqual(100.0, drawn);
        Assert.Equal(drawn, s.LoadMw, 9);                       // was the nominal 100 MW
        // Source = load + losses at the solved state, to the solve's own mismatch (the nominal 100 MW missed it by megawatts).
        Assert.True(Math.Abs(s.SourceMw - s.LoadMw - s.LossMw) <= r.MaxMismatch * m.BaseMva + 1e-9,
            $"source {s.SourceMw:R} MW, load {s.LoadMw:R} MW, losses {s.LossMw:R} MW");
        Assert.Equal(s.LoadMw * 1.0, q.Energy.LoadMwh, 9);     // one hour
    }

    // ------------------------------------------------------------------------------------------------ #770 storage aux

    [Fact]
    public void Bug770_storage_auxiliary_demand_is_constant_power_on_a_zip_bus()
    {
        var bus = new Bus(2, BusType.Pq, Pd: 3.0, Qd: 1.0, Zip: ConstantZ);
        Bus b = StorageFleet.WithAuxiliary(bus, 0.5);
        foreach (double v in new[] { 0.95, 1.0, 1.05 })
        {
            Assert.Equal(3.0 * v * v + 0.5, LoadAtVoltage.Mw(b, v).PMw, 12);
            Assert.Equal(1.0 * v * v, LoadAtVoltage.Mw(b, v).QMvar, 12);   // the reactive law is untouched
        }
        // A bus with no varying ZIP: Pd + aux, bit for bit, as before.
        Bus plain = StorageFleet.WithAuxiliary(new Bus(2, BusType.Pq, Pd: 3.0, Qd: 1.0), 0.5);
        Assert.Equal(3.0 + 0.5, plain.Pd);
        Assert.Null(plain.Zip);

        // Through the fleet: the solve draws the bus load under its law plus exactly the booked auxiliary power.
        var m = new GridModel
        {
            Name = "d1-770",
            BaseMva = 100,
            Buses = new[] { new Bus(1, BusType.Slack, BaseKv: 33), new Bus(2, BusType.Pq, Pd: 20, Qd: 8, BaseKv: 33, Zip: ConstantZ) },
            Generators = new[] { new Generator(1, 0, Vg: 1.0) },
            Branches = new[] { new Branch(1, 2, 0.01, 0.05, Name: "L12") },
        };
        var fleet = new StorageFleet(new[]
        {
            new StorageSite("BESS", 2, 50, PackModel.Sized(BatteryChemistryLibrary.Lfp, 100e6, 1000, 0.5, ratedPowerW: 50e6), new IdlePolicy()),
        });
        fleet.Advance(0, 0.0, 1.0, 20.0, double.NaN);
        double aux = fleet.Last[0].AuxiliaryMw;
        Bus applied = fleet.Apply(m).Buses.Single(x => x.Id == 2);
        Assert.Equal(20.0 * 0.97 * 0.97 + aux, LoadAtVoltage.Mw(applied, 0.97).PMw, 12);
    }

    // ------------------------------------------------------------------------------------------------ #779 ZIP sums

    private static GridModel WithZip(ZipLoad zip) => new()
    {
        Name = "d1-779",
        BaseMva = 100,
        Buses = new[] { new Bus(1, BusType.Slack, BaseKv: 132), new Bus(2, BusType.Pq, Pd: 10, Qd: 2, BaseKv: 132, Zip: zip) },
        Generators = new[] { new Generator(1, 10) },
        Branches = new[] { new Branch(1, 2, 0.01, 0.1, Name: "L12") },
    };

    private static List<GridDiagnostic> ZipErrors(GridModel m) =>
        m.Validate().Where(d => d.Severity == ValidationSeverity.Error && d.Message.Contains("ZIP", StringComparison.Ordinal)).ToList();

    [Fact]
    public void Bug779_validate_refuses_a_zip_triple_that_does_not_sum_to_one()
    {
        // (0, 0, 0.5) draws half the validated Pd at 1 pu.
        GridModel half = WithZip(new ZipLoad(Ap: 0, Bp: 0, Cp: 0.5, Aq: 0, Bq: 0, Cq: 1));
        GridDiagnostic p = Assert.Single(ZipErrors(half));
        Assert.Contains("Bus 2 ZIP real-power coefficients Ap + Bp + Cp sum to 0.5, not 1", p.Message, StringComparison.Ordinal);
        GridModel q = WithZip(new ZipLoad(Ap: 0.5, Bp: 0.25, Cp: 0.25, Aq: 0.5, Bq: 0, Cq: 0));
        GridDiagnostic qe = Assert.Single(ZipErrors(q));
        Assert.Contains("Bus 2 ZIP reactive-power coefficients Aq + Bq + Cq sum to 0.5", qe.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Bug779_validate_accepts_honest_rounding_and_reports_a_non_finite_triple_once()
    {
        // Decimal input with binary rounding, and a PSS/E-style constant-current split whose parts nearly cancel (each term
        // carries rounding scaled by its size, so the check is relative to |A| + |B| + |C|).
        Assert.Empty(ZipErrors(WithZip(new ZipLoad(0.1, 0.2, 0.7, 0.1, 0.2, 0.7))));
        double pl = 1000003.0, ip = -1000000.0, pd = pl + ip;
        Assert.Empty(ZipErrors(WithZip(new ZipLoad(0, ip / pd, pl / pd, 0, 0, 1))));
        // A NaN coefficient is the finite-number error alone, not also a sum error.
        GridDiagnostic nan = Assert.Single(ZipErrors(WithZip(new ZipLoad(Ap: double.NaN, Cp: 1.0))));
        Assert.Contains("ZIP Ap is not a finite number", nan.Message, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------------ #1040 bus outage

    private static GridModel FourBusZipGs() => new()
    {
        Name = "d1-1040",
        BaseMva = 100,
        Buses = new[]
        {
            new Bus(1, BusType.Slack, BaseKv: 132),
            new Bus(2, BusType.Pq, Pd: 50, Qd: 10, BaseKv: 132, Zip: ConstantZ),
            new Bus(3, BusType.Pq, Pd: 20, Qd: 5, Gs: 4, BaseKv: 132),
            new Bus(4, BusType.Pq, Pd: 15, Qd: 3, BaseKv: 132),
        },
        Generators = new[] { new Generator(1, 90, Vg: 1.0) },
        Branches = new[]
        {
            new Branch(1, 2, 0.01, 0.1, Name: "L12"), new Branch(2, 3, 0.01, 0.1, Name: "L23"),
            new Branch(1, 3, 0.01, 0.1, Name: "L13"), new Branch(1, 4, 0.01, 0.1, Name: "L14"),
        },
    };

    [Fact]
    public void Bug1040_a_bus_outage_loses_the_demand_the_bus_consumed_in_the_solved_state()
    {
        GridModel m = FourBusZipGs();
        PowerFlowResult pre = ContingencyAnalysis.CreateStudySolver(m).Solve(m, ContingencyAnalysis.StudyOptions);
        Assert.True(pre.Converged);
        double V(int id) => pre.Vm[pre.BusIds.ToList().IndexOf(id)];

        ContingencyResult zip = ContingencyAnalysis.ScreenElementOutage(m, new ElementOutage(OutageKind.Bus, 1),
            ContingencyAnalysis.CreateStudySolver(m), ContingencyAnalysis.StudyOptions);
        Assert.Equal(BitConverter.DoubleToInt64Bits(LoadAtVoltage.Mw(m.Buses[1], V(2)).PMw), BitConverter.DoubleToInt64Bits(zip.LostLoadMw));
        Assert.Equal(50.0 * V(2) * V(2), zip.LostLoadMw, 12);   // was the nominal 50 MW

        ContingencyResult shunt = ContingencyAnalysis.ScreenElementOutage(m, new ElementOutage(OutageKind.Bus, 2),
            ContingencyAnalysis.CreateStudySolver(m), ContingencyAnalysis.StudyOptions);
        Assert.Equal(20.0 + 4.0 * V(3) * V(3), shunt.LostLoadMw, 12);   // the shunt leaves with the bus

        // A constant-power bus with no shunt loses exactly its Pd, as before.
        ContingencyResult plain = ContingencyAnalysis.ScreenElementOutage(m, new ElementOutage(OutageKind.Bus, 3),
            ContingencyAnalysis.CreateStudySolver(m), ContingencyAnalysis.StudyOptions);
        Assert.Equal(15.0, plain.LostLoadMw);

        // The list form shares one pre-outage solve and gives the same rows.
        IReadOnlyList<ContingencyResult> all = ContingencyAnalysis.ScreenElementOutages(m,
            new[] { new ElementOutage(OutageKind.Bus, 1), new ElementOutage(OutageKind.Bus, 2), new ElementOutage(OutageKind.Bus, 3) },
            ContingencyAnalysis.CreateStudySolver(m), ContingencyAnalysis.StudyOptions);
        Assert.Equal(BitConverter.DoubleToInt64Bits(zip.LostLoadMw), BitConverter.DoubleToInt64Bits(all[0].LostLoadMw));
        Assert.Equal(BitConverter.DoubleToInt64Bits(shunt.LostLoadMw), BitConverter.DoubleToInt64Bits(all[1].LostLoadMw));
        Assert.Equal(BitConverter.DoubleToInt64Bits(plain.LostLoadMw), BitConverter.DoubleToInt64Bits(all[2].LostLoadMw));
    }

    // ------------------------------------------------------------------------------------------------ #1134 blackout

    [Fact]
    public void Bug1134_a_blacked_out_island_loses_its_zip_load_and_shunt_conductance()
    {
        var m = new GridModel
        {
            Name = "d1-1134",
            BaseMva = 100,
            Buses = new[]
            {
                new Bus(1, BusType.Slack, BaseKv: 132), new Bus(2, BusType.Pq, Pd: 50, BaseKv: 132),
                new Bus(3, BusType.Pq, Pd: 20, Gs: 4, Vm: 0.98, BaseKv: 132),
                new Bus(4, BusType.Pq, Pd: 10, Vm: 0.95, BaseKv: 132, Zip: ConstantZ),
            },
            Generators = new[] { new Generator(1, 50) },
            Branches = new[] { new Branch(1, 2, 0.01, 0.1, Name: "L12"), new Branch(3, 4, 0.01, 0.1, Name: "L34") },
        };
        (_, IslandReport r) = IslandPartition.Prepare(m);
        Assert.Equal(1, r.BlackedOutIslands);
        Assert.Equal(20.0 + 4.0 * 0.98 * 0.98 + 10.0 * 0.95 * 0.95, r.LostLoadMw, 12);   // was 30 (Pd only)
    }

    // ------------------------------------------------------------------------------------------------ #1280 dispatcher

    [Fact]
    public void Bug1280_the_dispatch_target_includes_the_shunt_conductance_draw()
    {
        var m = new GridModel
        {
            Name = "d1-1280",
            BaseMva = 100,
            Buses = new[] { new Bus(1, BusType.Slack, BaseKv: 132), new Bus(2, BusType.Pq, Pd: 100, Gs: 10, Vm: 0.98, BaseKv: 132) },
            Generators = new[] { new Generator(1, 0, Pmax: 500) },
            Branches = new[] { new Branch(1, 2, 0.01, 0.1, Name: "L12") },
        };
        Dispatcher.BalanceResult r = Dispatcher.BalanceDetailed(m, 0.0);
        Assert.Equal(100 + 10 * 0.98 * 0.98, r.SlackTargetMw);   // was 100: Gs V^2 left out
        // Without Gs the target is the Pd sum, as before.
        GridModel noGs = m.CopyWith(buses: m.Buses.Select(b => b with { Gs = 0 }).ToList());
        Assert.Equal(100.0, Dispatcher.BalanceDetailed(noGs, 0.0).SlackTargetMw);
    }
}
