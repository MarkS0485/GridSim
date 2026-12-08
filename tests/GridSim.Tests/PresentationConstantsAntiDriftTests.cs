using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using GridSim.Core.Dynamics.Distributed;
using GridSim.Core.PowerFlow;
using GridSim.Core.Presentation;
using GridSim.Gda;
using GridSim.Web.Api;
using GridSim.Web.Components.Visuals;
using GridSim.Web.Projection;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// R199-R213 (October 2026 review, WS13): bare literals in the presentation layer and the GDA build were named. These
/// tests (1) pin every new constant to the literal it replaced, so the naming provably changed no value, and (2) keep
/// the desktop twin's copies equal to the web ones. The test project does not reference the desktop projects, so that
/// side is read from source: <c>const double Name = value;</c>. (The WPF twin went with the WPF app, 2026-11-30.)
/// </summary>
public class PresentationConstantsAntiDriftTests
{
    internal static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "GridSim.slnx"))) dir = dir.Parent;
        Assert.True(dir is not null, $"GridSim.slnx not found above {AppContext.BaseDirectory}");
        return dir!.FullName;
    }

    internal static string Source(params string[] relative)
    {
        string path = Path.Combine(new[] { RepoRoot() }.Concat(relative).ToArray());
        Assert.True(File.Exists(path), $"source not found: {path}");
        return File.ReadAllText(path).Replace("\r\n", "\n");
    }

    /// <summary>The value of <c>const double|int Name = literal;</c> in a source file (fails if absent or not a literal),
    /// or of <c>const double|int Name = GridSim.Core.Presentation.Type.Member;</c>, resolved to that Core constant's
    /// value.</summary>
    private static double AppConst(string file, string name) => ProjectConst("GridSim.App", file, name);

    /// <summary>UI programme 0.2: the same read, in src/GridSim.Ui (the platform-neutral half of the desktop app that
    /// the WPF code is moving into). The rule (a literal, or a reference to a Core presentation constant) is
    /// unchanged.</summary>
    private static double UiConst(string file, string name) => ProjectConst("GridSim.Ui", file, name);

    private static double ProjectConst(string project, string file, string name)
    {
        string src = Source("src", project, file);
        Match m = Regex.Match(src, @"const\s+(?:double|int)\s+" + Regex.Escape(name) + @"\s*=\s*([0-9_.eE+-]+)\s*;");
        if (m.Success) return double.Parse(m.Groups[1].Value.Replace("_", ""), CultureInfo.InvariantCulture);
        // Moved 2026-10 (N023, authorised by Mark's 2026-10-02 best-judgement ruling): before, only a numeric literal
        // was accepted, which REQUIRED the WPF app to keep its own copy of every shared value (the duplication N023
        // removes). The shared constants now live once in GridSim.Core.Presentation and the WPF twins refer to them,
        // so a reference to a Core presentation constant is resolved to its value here; every expected value in this
        // file is unchanged, so the WPF numbers are still pinned exactly as before.
        Match r = Regex.Match(src, @"const\s+(?:double|int)\s+" + Regex.Escape(name) + @"\s*=\s*GridSim\.Core\.Presentation\.(\w+)\.(\w+)\s*;");
        Assert.True(r.Success, $"{file}: no literal constant named {name} and no reference to a GridSim.Core.Presentation constant");
        return CorePresentationConst(r.Groups[1].Value, r.Groups[2].Value);
    }

    /// <summary>The value of a public constant in GridSim.Core.Presentation (fails loud if there is none).</summary>
    internal static double CorePresentationConst(string type, string member)
    {
        Type? t = typeof(PresentationConstants).Assembly.GetType("GridSim.Core.Presentation." + type);
        Assert.True(t is not null, $"no type GridSim.Core.Presentation.{type}");
        FieldInfo? f = t!.GetField(member, BindingFlags.Public | BindingFlags.Static);
        Assert.True(f is not null && f.IsLiteral, $"GridSim.Core.Presentation.{type}.{member} is not a public constant");
        return Convert.ToDouble(f!.GetRawConstantValue(), CultureInfo.InvariantCulture);
    }

    [Fact]
    public void Web_presentation_limits_equal_the_literals_they_replaced()
    {
        Assert.Equal(2000.0, PresentationLimits.UnratedBranchNominalMw);
        Assert.Equal(1500, PresentationLimits.HeavyModelBusLimit);
        Assert.Equal(0.05, PresentationLimits.ModeShapeSplitAmplitude);
        Assert.Equal(3000.0, PresentationLimits.TwoPoleSyncRpm);
        Assert.Equal(200.0, PresentationLimits.TorqueNarrativeBandMw);
        Assert.Equal(1e-6, PresentationLimits.VoltageWeightEpsilonMw);
        Assert.Equal(0.01, PresentationLimits.DefaultOltcDeadbandPu);
        Assert.Equal(0.5, PresentationLimits.TapAtLimitStepFraction);
        Assert.Equal(new[] { 400, 275, 132, 66, 33, 25, 22, 11 }, PresentationLimits.KvTiers);
        Assert.Equal(0.2, PresentationLimits.KvTierSnapTolerance);
        Assert.Equal(50.0, PresentationLimits.BessInitialSocPct);
        Assert.Equal(0.9, PresentationLimits.LpBladeTipRadiusM);
        Assert.Equal(343.0, PresentationLimits.SpeedOfSoundMs);
        Assert.Equal(1e-4, PresentationLimits.RegenDeadbandHzPerS);
        Assert.Equal(0.55, PresentationLimits.SyncShareHealthyFraction);
        Assert.Equal(0.40, PresentationLimits.SyncShareModerateFraction);
        Assert.Equal(0.5, PresentationLimits.IdleInterconnectorMw);
        Assert.Equal(5.0, PresentationLimits.PurchasedTimeGreenS);
        Assert.Equal(2.0, PresentationLimits.PurchasedTimeAmberS);
        Assert.Equal(150.0, PresentationLimits.ImbalancePriceHighGbpPerMwh);
        Assert.Equal(80.0, PresentationLimits.ImbalancePriceWatchGbpPerMwh);
        Assert.Equal(100.0, PresentationLimits.CarbonLowGPerKwh);
        Assert.Equal(250.0, PresentationLimits.CarbonWatchGPerKwh);
        Assert.Equal(1_000_000.0, PresentationLimits.BalancingSpendHighGbp);
        Assert.Equal(250_000.0, PresentationLimits.BalancingSpendWatchGbp);
        Assert.Equal(0.5, PresentationLimits.RampDeadbandMwPerMin);
        Assert.Equal(95.0, PresentationLimits.StressLimitPct);
        Assert.Equal(85.0, PresentationLimits.StressNearPct);
        Assert.Equal(8.0, PresentationLimits.RawDefaultFps);
        Assert.Equal(0.1, PresentationLimits.MinFps);
        Assert.Equal(60.0, PresentationLimits.MaxFps);
        Assert.Equal(TimeSpan.FromSeconds(100), PresentationLimits.MetaFetchTimeout);
        Assert.Equal(2, PresentationLimits.SettlementLagMarginDays);
        Assert.Equal(1e-9, PresentationLimits.MinOmegaRadPerS);
        Assert.Equal(4, PresentationLimits.DefaultCycleWorkerCap);
        // Core constants the web now references instead of its own literals.
        Assert.Equal(10.0, MechanicalThresholds.MinSyncMachineMw);
        Assert.Equal(8.0, EnergyEconomicsConstants.HomeKwhPerDay);
        Assert.Equal(1800.0, CredibleLossBasis.FictionLossMw);
    }

    [Fact]
    public void Rest_oltc_pass_cap_is_the_solvers_own_default()
    {
        MethodInfo solve = typeof(SteadyStateSolver).GetMethod(nameof(SteadyStateSolver.Solve))!;
        ParameterInfo cap = solve.GetParameters().Single(p => p.Name == "maxOltcPasses");
        Assert.Equal(cap.DefaultValue, RestApi.RestOltcPassCap);
        Assert.Equal(25, RestApi.RestOltcPassCap);
    }

    [Fact]
    public void Dominance_text_is_formatted_from_the_configured_threshold()
    {
        // R206: was a hard-coded "10%" beside a configurable threshold.
        Assert.Equal(0.10, new DistributedConfig().DominanceThreshold);
        Assert.Equal("10%", TabProjections.DominanceThresholdText());
    }

    [Theory]
    // GridSim.Ui file, name, web value
    [InlineData("Dashboard/DashboardModel.cs", "TwoPoleSyncRpm", PresentationLimits.TwoPoleSyncRpm)]
    [InlineData("Dashboard/DashboardModel.cs", "LowInertiaSyncFraction", PresentationLimits.SyncShareModerateFraction)]
    [InlineData("Dashboard/DashboardModel.cs", "FrequencyEventBandHz", StatusLamp.FrequencyEventBandHz)]
    [InlineData("Schematic/SchematicView.cs", "UnratedBranchNominalMw", PresentationLimits.UnratedBranchNominalMw)]
    [InlineData("Tabs/Machine/MachineModel.cs", "TwoPoleSyncRpm", PresentationLimits.TwoPoleSyncRpm)]
    [InlineData("Tabs/Machine/MachineModel.cs", "TorqueNarrativeBandMw", PresentationLimits.TorqueNarrativeBandMw)]
    [InlineData("Tabs/Machine/MachineModel.cs", "VoltageWeightEpsilonMw", PresentationLimits.VoltageWeightEpsilonMw)]
    [InlineData("Tabs/Machine/MachineModel.cs", "DefaultOltcDeadbandPu", PresentationLimits.DefaultOltcDeadbandPu)]
    [InlineData("Tabs/Machine/MachineModel.cs", "TapAtLimitStepFraction", PresentationLimits.TapAtLimitStepFraction)]
    [InlineData("Tabs/Machine/MachineModel.cs", "BessInitialSocPct", PresentationLimits.BessInitialSocPct)]
    [InlineData("Tabs/MachineEngineer/MachineEngineerModel.cs", "RampDeadbandMwPerMin", PresentationLimits.RampDeadbandMwPerMin)]
    public void Ui_dashboard_constants_equal_the_web_ones(string file, string name, double webValue)
    {
        Assert.Equal(webValue, UiConst(file, name));
    }

    [Theory]
    // GridSim.Ui file, name, web value
    [InlineData("Tabs/Experimental/ExperimentalModel.cs", "HeavyModelBusLimit", (double)PresentationLimits.HeavyModelBusLimit)]
    [InlineData("Tabs/Experimental/ExperimentalModel.cs", "ModeShapeSplitAmplitude", PresentationLimits.ModeShapeSplitAmplitude)]
    [InlineData("Tabs/HumanScale/HumanScaleModel.cs", "TwoPoleSyncRpm", PresentationLimits.TwoPoleSyncRpm)]
    [InlineData("Tabs/HumanScale/HumanScaleModel.cs", "LpBladeTipRadiusM", PresentationLimits.LpBladeTipRadiusM)]
    [InlineData("Tabs/HumanScale/HumanScaleModel.cs", "SpeedOfSoundMs", PresentationLimits.SpeedOfSoundMs)]
    [InlineData("Tabs/HumanScale/HumanScaleModel.cs", "RegenDeadbandHzPerS", PresentationLimits.RegenDeadbandHzPerS)]
    [InlineData("Tabs/NesoRp1/NesoRp1Model.cs", "PurchasedTimeGreenS", PresentationLimits.PurchasedTimeGreenS)]
    [InlineData("Tabs/NesoRp1/NesoRp1Model.cs", "PurchasedTimeAmberS", PresentationLimits.PurchasedTimeAmberS)]
    public void Ui_tab_constants_equal_the_web_ones(string file, string name, double webValue)
    {
        Assert.Equal(webValue, UiConst(file, name));
    }

    [Fact]
    public void Desktop_stress_bands_are_the_web_percentages_as_fractions()
    {
        Assert.Equal(PresentationLimits.StressLimitPct / 100.0, UiConst("Tabs/MachineEngineer/MachineEngineerModel.cs", "StressLimitFraction"));
        Assert.Equal(PresentationLimits.StressNearPct / 100.0, UiConst("Tabs/MachineEngineer/MachineEngineerModel.cs", "StressNearFraction"));
    }

    [Fact]
    public void Desktop_constants_equal_the_literals_they_replaced()
    {
        // The dashboard constants are in src/GridSim.Ui/Dashboard/DashboardModel.cs.
        Assert.Equal(0.5, UiConst("Dashboard/DashboardModel.cs", "FreqDialFullScaleHz"));
        Assert.Equal(120.0, UiConst("Dashboard/DashboardModel.cs", "FreqDialSweepDeg"));
        Assert.Equal(0.1, UiConst("Dashboard/DashboardModel.cs", "FreqNominalColourBandHz"));
        // The idle-interconnector cut-off is ONE shared value, 0.5 MW (the web's), in Core
        // StatusLampRules.IdleInterconnectorMw (Q10); the dashboard model declares no private copy.
        Assert.Equal(0.5, StatusLampRules.IdleInterconnectorMw);
        Assert.DoesNotMatch(@"const\s+double\s+IdleLinkMw", Source("src", "GridSim.Ui", "Dashboard", "DashboardModel.cs"));
        Assert.Equal(14, UiConst("Dashboard/DashboardModel.cs", "EventLogCapacity"));
        Assert.Equal(12, UiConst("Dashboard/DashboardModel.cs", "AlarmListCapacity"));
        Assert.Equal(2, ProjectConst("GridSim.Ui", "Hosting/BridgeChoices.cs", "StreamFps"));
        Assert.Equal(500.0, ProjectConst("GridSim.Ui", "Hosting/BridgeChoices.cs", "FeasibilityProbeMw"));
        Assert.Equal(0.065, AppConst("MainWindow.axaml.cs", "AnimationMinIntervalS"));
        Assert.Equal(0.2, AppConst("MainWindow.axaml.cs", "AnimationMaxDtS"));
        Assert.Equal(30.0, UiConst("Tabs/MachineEngineer/MachineEngineerModel.cs", "DefaultPeriodMin"));
        Assert.Equal(40.0, UiConst("Tabs/MachineEngineer/MachineEngineerModel.cs", "TorsionalPulseStepMw"));
        Assert.Equal(15.0, UiConst("Tabs/MachineEngineer/MachineEngineerModel.cs", "InertiaProjectionMinutes"));
        Assert.Equal(10.0, UiConst("Tabs/NesoRp1/NesoRp1Model.cs", "PurchasedTimeDisplayCapS"));
        Assert.Equal(0.05, UiConst("Tabs/NesoRp1/NesoRp1Model.cs", "TighteningDeltaS"));
        Assert.Equal(0.5, UiConst("Tabs/NesoRp1/NesoRp1Model.cs", "BoundaryTrendBandPct"));
        Assert.Equal(48, UiConst("Tabs/NesoRp1/NesoRp1Model.cs", "PriceTraceLen"));
        // The map renderer's named constants (the desktop map, src/GridSim.App/Map/SchematicControl.cs).
        Assert.Equal(220, AppConst("Map/SchematicControl.cs", "LabelBudget"));
        Assert.Equal(200.0, AppConst("Map/SchematicControl.cs", "EhvDisplayKv"));
        Assert.Equal(120.0, AppConst("Map/SchematicControl.cs", "DashMwPerUnit"));
        Assert.Equal(0.4, AppConst("Map/SchematicControl.cs", "DashSpeedMin"));
        Assert.Equal(8.0, AppConst("Map/SchematicControl.cs", "DashSpeedMax"));
        Assert.Equal(9.0, AppConst("Map/SchematicControl.cs", "DashPxScale"));
        Assert.Equal(0.016, AppConst("Map/SchematicControl.cs", "AnimDefaultDtS"));
        Assert.Equal(0.25, AppConst("Map/SchematicControl.cs", "AnimMaxDtS"));
        // The two pick tolerances are in src/GridSim.Ui/Schematic/SchematicView.cs.
        Assert.Equal(14.0, UiConst("Schematic/SchematicView.cs", "NodePickRadiusPx"));
        Assert.Equal(8.0, UiConst("Schematic/SchematicView.cs", "BranchPickTolerancePx"));
        // HeavyModelBusLimit is in src/GridSim.Ui/Tabs/Experimental/ExperimentalModel.cs.
        Assert.Equal(1500, UiConst("Tabs/Experimental/ExperimentalModel.cs", "HeavyModelBusLimit"));
    }

    [Fact]
    public void Map_js_mirrors_the_desktop_renderer_constants()
    {
        // map-interop.js carries the same label budget, EHV cut and pick tolerances as the desktop map renderer (R213).
        string js = Source("src", "GridSim.Web", "wwwroot", "js", "map-interop.js");
        double Js(string name)
        {
            Match m = Regex.Match(js, @"const\s+" + name + @"\s*=\s*([0-9.]+)\s*;");
            Assert.True(m.Success, $"map-interop.js: no constant {name}");
            return double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        }
        Assert.Equal(AppConst("Map/SchematicControl.cs", "LabelBudget"), Js("LABEL_BUDGET"));
        Assert.Equal(AppConst("Map/SchematicControl.cs", "EhvDisplayKv"), Js("EHV_DISPLAY_KV"));
        // The desktop pick tolerances are in src/GridSim.Ui/Schematic/SchematicView.cs.
        Assert.Equal(UiConst("Schematic/SchematicView.cs", "NodePickRadiusPx"), Js("NODE_PICK_RADIUS_PX"));
        Assert.Equal(UiConst("Schematic/SchematicView.cs", "BranchPickTolerancePx"), Js("BRANCH_PICK_TOL_PX"));
        Assert.Equal(AppConst("MainWindow.axaml.cs", "AnimationMinIntervalS") * 1000.0, Js("ANIM_MIN_INTERVAL_MS"), 9);
    }

    [Fact]
    public void Gda_build_defaults_equal_the_literals_they_replaced()
    {
        Assert.Equal(0.98, GdaBuildDefaults.DemandPowerFactor);
        Assert.Equal(0.4, GdaBuildDefaults.EmbeddedGenQRatio);
        Assert.Equal(0.0125, GdaBuildDefaults.OltcStepPu);
        Assert.Equal(0.01, GdaBuildDefaults.OltcDeadbandPu);
        Assert.Equal(1e-6, GdaBuildDefaults.DegenerateTransformerXPu);
        Assert.Equal(1e-4, GdaBuildDefaults.MinTransformerXPu);
        Assert.Equal(0.01, GdaBuildDefaults.StarLegFloorFraction);
        Assert.Equal(1e-6, GdaBuildDefaults.StarLegFloorAbs);
        Assert.Equal(100.0, GdaBuildDefaults.TransformerRatingFallbackMva);
        Assert.Equal(132.0, GdaBuildDefaults.DefaultGspKv);
        Assert.Equal(50.0, GdaBuildDefaults.SystemFrequencyHz);
        Assert.Equal(1e-9, GdaBuildDefaults.TieImpedanceThresholdOhm);
        Assert.Equal(1000.0, GdaBuildDefaults.GridInfeedFloorMw);
        Assert.Equal(5.0, GdaBuildDefaults.GridInfeedHeadroomFactor);
        Assert.Equal(GdaBuildDefaults.DefaultGspKv, GdaModelBuilder.ParseGspKv("No voltage here"));
        Assert.Equal(275.0, GdaModelBuilder.ParseGspKv("Somewhere 275kV"));
    }

    [Theory]
    [InlineData("wave", false, true, 7, 6, true)]          // WAVE mode, new tick: push
    [InlineData("wave", false, true, 7, 7, false)]         // already pushed for this tick
    [InlineData("loading", false, true, 7, 6, false)]      // R132: not in WAVE mode: never push
    [InlineData("voltage", false, true, 7, int.MinValue, false)]
    [InlineData("wave", true, true, 7, 6, false)]          // raw backdrop: no solved state
    [InlineData("wave", false, false, 7, 6, false)]        // no field on the frame
    public void Wave_field_is_pushed_only_in_wave_mode_once_per_tick(string mode, bool backdrop, bool hasField, int tick, int pushed, bool expected)
    {
        Assert.Equal(expected, NetworkMap.ShouldPushWaveField(mode, backdrop, hasField, tick, pushed));
    }
}
