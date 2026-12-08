using GridSim.Core.IO;
using GridSim.Core.Model;
using GridSim.Core.PowerFlow;
using GridSim.Core.Protection;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// Bug #152: <see cref="ProtectionSettings"/> are checked in one place (<see cref="ProtectionSettings.Validate"/>) and every
/// entry point that accepts settings runs the check before any work. A non-finite setting, a pickup, time multiplier or
/// time constant of 0 or below, and zone reaches that decrease are refused naming the setting; a per-asset override is
/// named by its asset. The default settings and every setting an existing test passes still validate.
/// </summary>
public class Bug152ProtectionSettingsValidationTests
{
    private static ProtectionSettings Bad(string name) => name switch
    {
        "TimeOcMultiple" => new ProtectionSettings { TimeOcMultiple = 0 },
        "TimeOcTms" => new ProtectionSettings { TimeOcTms = -0.1 },
        "ThermalTimeConstantS" => new ProtectionSettings { ThermalTimeConstantS = -900 },
        "UnderVoltagePu" => new ProtectionSettings { UnderVoltagePu = double.NaN },
        "InstantaneousOcMultiple" => new ProtectionSettings { InstantaneousOcMultiple = double.PositiveInfinity },
        "EarthFaultTms" => new ProtectionSettings { EarthFaultTms = 0 },
        "DistanceZone2TimeS" => new ProtectionSettings { DistanceZone2TimeS = -0.3 },
        "DistanceAngleWindowDeg" => new ProtectionSettings { DistanceAngleWindowDeg = 0 },
        "zone reaches" => new ProtectionSettings { DistanceZone1Reach = 0.8, DistanceZone2Reach = 0.7 },
        _ => throw new ArgumentOutOfRangeException(nameof(name)),
    };

    [Fact]
    public void The_default_settings_and_the_settings_existing_callers_pass_validate()
    {
        new ProtectionSettings().Validate();
        // The library may squeeze the voltage band (ProtectionAssessmentTests) and disable the 21N release with a
        // fraction above 1 (Doc4ProtectionIec60909Tests); neither is refused.
        new ProtectionSettings { UnderVoltagePu = 1.06, OverVoltagePu = 0.94 }.Validate();
        new ProtectionSettings { EarthDistanceResidualReleaseFraction = 3.1 }.Validate();
        new ProtectionSettings { UnderFrequencyHz = 57.0, OverFrequencyHz = 61.8, SettingsNominalHz = 60.0 }.Validate();
        new ProtectionSettings { PerAsset = new Dictionary<string, ProtectionSettings> { ["CRITICAL"] = new ProtectionSettings { ThermalPickupFraction = 1.5 } } }.Validate();
    }

    [Theory]
    [InlineData("TimeOcMultiple")]
    [InlineData("TimeOcTms")]
    [InlineData("ThermalTimeConstantS")]
    [InlineData("UnderVoltagePu")]
    [InlineData("InstantaneousOcMultiple")]
    [InlineData("EarthFaultTms")]
    [InlineData("DistanceZone2TimeS")]
    [InlineData("DistanceAngleWindowDeg")]
    [InlineData("zone reaches")]
    public void A_non_physical_setting_is_refused_naming_it(string name)
    {
        ArgumentException ex = Assert.Throws<ArgumentException>(() => Bad(name).Validate());
        Assert.StartsWith("Protection settings: ", ex.Message, StringComparison.Ordinal);
        Assert.Contains(name == "zone reaches" ? "DistanceZone2Reach 0.7" : name, ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_bad_per_asset_override_is_refused_naming_its_asset()
    {
        var s = new ProtectionSettings
        {
            PerAsset = new Dictionary<string, ProtectionSettings> { ["Line 7"] = new ProtectionSettings { TimeOcTms = -0.05 } },
        };
        ArgumentException ex = Assert.Throws<ArgumentException>(() => s.Validate());
        Assert.Contains("(per-asset override for 'Line 7')", ex.Message, StringComparison.Ordinal);
        Assert.Contains("TimeOcTms", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Every_entry_point_refuses_bad_settings_before_any_work()
    {
        GridModel m = IeeeCases.Case14();
        PowerFlowResult r = new NewtonRaphsonPowerFlow().Solve(m);
        Assert.True(r.Converged);
        ProtectionSettings bad = Bad("TimeOcMultiple");
        int faultBus = m.Buses[0].Id;

        Assert.Contains("TimeOcMultiple", Assert.Throws<ArgumentException>(() => ProtectionAssessment.Assess(m, r, bad)).Message, StringComparison.Ordinal);
        Assert.Contains("TimeOcMultiple", Assert.Throws<ArgumentException>(() =>
            ProtectionAssessment.AssessTrajectory(new ProtectionTrajectory(0.5, 49.8, 50.0), bad)).Message, StringComparison.Ordinal);
        Assert.Contains("TimeOcMultiple", Assert.Throws<ArgumentException>(() =>
            ProtectionAssessment.AssessThreePhaseFault(m, r, faultBus, 0.0, bad)).Message, StringComparison.Ordinal);
        Assert.Contains("TimeOcMultiple", Assert.Throws<ArgumentException>(() =>
            ProtectionAssessment.AssessUnbalancedFault(m, r, faultBus, FaultType.SingleLineToGround, 0.0, bad)).Message, StringComparison.Ordinal);
        Assert.Contains("TimeOcMultiple", Assert.Throws<ArgumentException>(() => ProtectionCascade.Simulate(m, r, bad)).Message, StringComparison.Ordinal);

        // The defaults are unchanged: the same calls with no settings run.
        Assert.NotEmpty(ProtectionAssessment.Assess(m, r).Verdicts);
    }
}
