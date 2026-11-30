using GridSim.Core.Licensing;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// #66 corerest-003 (owner's ruling 2026-11-30): no key is issued below the free 1,500-bus cap, and a key never denies
/// what the free tier allows. A valid key capped at 1 to 1,499 buses denied models an unlicensed install runs; its cap is
/// now the larger of its own and the free tier's. A key above the free cap is unchanged.
/// </summary>
public sealed class BugHunt1130LicenceCapTests
{
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.UtcNow);

    private static LicenceGate Gate(int busLimit) =>
        new(new Entitlement("u@example.com", "Example", LicenceTier.CommercialDeployment, busLimit, Today, Today.AddDays(365), "cap"));

    [Fact]
    public void Corerest003_a_key_below_the_free_cap_allows_what_the_free_tier_allows()
    {
        LicenceGate gate = Gate(100);
        int free = Entitlement.FreeDefault.BusLimit;
        Assert.True(gate.Check(101, bundled: false).Allowed);     // it was denied: the key's own 100-bus cap
        Assert.True(gate.Check(free, bundled: false).Allowed);
        GateResult over = gate.Check(free + 1, bundled: false);
        Assert.False(over.Allowed);
        Assert.Contains(free.ToString("N0", System.Globalization.CultureInfo.InvariantCulture), over.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Corerest003_a_key_above_the_free_cap_keeps_its_own_cap()
    {
        LicenceGate gate = Gate(5000);
        Assert.True(gate.Check(5000, bundled: false).Allowed);
        Assert.False(gate.Check(5001, bundled: false).Allowed);
    }
}
