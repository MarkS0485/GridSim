using System.Text.RegularExpressions;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// Source contracts for the desktop app's fail-loud and identity rules. The test project does not reference the desktop
/// projects, so, like <see cref="DesktopPresentationSourceContractTests"/>, these read the source and fail if a later
/// edit brings back a pattern that showed an invalid state as valid, keyed a row by a name that repeats, or printed a
/// wrong number. (The checks that read the WPF app's sources went with the WPF app, 2026-11-30.)
/// </summary>
public class DesktopFailLoudPresentationContractTests
{
    /// <summary>The text of the member whose declaration contains <paramref name="signature"/>, brace-matched.</summary>
    private static string Body(string src, string signature)
    {
        int at = src.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(at >= 0, $"not found: {signature}");
        int open = src.IndexOf('{', at);
        int depth = 0;
        for (int i = open; i < src.Length; i++)
        {
            if (src[i] == '{') depth++;
            else if (src[i] == '}' && --depth == 0) return src.Substring(at, i - at + 1);
        }
        throw new InvalidOperationException("unbalanced braces");
    }

    [Fact]
    public void A_settings_file_that_could_not_be_read_is_reported_and_never_overwritten()
    {
        // src/GridSim.Ui/Settings/AppSettings.cs: a settings file that could not be read is reported and never overwritten.
        string src = PresentationConstantsAntiDriftTests.Source("src", "GridSim.Ui", "Settings", "AppSettings.cs");
        Assert.DoesNotContain("catch { /* fall through to defaults */ }", src, StringComparison.Ordinal);
        string save = Body(src, "public void Save()");
        int guard = save.IndexOf("if (LoadProblem is not null)", StringComparison.Ordinal);
        int write = save.IndexOf("File.WriteAllText(", StringComparison.Ordinal);
        Assert.True(guard >= 0 && write > guard, "Save must refuse to write before it writes");
    }

    [Fact]
    public void A_non_converged_frame_is_marked_invalid_on_the_SCADA_register_and_every_tab()
    {
        string scada = PresentationConstantsAntiDriftTests.Source("src", "GridSim.Ui", "Tabs", "Scada", "ScadaModel.cs");
        Assert.Contains("bool solveValid = r.Converged;", scada, StringComparison.Ordinal);
        Assert.Contains("pt.Quality = \"INVALID\";", scada, StringComparison.Ordinal);
        Assert.Contains("POWER FLOW DID NOT CONVERGE", scada, StringComparison.Ordinal);

        // The dashboard's Update is in src/GridSim.Ui/Dashboard/DashboardModel.cs: the invalid-state bool is pinned there.
        string dash = PresentationConstantsAntiDriftTests.Source("src", "GridSim.Ui", "Dashboard", "DashboardModel.cs");
        string update = Body(dash, "public void Update(SimFrame f, IReadOnlyList<BoundaryFlow> boundaries)");
        Assert.Contains("bool converged = f.Result.Converged;", update, StringComparison.Ordinal);
        Assert.Contains("InvalidState = !converged;", update, StringComparison.Ordinal);
        Assert.True(update.IndexOf("bool converged = f.Result.Converged;", StringComparison.Ordinal)
            < update.IndexOf("InvalidState = !converged;", StringComparison.Ordinal), "the flag is set from this frame's converged state");
        Assert.Contains("InvalidState = false;   // the next frame decides again", Body(dash, "public void ResetTimeline()"), StringComparison.Ordinal);
    }

    [Fact]
    public void The_experimental_tab_shows_a_model_failure_and_guards_the_wave_model_on_large_cases()
    {
        string vm = PresentationConstantsAntiDriftTests.Source("src", "GridSim.Ui", "Tabs", "Experimental", "ExperimentalModel.cs");
        string refresh = Body(vm, "private void Refresh(SimFrame f)");
        Assert.Contains("ShowModelFailure(", refresh, StringComparison.Ordinal);
        Assert.DoesNotContain(".Throw();", refresh, StringComparison.Ordinal);   // a throw here faulted an unobserved task
        string compute = Body(vm, "static Computed Compute(SimFrame frame)");
        int guard = compute.IndexOf("bool waveSkipped = model.BusCount > HeavyModelBusLimit;", StringComparison.Ordinal);
        int wave = compute.IndexOf("ContinuumWaveModel.FromSolvedCase(model, r)", StringComparison.Ordinal);
        Assert.True(guard >= 0 && wave > guard, "the bus-count guard must precede the wave model");
    }

