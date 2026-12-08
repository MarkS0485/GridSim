using GridSim.Core.Analysis;
using GridSim.Core.IO;
using GridSim.Core.Model;
using GridSim.Core.Model.Substations;
using Xunit;

namespace GridSim.Tests;

/// <summary>GPT bug hunt, Core/Model batch: GridModel.Validate, the node-breaker model and its projection, the switching
/// scenario, the fuel taxonomy and the impedance correction table refuse (or report) what used to pass silently.</summary>
public class ModelBatchGuardTests
{
    private static bool HasError(GridModel m, string text) =>
        m.Validate().Any(d => d.Severity == ValidationSeverity.Error && d.Message.Contains(text, StringComparison.Ordinal));

    // ---- GridModel.Validate --------------------------------------------------------------------------------------------

    [Fact]
    public void Bug534_a_negative_branch_rating_is_an_error()
    {
        GridModel c9 = IeeeCases.Case9();
        Assert.DoesNotContain(c9.Validate(), d => d.Severity == ValidationSeverity.Error);
        Assert.True(HasError(c9.CopyWith(branches: c9.Branches.Select((b, k) => k == 1 ? b with { RateAMva = -5 } : b).ToArray()), "RateA -5 MVA is negative"));
        Assert.True(HasError(c9.CopyWith(branches: c9.Branches.Select((b, k) => k == 1 ? b with { RateCMva = -1 } : b).ToArray()), "RateC -1 MVA is negative"));
    }

    [Fact]
    public void Bug783_an_undefined_bus_type_is_an_error()
    {
        GridModel c9 = IeeeCases.Case9();
        GridModel bad = c9.CopyWith(buses: c9.Buses.Select((b, k) => k == 4 ? b with { Type = (BusType)7 } : b).ToArray());
        Assert.True(HasError(bad, "type 7 is not Slack, Pv or Pq"));
    }

    [Fact]
    public void Bug169_pmin_above_pmax_is_a_warning()
    {
        GridModel c9 = IeeeCases.Case9();
        GridModel bad = c9.CopyWith(generators: c9.Generators.Select((g, k) => k == 1 ? g with { Pmin = 50, Pmax = 10 } : g).ToArray());
        Assert.Contains(bad.Validate(), d => d.Severity == ValidationSeverity.Warning && d.Message.Contains("Pmin 50 is above its Pmax 10", StringComparison.Ordinal));
        Assert.DoesNotContain(bad.Validate(), d => d.Severity == ValidationSeverity.Error);
    }

    [Fact]
    public void Bug1422_an_out_of_service_generator_with_a_nan_is_an_error()
    {
        GridModel c9 = IeeeCases.Case9();
        GridModel bad = c9.CopyWith(generators: c9.Generators.Append(new Generator(5, double.NaN, Name: "OFF", InService: false)).ToArray());
        Assert.Single(bad.OutOfServiceGenerators);
        Assert.True(HasError(bad, "Out-of-service generator 'OFF' Pg is not a finite number"));
        GridModel nanLimit = c9.CopyWith(generators: c9.Generators.Append(new Generator(5, 0, Qmax: double.NaN, Name: "OFF", InService: false)).ToArray());
        Assert.True(HasError(nanLimit, "Out-of-service generator 'OFF' Qmax is NaN"));
        GridModel fine = c9.CopyWith(generators: c9.Generators.Append(new Generator(5, 0, Name: "OFF", InService: false)).ToArray());
        Assert.DoesNotContain(fine.Validate(), d => d.Severity == ValidationSeverity.Error);
    }

