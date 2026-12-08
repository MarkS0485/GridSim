using System.Text;
using GridSim.Core.Analysis;
using GridSim.Core.Analysis.ArcFlash;
using GridSim.Core.Analysis.CableRating;
using GridSim.Core.Analysis.CableRating.Sizing;
using GridSim.Core.Analysis.Contingency;
using GridSim.Core.Analysis.EmtLineStudy;
using GridSim.Core.Analysis.Gic;
using GridSim.Core.Analysis.Opf;
using GridSim.Core.Analysis.PlanningStudies;
using GridSim.Core.Analysis.Ras;
using GridSim.Core.Analysis.Sensitivities;
using GridSim.Core.Analysis.TransmissionSecurity;
using GridSim.Core.Api;
using GridSim.Core.Dynamics.Emt;
using GridSim.Core.IO;
using GridSim.Core.IO.Json;
using GridSim.Core.Model;
using GridSim.Core.Numerics;
using GridSim.Core.PowerFlow;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// GPT bug hunt, analysis batch 5b (2026-12-05): the guards and defensive copies of the rest of GridSim.Core.Analysis
/// (cost curves, DC-OPF, unit commitment, AC-OPF rounding, restoration, planning studies, GIC, continuation power flow,
/// cable rating, transfer search, RAS, sensitivities, arc flash, Nelder-Mead, boundaries, pair screen, EMT line study,
/// case editor). Each test names its tracker id. Every valid input is computed exactly as before; these cases are
/// malformed or extreme inputs that used to be accepted (or caller lists that could be changed after validation).
/// </summary>
public sealed class AnalysisBatch5bGuardTests
{
    private static GeneratorCost Poly(params double[] k) => new(GeneratorCostModel.Polynomial, 0, 0, k);
    private static GeneratorCost Pwl(params double[] k) => new(GeneratorCostModel.PiecewiseLinear, 0, 0, k);

    private static PowerFlowResult SolveAc(GridModel m) =>
        new SteadyStateSolver(SolverSelector.CreateNewton(m)).Solve(m, new PowerFlowOptions());

    // ------------------------------------------------------------------------------------------------ cost curves

    [Fact]
    public void Bug641_cost_curve_points_cannot_be_cast_back_to_arrays()
    {
        GeneratorCostCurve c = GeneratorCostCurve.From(Pwl(0, 0, 100, 1000, 200, 3000), "g");
        Assert.False(c.PointsMw is double[]);
        Assert.False(c.PointsCost is double[]);
        Assert.Equal(new double[] { 0, 100, 200 }, c.PointsMw);
        Assert.Equal(new double[] { 0, 1000, 3000 }, c.PointsCost);
    }