    [Fact]
    public void An_overloaded_circuit_always_draws_in_the_red_bucket()
    {
        // The map's colour-bin rule LoadingBucketOf is in src/GridSim.Ui/Schematic/SchematicView.cs, and
        // SchematicView.ApplyState must bucket every rated branch through it (an unrated one is capped below the red
        // bucket). The de-duplication checks below read the desktop map control, where the drawing is.
        string map = PresentationConstantsAntiDriftTests.Source("src", "GridSim.App", "Map", "SchematicControl.cs");
        string view = PresentationConstantsAntiDriftTests.Source("src", "GridSim.Ui", "Schematic", "SchematicView.cs");
        string bucket = Body(view, "public static int LoadingBucketOf(double frac)");
        Assert.Contains("if (!(frac < 1.0)) return LoadingBuckets - 1;", bucket, StringComparison.Ordinal);
        Assert.DoesNotContain("+ 0.5", bucket, StringComparison.Ordinal);   // no rounding across the 1.0 edge
        Assert.DoesNotContain("int LoadingBucketOf(", map, StringComparison.Ordinal);
        Assert.Contains("e.LoadBucket = lf.RatingMva > 0 ? LoadingBucketOf(frac) : Math.Min(LoadingBucketOf(frac), LoadingBuckets - 2);",
            Body(view, "public bool ApplyState(PowerFlowResult result)"), StringComparison.Ordinal);
        // De-duplicated corridors and roundels take their worst member, not the first.
        Assert.DoesNotContain("first edge on a segment wins its colour", map, StringComparison.Ordinal);
        Assert.Contains("BucketSeverity(bkt) > BucketSeverity(drawn.Bucket)", map, StringComparison.Ordinal);
        Assert.Contains("VoltSeverity(ni) > VoltSeverity(shown.NodeIndex)", map, StringComparison.Ordinal);
    }

