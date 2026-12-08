using GridSim.Core.Assets;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// #397 final-010 (owner's ruling 2026-11-30): a grid-following class whose droop gain is 0 (the shipped gb-full and
/// gb-synthetic classes carry 0.0) uses the default gain, 2.0 MW/Hz per MW, bit for bit. It used to fall back to full
/// output at 0.5 Hz, which is the default only when the unit's headroom equals its rating. A negative gain is refused.
/// </summary>
public sealed class BugHunt1130DroopDefaultTests
{
    private static AssetClass Gfl(double droopGain) => new(
        "gfl-droop", AssetKind.GridFollowingInverter, "grid-following",
        new Dictionary<string, double> { [AssetParams.DroopGainMwPerHzPerMw] = droopGain },
        new Dictionary<string, AssetClassProvenance>());

    private static double[] Run(AssetClass cls)
    {
        // 100 MW on a 400 MW unit, default headroom 20 % (80 MW): the default gain reaches it at 80 / 800 = 0.1 Hz, the
        // old fallback at 0.5 Hz, so a 0.2 Hz dip tells them apart. 2 s, 20 ms steps.
        var gfl = new GridFollowingInverter(cls, bus: 1, pgMw: 100, ratedMw: 400);
        var p = new double[100];
        for (int k = 0; k < p.Length; k++)
            p[k] = gfl.Update(new AssetStepContext(49.8, 0.0, 0.0, 0.02, k * 0.02)).ActivePowerMw;
        return p;
    }

    [Fact]
    public void Final010_a_droop_gain_of_0_is_the_default_gain_bit_for_bit()
    {
        double[] zero = Run(Gfl(0.0)), dflt = Run(Gfl(2.0));
        for (int k = 0; k < zero.Length; k++)
            Assert.Equal(BitConverter.DoubleToInt64Bits(dflt[k]), BitConverter.DoubleToInt64Bits(zero[k]));
        Assert.True(zero[^1] > 0.0, "the droop leg responds to the dip (ActivePowerMw is the response above the dispatch)");
    }

    [Fact]
    public void Final010_a_negative_droop_gain_is_refused()
    {
        var ex = Assert.Throws<ArgumentException>(() => new GridFollowingInverter(Gfl(-1.0), bus: 1, pgMw: 100, ratedMw: 400));
        Assert.Contains("0 means the default", ex.Message, StringComparison.Ordinal);
    }
}