    [Fact]
    public void Bug1307_a_piecewise_slope_that_overflows_is_refused()
    {
        // Finite points, but 1e10 / 1e-300 is not a finite slope.
        var ex = Assert.Throws<InvalidDataException>(() => GeneratorCostCurve.From(Pwl(0, 0, 1e-300, 1e10), "g"));
        Assert.Contains("not a finite number", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Bug827_the_cost_writer_refuses_a_curve_its_reader_refuses()
    {
        GridModel c9 = IeeeCases.Case9();
        // An odd piecewise list (the writer used to drop the trailing 100 and write one point).
        GridModel odd = c9.CopyWith(generators: c9.Generators.Select((g, i) => g with { Cost = i == 0 ? Pwl(0, 0, 100) : null }).ToList());
        Assert.Throws<InvalidDataException>(() => GeneratorCostFile.Write(odd));
        // A non-convex curve.
        GridModel concave = c9.CopyWith(generators: c9.Generators.Select((g, i) => g with { Cost = i == 0 ? Pwl(0, 0, 100, 2000, 200, 2500) : null }).ToList());
        Assert.Throws<InvalidDataException>(() => GeneratorCostFile.Write(concave));
        // A valid curve still writes and reads back.
        GridModel ok = c9.CopyWith(generators: c9.Generators.Select((g, i) => g with { Cost = i == 0 ? Pwl(0, 0, 100, 1000, 200, 3000) : null }).ToList());
        GridModel back = GeneratorCostFile.Apply(ok, GeneratorCostFile.Write(ok), "bug827");
        Assert.Equal(ok.Generators[0].Cost!.Coefficients, back.Generators[0].Cost!.Coefficients);
    }

    // ------------------------------------------------------------------------------------------------ DC-OPF

    [Fact]
    public void Bug985_a_non_finite_caller_cost_is_refused()
    {
        GridModel m = IeeeCases.Case9();
        Assert.Throws<ArgumentException>(() => DcOptimalPowerFlow.Solve(m, new[] { double.NaN, 1.0, 2.0 }));
        Assert.Throws<ArgumentException>(() => DcOptimalPowerFlow.Solve(m, new[] { 1.0, double.PositiveInfinity, 2.0 }, enforceLineLimits: false));
    }

    [Fact]
    public void Bug1037_an_out_of_service_branch_is_never_reported_binding()
    {
        // Branch 1 (4-5) open with a rating below the 1e-3 MW binding tolerance: its zero flow used to read as binding.
        GridModel c9 = IeeeCases.Case9();
        GridModel m = c9.CopyWith(branches: c9.Branches.Select((b, k) => k == 1 ? b with { InService = false, RateAMva = 1e-4 } : b).ToList());
        DcOptimalPowerFlow.DcOpfResult fuel = DcOptimalPowerFlow.Solve(m);
        Assert.DoesNotContain(fuel.BindingLines, b => b.Branch == 1);
        DcOptimalPowerFlow.DcOpfResult costed = DcOptimalPowerFlow.Solve(m, new DcOptimalPowerFlow.DcOpfOptions { UseGeneratorCosts = true });
        Assert.DoesNotContain(costed.BindingLines, b => b.Branch == 1);
    }

    // ------------------------------------------------------------------------------------------------ unit commitment

    private static GridModel CostedCase9()
    {
        GridModel c9 = IeeeCases.Case9();
        return c9.CopyWith(generators: c9.Generators.Select(g => g with { Cost = Poly(0.11, 5.0, 150.0) }).ToList());
    }

    [Fact]
    public void Bug1007_the_column_cap_is_checked_before_the_build()
    {
        GridModel m = CostedCase9();
        var ex = Assert.Throws<ArgumentException>(() => UnitCommitment.Solve(m, new UcOptions { Periods = 100, MaxColumns = 100 }));
        Assert.Contains("exceed the limit of 100", ex.Message, StringComparison.Ordinal);
        Assert.Throws<ArgumentOutOfRangeException>(() => UnitCommitment.Solve(m, new UcOptions { Periods = 1, MaxColumns = 0 }));
    }

    [Fact]
    public void Bug831_a_quadratic_segment_count_above_the_column_cap_is_refused()
    {
        var ex = Assert.Throws<ArgumentException>(() => UnitCommitment.Solve(CostedCase9(), new UcOptions { Periods = 1, QuadraticSegments = 1_000_000 }));
        Assert.Contains("quadratic segments exceed the column limit", ex.Message, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------------ AC-OPF controls

    private static OpfControlSet OneTap(double step) =>
        new(new[] { new OpfTapControl(0, 0.9, 1.1, step) }, Array.Empty<OpfShuntControl>());

    [Fact]
    public void Bug999_a_fixed_control_outside_its_range_is_refused()
    {
        GridModel m = IeeeCases.Case14();
        var opt = new AcOpfExtendedOptions { Objective = AcOpfObjective.Losses, Controls = OneTap(0.0125), FixedControlValues = new[] { 2.0 } };
        var ex = Assert.Throws<ArgumentException>(() => AcOpfExtended.Solve(m, opt));
        Assert.Contains("outside its range", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Bug1001_a_rounding_grid_too_fine_for_an_int_index_is_refused_before_any_solve()
    {
        GridModel m = IeeeCases.Case14();
        var opt = new AcOpfExtendedOptions { Objective = AcOpfObjective.Losses, Controls = OneTap(1e-12) };
        Assert.Throws<InvalidDataException>(() => OpfRounding.Solve(m, opt));
        Assert.Throws<InvalidDataException>(() => OpfRounding.Solve(m, opt, OpfRoundingMode.Neighbours));
    }

    // ------------------------------------------------------------------------------------------------ restoration

    [Fact]
    public void Bug606_restoration_thresholds_must_be_finite_and_ordered()
    {
        GridModel m = IeeeCases.Case9();
        Assert.Throws<ArgumentOutOfRangeException>(() => RestorationSequencer.Evaluate(m, Array.Empty<string>(), vMin: double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => RestorationSequencer.Evaluate(m, Array.Empty<string>(), vMin: 1.1, vMax: 0.9));
        Assert.Throws<ArgumentOutOfRangeException>(() => RestorationSequencer.Evaluate(m, Array.Empty<string>(), qLimitTolMvar: double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => RestorationSequencer.Evaluate(m, Array.Empty<string>(), qLimitTolMvar: -1));
    }

    [Fact]
    public void Bug604_a_branch_name_shared_by_several_branches_is_refused()
    {
        GridModel c9 = IeeeCases.Case9();
        GridModel m = c9.CopyWith(branches: c9.Branches.Select((b, k) => k is 1 or 2 ? b with { Name = "D" } : b).ToList());
        var ex = Assert.Throws<ArgumentException>(() => RestorationSequencer.Evaluate(m, new[] { "D" }));
        Assert.Contains("more than one branch", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Bug462_restoration_reads_a_zip_load_at_its_solved_voltage()
    {
        // 100 MVAr of constant-impedance load at a 1.05 pu slack draws 110.25 MVAr, above the unit's 105 MVAr limit.
        var m = new GridModel
        {
            Name = "bug462",
            BaseMva = 100,
            Buses = new[]
            {
                new Bus(1, BusType.Slack, Qd: 100, Vm: 1.05, Zip: new ZipLoad(Aq: 1, Cq: 0)),
                new Bus(2, BusType.Pq),
            },
            Generators = new[] { new Generator(1, 0, Vg: 1.05, Qmin: -105, Qmax: 105) },
            Branches = new[] { new Branch(1, 2, 0.01, 0.1, Name: "L12", InService: false) },
        };
        RestorationReport rep = RestorationSequencer.Evaluate(m, new[] { "L12" }, 0.90, 1.10);
        RestorationStepResult s = Assert.Single(rep.Steps);
        Assert.True(s.Solved);
        Assert.Contains(1, s.GeneratorsAtReactiveLimit);
        Assert.False(rep.AllFeasible);
    }

    // ------------------------------------------------------------------------------------------------ planning studies

    [Fact]
    public void Bug1265_the_planning_mode_registry_cannot_be_changed()
    {
        Assert.False(PlanningStudyModes.Available is Dictionary<string, IPlanningStudyMode>);
        var asDictionary = (IDictionary<string, IPlanningStudyMode>)PlanningStudyModes.Available;
        Assert.Throws<NotSupportedException>(() => asDictionary.Remove(TransferPlanningStudy.ModeName));
        Assert.True(PlanningStudyModes.Available.ContainsKey(TransferPlanningStudy.ModeName));
    }

    [Fact]
    public void Bug1266_an_interface_name_holding_a_fingerprint_delimiter_is_refused()
    {
        TransferStudyRequest Req(string name) => new([], [], [], 0.9, 1.1, PostFaultRating.RateA, new TransferSearchOptions(100, 10, 1, 50),
            [new TransferInterface(name, [new InterfaceBranch(0, 1, 4)], 100)]);
        foreach (string bad in new[] { "a=b", "a<b", "a,b", "a;b", "a\tb", "a\nb" })
            Assert.Throws<ArgumentException>(() => new TransferPlanningStudy("s", Req(bad)).Canonical());
        Assert.Contains("interfaces\tB6=", new TransferPlanningStudy("s", Req("B6")).Canonical(), StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------------ GIC

    private static GridModel TwoSub() => new()
    {
        Name = "gic-two",
        BaseMva = 100,
        Buses = new[]
        {
            new Bus(1, BusType.Slack, BaseKv: 400), new Bus(2, BusType.Pq, BaseKv: 400),
            new Bus(3, BusType.Pq, BaseKv: 20), new Bus(4, BusType.Pq, BaseKv: 20),
        },
        Generators = Array.Empty<Generator>(),
        Branches = new[]
        {
            new Branch(1, 2, 0.001, 0.01),
            new Branch(3, 1, 0, 0.1, IsTransformer: true),
            new Branch(4, 2, 0, 0.1, IsTransformer: true),
        },
    };

    private const string TwoSubFile = """
        { "schema": "gridsim-gic/1",
          "substations": [ { "name": "A", "lat": 50, "lon": 0, "groundOhms": 0.5, "buses": [1, 3] },
                           { "name": "B", "lat": 51, "lon": 0, "groundOhms": 0.5, "buses": [2, 4] } ],
          "transformers": [ { "branch": "3-1", "type": "gsu", "hvWindingOhms": 0.6 },
                            { "branch": "4-2", "type": "gsu", "hvWindingOhms": 0.6 } ],
          "lineOhmsOverride": { "1-2": 3 } }
        """;

    private static GicFile GicTwo() => GicFile.Parse(Encoding.UTF8.GetBytes(TwoSubFile), "bug.json");

    [Fact]
    public void Bug874_a_non_finite_line_distance_override_is_refused()
    {
        var nan = new Dictionary<string, (double, double)> { ["1-2"] = (double.NaN, 0.0) };
        Assert.Throws<InvalidDataException>(() => GicNetwork.Build(TwoSub(), GicTwo(), nan));
        var inf = new Dictionary<string, (double, double)> { ["1-2"] = (100.0, double.PositiveInfinity) };
        Assert.Throws<InvalidDataException>(() => GicNetwork.Build(TwoSub(), GicTwo(), inf));
    }

    [Fact]
    public void Bug1444_an_undefined_transformer_type_or_distance_model_is_refused()
    {
        GicFile f = GicTwo();
        GicFile badType = f with { Transformers = f.Transformers.Select((t, i) => i == 0 ? t with { Type = (GicTransformerType)42 } : t).ToList() };
        Assert.Throws<InvalidDataException>(() => GicNetwork.Build(TwoSub(), badType));
        Assert.Throws<InvalidDataException>(() => GicNetwork.Build(TwoSub(), f with { DistanceModel = (GicDistanceModel)42 }));
    }

    [Fact]
    public void Bug550_a_sweep_step_needing_too_many_directions_is_refused()
    {
        var hundred = new Dictionary<string, (double, double)> { ["1-2"] = (100.0, 0.0) };
        GicNetwork net = GicNetwork.Build(TwoSub(), GicTwo(), hundred);
        Assert.Throws<ArgumentOutOfRangeException>(() => GicSolver.Sweep(net, 1e-300));
        Assert.Throws<ArgumentOutOfRangeException>(() => GicSolver.Sweep(net, 360.0 / GicSolver.MaxSweepDirections / 2));
        Assert.Equal(2, GicSolver.Sweep(net, 90).Count);   // an ordinary step still runs (one entry per transformer)
    }

    // ------------------------------------------------------------------------------------------------ continuation PF

    [Fact]
    public void Bug578_and_959_invalid_continuation_steps_are_refused()
    {
        GridModel m = IeeeCases.Case9();
        Assert.Throws<ArgumentException>(() => ContinuationPowerFlow.MaxLoadability(m, step: -0.25));
        Assert.Throws<ArgumentException>(() => ContinuationPowerFlow.MaxLoadability(m, step: double.NaN));
        Assert.Throws<ArgumentException>(() => ContinuationPowerFlow.MaxLoadability(m, step: double.PositiveInfinity));
        Assert.Throws<ArgumentException>(() => ContinuationPowerFlow.TracePvCurve(m, step: 0.25, minStep: 0.5));
        Assert.Throws<ArgumentException>(() => ContinuationPowerFlow.TracePvCurve(m, step: 0.25, minStep: 0.0));
        Assert.Throws<ArgumentException>(() => ContinuationPowerFlow.MaxLoadability(m, maxSteps: 0));
    }

    // ------------------------------------------------------------------------------------------------ cable rating

    [Fact]
    public void Bug584_cable_sizing_refuses_an_infinite_voltage_or_drop_limit()
    {
        SizingCircuit C(double v, double? vd) => new(20, null, v, 1, 40, 0.8, "copper", "pvc", "X1", 2, null, null, null, vd, null, null);
        Assert.Contains("system voltage must be a finite number", CableSizing.Validate(C(double.PositiveInfinity, null)));
        Assert.Contains("voltage-drop limit must be a finite number", CableSizing.Validate(C(230, double.PositiveInfinity)));
        Assert.Empty(CableSizing.Validate(C(230, 5)));
    }

    [Fact]
    public void Bug587_undefined_cable_rating_enums_are_out_of_scope()
    {
        var cab = new CableConstruction(ConductorMaterial.Copper, 0.0470, 1.0, 23.3, 42.5, 44.5, 50.5, 3.5, 3.5, 2.5, 0.004, 90.0);
        var system = new CableSystem(18.0, 50.0);
        var inst = new BuriedInstallation(0.8, 1.0, 20.0);
        var screen = new ScreenLossInput(0.0, "test");
        IReadOnlyList<string> bad = Iec60287CableRating.ScopeBreaches(new CableRatingRequest("a", cab with { Material = (ConductorMaterial)9 },
            system, inst, screen, null, (RatingSelection)9));
        Assert.Contains(bad, b => b.StartsWith("cable.material 9", StringComparison.Ordinal));
        Assert.Contains(bad, b => b.StartsWith("selection 9", StringComparison.Ordinal));
        Assert.Empty(Iec60287CableRating.ScopeBreaches(new CableRatingRequest("a", cab, system, inst, screen, null, RatingSelection.Calculated)));
    }

    // ------------------------------------------------------------------------------------------------ transfer search

    [Fact]
    public void Bug613_an_unknown_coarse_point_leaves_the_points_above_it_counted_unevaluated()
    {
        static TransferEvaluation E(TransferClass c) => new(c, [], "", null, "F");
        TransferSearchOutcome o = TransferSearch.Run(t => E(t < 25 ? TransferClass.Feasible : TransferClass.Unknown),
            new TransferSearchOptions(100, 10, 0.1, 50, 1));
        Assert.Equal("UnknownAbove", o.Outcome);
        Assert.Equal(3, o.Accounting.CoarseEvaluated);   // 10, 20, 30
        Assert.Equal(7, o.Accounting.CoarseUnevaluated); // 40 .. 100 never evaluated
        Assert.Equal(o.Accounting.CoarsePoints, o.Accounting.CoarseEvaluated + o.Accounting.CoarseUnevaluated);
    }

    // ------------------------------------------------------------------------------------------------ RAS

    [Fact]
    public void Bug1348_resolved_ras_lists_cannot_be_cast_back_and_changed()
    {
        RasSet ras = RasFile.Parse("""
            { "schema": "gridsim-ras/1", "schemes": [ { "name": "N", "arming": [ { "kind": "preVoltageBelow", "bus": 1, "pu": 0.5 } ],
              "triggers": [ { "kind": "notConverged" } ], "actions": [ { "kind": "shedLoad", "bus": 2, "mw": 1 } ] } ] }
            """).Resolve(IeeeCases.Case14());
        Assert.True(ras.Resolved);
        Assert.False(ras.Schemes is List<RasScheme>);
        RasScheme s = Assert.Single(ras.Schemes);
        Assert.False(s.Arming is List<RasCondition>);
        Assert.False(s.Triggers is List<RasCondition>);
        Assert.False(s.Actions is List<RasAction>);
        Assert.Single(s.Actions);
    }

    // ------------------------------------------------------------------------------------------------ sensitivities

    [Fact]
    public void Bug1460_sensitivity_bus_ids_and_types_cannot_be_cast_back_to_arrays()
    {
        GridModel m = IeeeCases.Case9();
        AcSensitivityEngine e = AcSensitivityEngine.Build(m, SolveAc(m));
        Assert.False(e.BusIds is int[]);
        Assert.False(e.Types is BusType[]);
        Assert.Equal(m.Buses.Select(b => b.Id), e.BusIds);
    }

    // ------------------------------------------------------------------------------------------------ arc flash

    [Fact]
    public void Bug1338_an_undefined_electrode_configuration_is_out_of_scope()
    {
        var r = new ArcFlashRequest("x", 0.48, (ElectrodeConfiguration)99, 32.0, 609.6, null, new BoltedFaultInput(20.0, "declared"),
            new ClearingTimeInput(100.0, 100.0, "declared"), 60.0);
        Assert.Contains(Ieee1584ArcFlash.EnvelopeBreaches(r), b => b.StartsWith("configuration 99", StringComparison.Ordinal));
    }

    // ------------------------------------------------------------------------------------------------ Nelder-Mead

    [Fact]
    public void Bug557_a_collapsed_initial_simplex_is_refused()
    {
        static double F(double[] x) => (x[0] - 3) * (x[0] - 3);
        Assert.Throws<ArgumentOutOfRangeException>(() => NelderMead.Minimize(F, new[] { 1.0 }, new NelderMead.Options { InitialStep = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => NelderMead.Minimize(F, new[] { 1.0 }, new NelderMead.Options { InitialStep = double.NaN }));
        // 1 + 1e-20 rounds back to 1: the axis does not move.
        Assert.Throws<ArgumentException>(() => NelderMead.Minimize(F, new[] { 1.0 }, new NelderMead.Options { InitialStep = 1e-20 }));
        NelderMead.Result ok = NelderMead.Minimize(F, new[] { 1.0 });
        Assert.True(ok.Converged);
        Assert.Equal(3.0, ok.X[0], 3);
    }

    // ------------------------------------------------------------------------------------------------ boundaries

    [Fact]
    public void Bug577_a_result_whose_boundary_branch_runs_the_other_way_is_refused()
    {
        GridModel c9 = IeeeCases.Case9();
        var boundary = new Boundary("X", 100, new[] { new BoundaryBranch("B45") });
        GridModel m = c9.CopyWith(branches: c9.Branches.Select((b, k) => k == 1 ? b with { Name = "B45" } : b).ToList(), boundaries: new[] { boundary });
        Assert.Single(BoundaryAnalysis.Evaluate(m, SolveAc(m)));
        GridModel reversed = m.CopyWith(branches: m.Branches.Select((b, k) => k == 1 ? b with { From = b.To, To = b.From } : b).ToList());
        var ex = Assert.Throws<ArgumentException>(() => BoundaryAnalysis.Evaluate(m, SolveAc(reversed)));
        Assert.Contains("not this model's", ex.Message, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------------ pair screen

    [Fact]
    public void Bug915_an_undefined_pair_screen_mode_is_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => PairScreenProblem.Build(IeeeCases.Case9(), (PairScreenMode)9));
    }

    // ------------------------------------------------------------------------------------------------ EMT line study

    [Fact]
    public void Bug1339_undefined_source_and_termination_kinds_are_input_refusals()
    {
        var line = new LossyLineParameters(30_000.0, 0.0, 1e-6, 1.0 / 9e10, 0.0);
        EmtLineStudyRequest Req(LineSource src, LineTermination term) => new(line, 1, src, term, 1e-6, 500e-6, 1, [1], [1]);
        var ok = new LineSource(LineSourceKind.Step, 1000.0);
        var ex = Assert.ThrowsAny<ArgumentException>(() => EmtLineStudyRunner.Run(Req(ok with { Kind = (LineSourceKind)7 }, new LineTermination(LineTerminationKind.Open))));
        Assert.Contains("source.kind 7", ex.Message, StringComparison.Ordinal);
        ex = Assert.ThrowsAny<ArgumentException>(() => EmtLineStudyRunner.Run(Req(ok, new LineTermination((LineTerminationKind)7))));
        Assert.Contains("termination.kind 7", ex.Message, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------------ case editor

    [Fact]
    public void Bug1424_a_tap_or_shift_edit_makes_a_line_a_transformer()
    {
        var ed = new CaseEditor(IeeeCases.Case9());
        Assert.False(ed.Model.Branches[1].IsTransformer);
        Assert.False(ed.Model.Branches[2].IsTransformer);
        string k1 = ed.Elements(ElementKind.Branch).First(e => e.Index == 1).Key;
        string k2 = ed.Elements(ElementKind.Branch).First(e => e.Index == 2).Key;
        string k3 = ed.Elements(ElementKind.Branch).First(e => e.Index == 4).Key;
        ed.Set(ElementKind.Branch, k1, [new("tap", 1.05)]);
        ed.Set(ElementKind.Branch, k2, [new("shift_deg", 5.0)]);
        ed.Set(ElementKind.Branch, k3, [new("tap", 1.0)]);
        Assert.True(ed.Model.Branches[1].IsTransformer);
        Assert.True(ed.Model.Branches[2].IsTransformer);
        Assert.False(ed.Model.Branches[4].IsTransformer);   // a unit ratio leaves a line a line
    }
}
