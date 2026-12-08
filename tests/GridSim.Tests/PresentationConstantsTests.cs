using System.Text.RegularExpressions;
using GridSim.Core.Presentation;
using GridSim.Web.Projection;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// N023: the presentation constants the web and desktop apps share live once, in Core
/// <see cref="PresentationConstants"/>. Pins each value to the literal both old copies carried (moved, not changed),
/// and checks both surfaces refer to the Core copy instead of holding their own.
/// </summary>
public sealed class PresentationConstantsTests
{
    [Fact]
    public void Core_values_are_the_literals_both_copies_carried()
    {
        Assert.Equal(2000.0, PresentationConstants.UnratedBranchNominalMw);
        Assert.Equal(1500, PresentationConstants.HeavyModelBusLimit);
        Assert.Equal(0.05, PresentationConstants.ModeShapeSplitAmplitude);
        Assert.Equal(3000.0, PresentationConstants.TwoPoleSyncRpm);
        Assert.Equal(200.0, PresentationConstants.TorqueNarrativeBandMw);
        Assert.Equal(1e-6, PresentationConstants.VoltageWeightEpsilonMw);
        Assert.Equal(0.01, PresentationConstants.DefaultOltcDeadbandPu);
        Assert.Equal(0.5, PresentationConstants.TapAtLimitStepFraction);
        Assert.Equal(50.0, PresentationConstants.BessInitialSocPct);
        Assert.Equal(0.9, PresentationConstants.LpBladeTipRadiusM);
        Assert.Equal(343.0, PresentationConstants.SpeedOfSoundMs);
        Assert.Equal(1e-4, PresentationConstants.RegenDeadbandHzPerS);
        Assert.Equal(0.40, PresentationConstants.SyncShareModerateFraction);
        Assert.Equal(0.5, PresentationConstants.RampDeadbandMwPerMin);
        Assert.Equal(95.0, PresentationConstants.StressLimitPct);
        Assert.Equal(85.0, PresentationConstants.StressNearPct);
        Assert.Equal(0.95, PresentationConstants.StressLimitFraction);
        Assert.Equal(0.85, PresentationConstants.StressNearFraction);
    }

    [Fact]
    public void Stress_fractions_are_exactly_the_percentages_over_100()
    {
        // Bit-exact: the desktop's fractions and the web's percentages must classify the same stress the same way.
        Assert.Equal(BitConverter.DoubleToInt64Bits(PresentationConstants.StressLimitPct / 100.0),
                     BitConverter.DoubleToInt64Bits(PresentationConstants.StressLimitFraction));
        Assert.Equal(BitConverter.DoubleToInt64Bits(PresentationConstants.StressNearPct / 100.0),
                     BitConverter.DoubleToInt64Bits(PresentationConstants.StressNearFraction));
    }

    [Fact]
    public void Web_names_read_the_core_copy()
    {
        Assert.Equal(PresentationConstants.UnratedBranchNominalMw, PresentationLimits.UnratedBranchNominalMw);
        Assert.Equal(PresentationConstants.HeavyModelBusLimit, PresentationLimits.HeavyModelBusLimit);
        Assert.Equal(PresentationConstants.TwoPoleSyncRpm, PresentationLimits.TwoPoleSyncRpm);
        Assert.Equal(PresentationConstants.StressLimitPct, PresentationLimits.StressLimitPct);
        string src = PresentationConstantsAntiDriftTests.Source("src", "GridSim.Web", "Projection", "PresentationLimits.cs");
        foreach (string n in Shared)
            Assert.Matches(@"public const (?:double|int) " + n + @" = GridSim\.Core\.Presentation\.PresentationConstants\." + n + ";", src);
    }

    private static readonly string[] Shared =
    {
        "UnratedBranchNominalMw", "HeavyModelBusLimit", "ModeShapeSplitAmplitude", "TwoPoleSyncRpm", "TorqueNarrativeBandMw",
        "VoltageWeightEpsilonMw", "DefaultOltcDeadbandPu", "TapAtLimitStepFraction", "BessInitialSocPct", "LpBladeTipRadiusM",
        "SpeedOfSoundMs", "RegenDeadbandHzPerS", "SyncShareModerateFraction", "RampDeadbandMwPerMin", "StressLimitPct", "StressNearPct",
    };

    [Theory]
    [InlineData("Dashboard/DashboardModel.cs", "TwoPoleSyncRpm")]
    [InlineData("Dashboard/DashboardModel.cs", "LowInertiaSyncFraction")]
    [InlineData("Schematic/SchematicView.cs", "UnratedBranchNominalMw")]
    [InlineData("Tabs/Machine/MachineModel.cs", "TwoPoleSyncRpm")]
    [InlineData("Tabs/Machine/MachineModel.cs", "TorqueNarrativeBandMw")]
    [InlineData("Tabs/Machine/MachineModel.cs", "VoltageWeightEpsilonMw")]
    [InlineData("Tabs/Machine/MachineModel.cs", "DefaultOltcDeadbandPu")]
    [InlineData("Tabs/Machine/MachineModel.cs", "TapAtLimitStepFraction")]
    [InlineData("Tabs/Machine/MachineModel.cs", "BessInitialSocPct")]
    [InlineData("Tabs/MachineEngineer/MachineEngineerModel.cs", "RampDeadbandMwPerMin")]
    [InlineData("Tabs/MachineEngineer/MachineEngineerModel.cs", "StressLimitFraction")]
    [InlineData("Tabs/MachineEngineer/MachineEngineerModel.cs", "StressNearFraction")]
    public void Ui_twins_refer_to_core_instead_of_holding_a_literal(string file, string name)
    {
        string src = PresentationConstantsAntiDriftTests.Source("src", "GridSim.Ui", file);
        Match m = Regex.Match(src, @"const\s+(?:double|int)\s+" + Regex.Escape(name) + @"\s*=\s*GridSim\.Core\.Presentation\.(\w+)\.(\w+)\s*;");
        Assert.True(m.Success, $"{file}: {name} does not refer to a GridSim.Core.Presentation constant");
    }

    [Theory]
    // GridSim.Ui file, name
    [InlineData("Tabs/Experimental/ExperimentalModel.cs", "HeavyModelBusLimit")]
    [InlineData("Tabs/Experimental/ExperimentalModel.cs", "ModeShapeSplitAmplitude")]
    [InlineData("Tabs/HumanScale/HumanScaleModel.cs", "TwoPoleSyncRpm")]
    [InlineData("Tabs/HumanScale/HumanScaleModel.cs", "LpBladeTipRadiusM")]
    [InlineData("Tabs/HumanScale/HumanScaleModel.cs", "SpeedOfSoundMs")]
    [InlineData("Tabs/HumanScale/HumanScaleModel.cs", "RegenDeadbandHzPerS")]
    public void Ui_tab_twins_refer_to_core_instead_of_holding_a_literal(string file, string name)
    {
        string src = PresentationConstantsAntiDriftTests.Source("src", "GridSim.Ui", file);
        Match m = Regex.Match(src, @"const\s+(?:double|int)\s+" + Regex.Escape(name) + @"\s*=\s*GridSim\.Core\.Presentation\.(\w+)\.(\w+)\s*;");
        Assert.True(m.Success, $"{file}: {name} does not refer to a GridSim.Core.Presentation constant");
    }
}