    [Fact]
    public void Bug807_an_svc_initial_susceptance_outside_its_range_is_an_error()
    {
        GridModel c9 = IeeeCases.Case9();
        GridModel ok = c9.CopyWith(staticVarCompensators: new[] { new StaticVarCompensator(5, -20, 20, 0, 0.99, 1.01, "S") });
        Assert.DoesNotContain(ok.Validate(), d => d.Severity == ValidationSeverity.Error);
        Assert.True(HasError(c9.CopyWith(staticVarCompensators: new[] { new StaticVarCompensator(5, -20, 20, 50, 0.99, 1.01, "S") }), "BinitMvar 50 is outside its range"));
        Assert.True(HasError(c9.CopyWith(staticVarCompensators: new[] { new StaticVarCompensator(5, 20, -20, 0, 0.99, 1.01, "S") }), "BminMvar 20 is above its BmaxMvar -20"));
        Assert.True(HasError(c9.CopyWith(staticVarCompensators: new[] { new StaticVarCompensator(5, double.NaN, 20, 0, 0.99, 1.01, "S") }), "must all be finite"));
    }

    [Fact]
    public void Bug777_a_malformed_transformer_flow_control_is_an_error()
    {
        GridModel c9 = IeeeCases.Case9();
        GridModel ok = c9.CopyWith(transformerFlowControls: new[] { new TransformerFlowControl("T", 1, TransformerFlowKind.ActivePower, 0, 10, -20, 20, 0.5) });
        Assert.DoesNotContain(ok.Validate(), d => d.Severity == ValidationSeverity.Error && d.Message.StartsWith("Flow control", StringComparison.Ordinal));
        GridModel bad = c9.CopyWith(transformerFlowControls: new[] { new TransformerFlowControl("T", 1, (TransformerFlowKind)9, double.NaN, 10, 1.1, 0.9, 0) });
        Assert.True(HasError(bad, "its kind 9 is not ReactivePower or ActivePower"));
        Assert.True(HasError(bad, "has flow band NaN to 10"));
        Assert.True(HasError(bad, "has range 1.1 to 0.9"));
        Assert.True(HasError(bad, "has step 0"));
    }

    private static LccConverter Lcc(int bus) => new(bus, 1, 20, 5, 0, 10, 230, 1, 1, 1.1, 0.9, 0.00625);

    private static VscConverter Vsc(int bus, VscDcControl dc) => new(bus, dc, VscAcControl.Voltage, dc == VscDcControl.DcVoltage ? 300 : 20, 1.0, 0, 0, 0, 0, 0, 1.0, 50, -50);

    [Fact]
    public void Bug791_hvdc_control_modes_are_checked()
    {
        GridModel c9 = IeeeCases.Case9();
        GridModel ok = c9.CopyWith(vscLinks: new[] { new VscDcLink("V", 1, Vsc(4, VscDcControl.DcVoltage), Vsc(6, VscDcControl.Power)) });
        Assert.DoesNotContain(ok.Validate(), d => d.Severity == ValidationSeverity.Error && d.Message.StartsWith("VSC", StringComparison.Ordinal));
        Assert.True(HasError(c9.CopyWith(vscLinks: new[] { new VscDcLink("V", 1, Vsc(4, VscDcControl.DcVoltage), Vsc(6, VscDcControl.DcVoltage)) }),
            "VSC DC link V: both converters have DC control DcVoltage"));
        Assert.True(HasError(c9.CopyWith(vscLinks: new[] { new VscDcLink("V", 1, Vsc(4, VscDcControl.DcVoltage), Vsc(6, (VscDcControl)5)) }),
            "the second converter's DC control 5 is not DcVoltage or Power"));
        Assert.True(HasError(c9.CopyWith(lccLinks: new[] { new LccDcLink("L", (LccMode)4, 5, 100, 500, 400, 0, 0.15, Lcc(4), Lcc(6)) }),
            "Two-terminal DC link L: its mode 4 is not Blocked, Power or Current"));
        Assert.True(HasError(c9.CopyWith(mtdcLinks: new[] { new MtdcLink("M", LccMode.Blocked, 4, Array.Empty<MtdcConverter>(), Array.Empty<MtdcDcBus>(), Array.Empty<MtdcDcLine>()) }),
            "Multi-terminal DC link M: its mode Blocked is not Power or Current"));
    }

    // ---- Restoration, impedance tables, fuel taxonomy ------------------------------------------------------------------

