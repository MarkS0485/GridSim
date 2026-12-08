using GridSim.Core.Storage;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// #193: PackModel.Step's Peukert SoC-floor cap compared the room with the reference current on the FADED capacity but
/// inverted it on the NOMINAL one (as CellModel.Step applies it), so an aged pack near its floor could draw more than its
/// room and carry the SoC past SocMin within the step. #194: StorageEnvelope.FromPack planned power and cell efficiency
/// on a fresh pack while the energy window used the aged capacity.
/// </summary>
public class AgedPackPlanningTests
{
    [Fact]
    public void An_aged_peukert_pack_near_its_floor_draws_no_more_than_its_room()
    {
        // Lead-acid, 1000 Ah nominal, faded 30% to 700 Ah; 60 s steps. SoC 0.002 above the floor: the room is
        // 0.002 * 3600 * 700 / 60 = 84 A, between the faded reference 0.1 C x 700 = 70 A and the nominal 100 A. Below the
        // nominal reference rate Peukert does not apply (CellModel), so the room IS the current. Before #193 the cap
        // inverted it to ~85.9 A, past the room.
        ChemistryParameters c = BatteryChemistryLibrary.LeadAcid;
        var pack = new PackModel(c, 1, 1, c.SocMin + 0.002, trackAgeing: false);
        pack.Cell.CapacityFade = 0.3;
        double room = 0.002 * 3600.0 * pack.Cell.CapacityAh / 60.0;

        PackStepResult r = pack.Step(1e6, 60.0);
        Assert.True(r.CurrentA <= room * (1 + 1e-12), $"drew {r.CurrentA} A against a room of {room} A");
        // Only the self-discharge of the step (0.03 per 30 days, about 7e-7 here) may take it below the floor.
        Assert.True(pack.Cell.Soc >= c.SocMin - 1e-6, $"SoC {pack.Cell.Soc} below the floor {c.SocMin}");
    }

    [Fact]
    public void An_aged_packs_envelope_plans_the_aged_packs_power()
    {
        ChemistryParameters c = BatteryChemistryLibrary.Lfp;
        var fresh = new PackModel(c, 100, 10, 0.5, trackAgeing: false);
        var aged = new PackModel(c, 100, 10, 0.5, trackAgeing: false);
        aged.Cell.CapacityFade = 0.25;

        StorageEnvelope ef = StorageEnvelope.FromPack(fresh, 1e9, 0.97, 1.0);
        StorageEnvelope ea = StorageEnvelope.FromPack(aged, 1e9, 0.97, 1.0);
        Assert.True(ea.MaxDischargeMw < ef.MaxDischargeMw, $"aged {ea.MaxDischargeMw} MW vs fresh {ef.MaxDischargeMw} MW");
        Assert.True(ea.EnergyMaxMwh < ef.EnergyMaxMwh);

        // A pack with no fade plans exactly what it always did.
        StorageEnvelope e0 = StorageEnvelope.FromPack(new PackModel(c, 100, 10, 0.5, trackAgeing: false), 1e9, 0.97, 1.0);
        Assert.Equal(ef, e0);
    }
}