    [Fact]
    public void Transformer_bushings_show_the_phase_voltage_without_an_invented_imbalance()
    {
        // The drawing is src/GridSim.Ui/Visuals/TransformerSchematicGeometry.cs; the badges are checked by behaviour as well
        // (a 400 kV unit prints 230.9 kV on each of the three HV bushings, never the old V_LL / 3 figure of 133.3 kV, and
        // the nominal phase voltage before the first frame).
        string geo = PresentationConstantsAntiDriftTests.Source("src", "GridSim.Ui", "Visuals", "TransformerSchematicGeometry.cs");
        Assert.Contains("/ Math.Sqrt(3.0)", geo, StringComparison.Ordinal);
        Assert.DoesNotContain("0.003", geo, StringComparison.Ordinal);
        Assert.DoesNotContain("HvKvLive / 3 ", geo, StringComparison.Ordinal);
        System.Globalization.CultureInfo saved = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
            List<string> Badges(GridSim.Ui.Visuals.TransformerSchematicInput input) =>
                GridSim.Ui.Visuals.TransformerSchematicGeometry.Compute(920, 485, input)!.Commands
                    .OfType<GridSim.Ui.Visuals.VisualTextCommand>().Select(t => t.Text).Where(t => t.EndsWith(" kV", StringComparison.Ordinal)).ToList();
            List<string> live = Badges(new GridSim.Ui.Visuals.TransformerSchematicInput { HvKvNom = 400, HvKvLive = 400, LvKvNom = 132, LvKvLive = 132 });
            Assert.Equal(3, live.Count(t => t == "230.9 kV"));
            Assert.Equal(3, live.Count(t => t == "76.2 kV"));
            Assert.DoesNotContain("133.3 kV", live);
            List<string> before = Badges(new GridSim.Ui.Visuals.TransformerSchematicInput { HvKvNom = 400, HvKvLive = 0, LvKvNom = 132 });
            Assert.Equal(3, before.Count(t => t == "230.9 kV"));
            Assert.DoesNotContain("400.0 kV", before);
        }
        finally { System.Globalization.CultureInfo.CurrentCulture = saved; }
    }

    [Fact]
    public void Generator_page_carbon_reads_the_one_carbon_table()
    {
        // src/GridSim.Ui/Assets/Pages/GeneratorPages.cs: the avoided-carbon benchmark must be the table's CCGT figure.
        string gen = PresentationConstantsAntiDriftTests.Source("src", "GridSim.Ui", "Assets", "Pages", "GeneratorPages.cs");
        Assert.Contains("CarbonFactors.CombustionTonnesPerMwh(fi.Name)", gen, StringComparison.Ordinal);
        Assert.Contains("const double ccgtCo2PerMwh = CarbonIntensityTable.CcgtTPerMwh;", gen, StringComparison.Ordinal);
        Assert.DoesNotContain("ccgtCo2PerMwh = 0.35", gen, StringComparison.Ordinal);
        Assert.DoesNotContain("mw * 0.49", gen, StringComparison.Ordinal);
        Assert.DoesNotContain("mw * 0.95", gen, StringComparison.Ordinal);
    }

    [Fact]
    public void Rows_and_lookups_are_keyed_by_index_not_by_a_name_that_repeats()
    {
        // Every file under src/GridSim.Ui/Assets is checked for name-keyed lookups, and the pages must read flows by index
        // and OLTCs through the solver's mapping.
        string uiAssets = string.Concat(Directory.GetFiles(Path.Combine(PresentationConstantsAntiDriftTests.RepoRoot(), "src", "GridSim.Ui", "Assets"), "*.cs", SearchOption.AllDirectories)
            .OrderBy(p => p, StringComparer.Ordinal).Select(File.ReadAllText));
        Assert.DoesNotContain("flowByName", uiAssets, StringComparison.Ordinal);
        Assert.DoesNotContain("oltcByTx", uiAssets, StringComparison.Ordinal);
        Assert.DoesNotContain("m.Oltcs.FirstOrDefault(o => o.Transformer == name)", uiAssets, StringComparison.Ordinal);
        Assert.Contains("LineFlow? f = AssetLookup.FlowAt(r, bi);", PresentationConstantsAntiDriftTests.Source("src", "GridSim.Ui", "Assets", "Pages", "AssetPages.cs"), StringComparison.Ordinal);
        Assert.Contains("int[] map = SteadyStateSolver.MapOltcRecordsToBranches(m);", PresentationConstantsAntiDriftTests.Source("src", "GridSim.Ui", "Assets", "Pages", "TransformerPages.cs"), StringComparison.Ordinal);
        // The HUMAN SCALE model must not key by name, and must key its rows by "index:bus:name".
        string humanScale = PresentationConstantsAntiDriftTests.Source("src", "GridSim.Ui", "Tabs", "HumanScale", "HumanScaleModel.cs");
        Assert.DoesNotContain("_machineByName", humanScale, StringComparison.Ordinal);
        Assert.Contains("mach.Add(($\"{gi}:{g.Bus}:{g.Name}\"", humanScale, StringComparison.Ordinal);
        // The MACHINE model may not key rows by a name.
        string machine = PresentationConstantsAntiDriftTests.Source("src", "GridSim.Ui", "Tabs", "Machine", "MachineModel.cs");
        Assert.DoesNotContain("branchByName", machine, StringComparison.Ordinal);
        Assert.Contains("SteadyStateSolver.MapOltcRecordsToBranches(m)", machine, StringComparison.Ordinal);
        Assert.Contains("Row($\"bus:{b.Id}\"", machine, StringComparison.Ordinal);
        // The SCADA model maps the OLTCs through the solver.
        Assert.Contains("SteadyStateSolver.MapOltcRecordsToBranches(m)",
            PresentationConstantsAntiDriftTests.Source("src", "GridSim.Ui", "Tabs", "Scada", "ScadaModel.cs"), StringComparison.Ordinal);
        // The voltage-band dials are in src/GridSim.Ui/Dashboard/DashboardModel.cs.
        Assert.DoesNotContain("$\"{kv:F0} kV\"", PresentationConstantsAntiDriftTests.Source("src", "GridSim.Ui", "Dashboard", "DashboardModel.cs"), StringComparison.Ordinal);
    }

    [Fact]
    public void Shared_thresholds_replace_local_copies_and_edges_match_the_shared_rules()
    {
        // The local threshold literals are refused in every file under src/GridSim.Ui/Assets, and the landing and
        // interconnector pages must call the shared idle rule and the shared voltage band.
        string uiAssets = string.Concat(Directory.GetFiles(Path.Combine(PresentationConstantsAntiDriftTests.RepoRoot(), "src", "GridSim.Ui", "Assets"), "*.cs", SearchOption.AllDirectories)
            .OrderBy(p => p, StringComparer.Ordinal).Select(File.ReadAllText));
        Assert.DoesNotContain("icNet > 5", uiAssets, StringComparison.Ordinal);
        Assert.DoesNotContain("g.Pg > 5", uiAssets, StringComparison.Ordinal);
        Assert.DoesNotContain("r.Vm[i] < 0.94", uiAssets, StringComparison.Ordinal);
        string uiPages = PresentationConstantsAntiDriftTests.Source("src", "GridSim.Ui", "Assets", "Pages", "AssetPages.cs");
        Assert.Contains("bool icIdle = StatusLampRules.IsIdleInterconnector(icNet);", uiPages, StringComparison.Ordinal);
        Assert.Contains("bool linkIdle = StatusLampRules.IsIdleInterconnector(g.Pg);", uiPages, StringComparison.Ordinal);
        Assert.Contains("if (r.Vm[i] < ScadaThresholds.VoltageBandLowPu || r.Vm[i] > ScadaThresholds.VoltageBandHighPu) outOfBand++;", uiPages, StringComparison.Ordinal);
        // src/GridSim.Ui/Tabs/MachineEngineer/MachineEngineerModel.cs: the LIMIT and NEAR edges are AT OR ABOVE.
        string mech = PresentationConstantsAntiDriftTests.Source("src", "GridSim.Ui", "Tabs", "MachineEngineer", "MachineEngineerModel.cs");
        Assert.Contains("stress >= StressLimitFraction", mech, StringComparison.Ordinal);
        Assert.Contains("stress >= StressNearFraction", mech, StringComparison.Ordinal);
        // src/GridSim.Ui/Tabs/Operator/OperatorModel.cs: the shared lamp rule the subtraction form gave way to is pinned.
        string operatorModel = PresentationConstantsAntiDriftTests.Source("src", "GridSim.Ui", "Tabs", "Operator", "OperatorModel.cs");
        Assert.DoesNotContain("Math.Abs(devHz) > 0.2", operatorModel, StringComparison.Ordinal);
        Assert.Contains("StatusLampRules.IsFrequencyDeviationEvent(f.FrequencyHz, GridSim.Core.Dynamics.FrequencyBands.ForModel(f.Model))",
            operatorModel, StringComparison.Ordinal);
    }
}