    [Fact]
    public void Bug784_restoration_refuses_a_sequenced_branch_with_a_negative_tap()
    {
        GridModel c9 = IeeeCases.Case9();
        GridModel m = c9.CopyWith(branches: c9.Branches.Select((b, k) => k == 0 ? b with { Name = "X", TapRatio = -1, InService = false } : b).ToArray());
        var ex = Assert.Throws<ArgumentException>(() => RestorationSequencer.Evaluate(m, new[] { "X" }));
        Assert.Contains("branch 'X', whose tap ratio -1 is negative", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Bug785_impedance_correction_points_are_copied()
    {
        var points = new List<ImpedanceCorrectionPoint> { new(0.9, 1.1, 0), new(1.1, 0.9, 0) };
        var table = new TapImpedanceCorrection(0.01, 0.1, 1.0, points);
        (double r0, double x0) = table.At(1.0);
        points[0] = new ImpedanceCorrectionPoint(0.9, 100, 0);
        points.Add(new ImpedanceCorrectionPoint(2.0, 50, 0));
        Assert.Equal(2, table.Points.Count);
        Assert.IsNotType<List<ImpedanceCorrectionPoint>>(table.Points);
        Assert.False(table.Points is ImpedanceCorrectionPoint[]);
        (double r1, double x1) = table.At(1.0);
        Assert.Equal(BitConverter.DoubleToInt64Bits(r0), BitConverter.DoubleToInt64Bits(r1));
        Assert.Equal(BitConverter.DoubleToInt64Bits(x0), BitConverter.DoubleToInt64Bits(x1));
        TapImpedanceCorrection replaced = table with { Points = points };
        points.Clear();
        Assert.Equal(3, replaced.Points.Count);
    }

    [Fact]
    public void Bug732_the_fuel_tables_cannot_be_cast_back_to_arrays()
    {
        Assert.False(FuelTypes.Keywords is FuelKeyword[]);
        Assert.False(FuelTypes.Keywords is IList<FuelKeyword> { IsReadOnly: false });
        foreach (FuelKeyword k in FuelTypes.Keywords)
        {
            Assert.False(k.Readers is FuelReader[]);
            Assert.False(k.Readers is IList<FuelReader> { IsReadOnly: false });
        }
        Assert.Equal(FuelKind.Ccgt, FuelTypes.Classify("CCGT", FuelReader.Gda));
    }

    // ---- node-breaker model ----------------------------------------------------------------------------------------------

    /// <summary>One substation, one 132 kV level, nodes A, B, C (no switches): G slack on A, line A-B, load on B and C,
    /// transformer B-C. Each piece can be replaced.</summary>
    private static SubstationModel Nb(NbLine? line = null, NbTransformer? tx = null, IReadOnlyList<NbLoad>? loads = null,
        IReadOnlyList<NbGenerator>? gens = null, NbTransformer3W? t3 = null, double baseMva = 100, double hz = 50)
    {
        string[] nodes = t3 is null ? new[] { "A", "B", "C" } : new[] { "A", "B", "C", "D" };
        return new SubstationModel
        {
            BaseMva = baseMva,
            FrequencyHz = hz,
            Substations = new[] { new Substation("S", null, new[] { new VoltageLevel("V", 132) }, Array.Empty<SubstationBay>(),
                nodes.Select(n => new ConnectivityNode(n, "V")).ToArray(), Array.Empty<NbSwitch>()) },
            Lines = new[] { line ?? new NbLine("LN", "A", "B", 0.01, 0.1) },
            Transformers = new[] { tx ?? new NbTransformer("TX", "B", "C", 0.01, 0.1) },
            Loads = loads ?? new[] { new NbLoad("LB", "B", 10), new NbLoad("LC", "C", 5) },
            Generators = gens ?? new[] { new NbGenerator("G", "A", 15, Slack: true) },
            Transformers3W = t3 is null ? Array.Empty<NbTransformer3W>() : new[] { t3 },
        };
    }

    [Fact]
    public void The_plain_fixture_projects()
    {
        SubstationProjectionResult r = SubstationProjection.Project(Nb(), new Dictionary<string, bool>());
        Assert.Equal(3, r.Model.Buses.Count);
        Assert.Empty(r.Warnings);
    }

    [Fact]
    public void Bug723_bug1057_bug1275_bug728_node_breaker_numbers_are_checked()
    {
        Assert.Contains(Nb(tx: new NbTransformer("TX", "B", "C", 0.01, 0.1, TapRatio: 0)).Problems(), p => p.Contains("tap ratio of 0", StringComparison.Ordinal));
        Assert.Contains(Nb(line: new NbLine("LN", "A", "B", -0.01, 0.1)).Problems(), p => p.Contains("line 'LN' has a negative resistance", StringComparison.Ordinal));
        Assert.Contains(Nb(tx: new NbTransformer("TX", "B", "C", -0.01, 0.1)).Problems(), p => p.Contains("transformer 'TX' has a negative resistance", StringComparison.Ordinal));
        Assert.Contains(Nb(line: new NbLine("LN", "A", "B", 0.01, 0.1, RateAMva: -5)).Problems(), p => p.Contains("line 'LN' has a negative rating", StringComparison.Ordinal));
        Assert.Contains(Nb(tx: new NbTransformer("TX", "B", "C", 0.01, 0.1, RateAMva: -5)).Problems(), p => p.Contains("transformer 'TX' has a negative rating", StringComparison.Ordinal));
        Assert.Contains(Nb(hz: 0).Problems(), p => p.Contains("nominal frequency", StringComparison.Ordinal));
        Assert.Contains(Nb(hz: double.NaN).Problems(), p => p.Contains("nominal frequency", StringComparison.Ordinal));
        Assert.Empty(Nb().Problems());
    }

    [Fact]
    public void Bug1274_an_undefined_switch_kind_is_refused()
    {
        SubstationModel m = Nb();
        Substation s = m.Substations[0];
        SubstationModel bad = m.WithSubstations(new[] { s with { Switches = new[] { new NbSwitch("SW", (SwitchKind)9, "A", "B", false) } } });
        Assert.Contains(bad.Problems(), p => p.Contains("switch 'SW' has kind 9", StringComparison.Ordinal));
        Assert.Throws<SubstationTopologyException>(() => SubstationProjection.Project(bad, new Dictionary<string, bool> { ["SW"] = false }));
    }

    private static NbTransformer3W T3(double r, double b = 0) =>
        new("T3", "B", "C", "D", r, 0.1, r, 0.2, r, 0.15, b);

    [Fact]
    public void Bug870_bug1437_three_winding_overflow_is_refused()
    {
        var loads = new[] { new NbLoad("LB", "B", 10), new NbLoad("LC", "C", 5), new NbLoad("LD", "D", 5) };
        Assert.Empty(Nb(t3: T3(0.01), loads: loads).Problems());
        Assert.Contains(Nb(t3: T3(1.2e308), loads: loads).Problems(), p => p.Contains("star impedance is not a finite number", StringComparison.Ordinal));
        SubstationModel big = Nb(t3: T3(0.01, b: 1e200), loads: loads, baseMva: 1e200);
        Assert.Empty(big.Problems());
        var ex = Assert.Throws<SubstationTopologyException>(() => SubstationProjection.Project(big, new Dictionary<string, bool>()));
        Assert.Contains(ex.Problems, p => p.Contains("T3 star point", StringComparison.Ordinal) && p.Contains("shunt MVAr", StringComparison.Ordinal));
    }

    [Fact]
    public void Bug1439_an_overflowing_demand_sum_is_refused()
    {
        SubstationModel m = Nb(loads: new[] { new NbLoad("LB", "B", 1e308), new NbLoad("LB2", "B", 1e308), new NbLoad("LC", "C", 5) });
        Assert.Empty(m.Problems());
        var ex = Assert.Throws<SubstationTopologyException>(() => SubstationProjection.Project(m, new Dictionary<string, bool>()));
        Assert.Contains(ex.Problems, p => p.Contains("the demand total is not a finite number", StringComparison.Ordinal));
        Assert.Contains(ex.Problems, p => p.Contains("its load MW is not a finite number", StringComparison.Ordinal));
    }

    [Fact]
    public void Bug1052_undefined_projection_options_are_refused()
    {
        SubstationModel m = Nb();
        var states = new Dictionary<string, bool>();
        Assert.Throws<ArgumentException>(() => SubstationProjection.Project(m, states, new SubstationProjectionOptions(Numbering: (BusNumbering)5)));
        Assert.Throws<ArgumentException>(() => SubstationProjection.Project(m, states, new SubstationProjectionOptions(Unspecified: (UnspecifiedStatePolicy)5)));
    }

    [Fact]
    public void Bug735_a_slack_bus_holds_its_slack_units_voltage_target()
    {
        // "A1" sorts before "Z", so the first unit on the bus is the non-slack one.
        SubstationModel m = Nb(gens: new[] { new NbGenerator("A1", "A", 5, Vg: 1.05), new NbGenerator("Z", "A", 10, Vg: 1.02, Slack: true) });
        SubstationProjectionResult r = SubstationProjection.Project(m, new Dictionary<string, bool>());
        Bus a = r.Model.Buses.Single(b => b.Type == BusType.Slack);
        Assert.Equal(1.02, a.Vm);
        Assert.Contains(r.Warnings, w => w.Contains("ask for different voltage targets", StringComparison.Ordinal));

        // Equal targets: no warning, the same bus as before.
        SubstationModel same = Nb(gens: new[] { new NbGenerator("A1", "A", 5, Vg: 1.02), new NbGenerator("Z", "A", 10, Vg: 1.02, Slack: true) });
        SubstationProjectionResult rs = SubstationProjection.Project(same, new Dictionary<string, bool>());
        Assert.Equal(1.02, rs.Model.Buses.Single(b => b.Type == BusType.Slack).Vm);
        Assert.Empty(rs.Warnings);
    }

    // ---- switching scenario ---------------------------------------------------------------------------------------------

    /// <summary>Nodes "A", "A+B", "B+C" and "C" (ordinal order), a load on each; S1 joins A+B and C, S2 joins A and B+C.
    /// The groups {A+B, C} and {A, B+C} both print as "A+B+C".</summary>
    private static SubstationModel PlusNodes()
    {
        string[] nodes = { "A", "A+B", "B+C", "C" };
        return new SubstationModel
        {
            Substations = new[] { new Substation("S", null, new[] { new VoltageLevel("V", 11) }, Array.Empty<SubstationBay>(),
                nodes.Select(n => new ConnectivityNode(n, "V")).ToArray(),
                new[] { new NbSwitch("S1", SwitchKind.Breaker, "A+B", "C", false), new NbSwitch("S2", SwitchKind.Breaker, "A", "B+C", true) }) },
            Loads = nodes.Select((n, i) => new NbLoad("L" + i.ToString(System.Globalization.CultureInfo.InvariantCulture), n, 1)).ToArray(),
        };
    }

    [Fact]
    public void Bug727_group_deltas_are_not_fooled_by_a_plus_in_a_node_id()
    {
        SubstationModel m = PlusNodes();
        var initial = new Dictionary<string, bool> { ["S1"] = false, ["S2"] = true };
        IReadOnlyList<SwitchingStep> steps = SwitchingScenario.Run(m, initial, new[] { new SwitchingAction("S2", SwitchAction.Close) });
        SwitchingStep s = steps[1];
        Assert.True(s.Changed);
        Assert.Equal(new[] { "A", "B+C" }, s.GroupsRemoved);
        Assert.Equal(new[] { "A+B+C" }, s.GroupsAdded);
    }

    [Fact]
    public void Bug737_an_undefined_switch_action_is_refused()
    {
        SubstationModel m = PlusNodes();
        var initial = new Dictionary<string, bool> { ["S1"] = false, ["S2"] = true };
        var ex = Assert.Throws<SubstationTopologyException>(() => SwitchingScenario.Run(m, initial, new[] { new SwitchingAction("S2", (SwitchAction)3) }));
        Assert.Contains("neither Open nor Close", ex.Message, StringComparison.Ordinal);
    }
}
