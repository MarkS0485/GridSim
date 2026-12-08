using System.Security.Cryptography;
using GridSim.Core;
using GridSim.Core.Licensing;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// R5 (#421, November 2026): licence expiry no longer trusts the local clock alone. The gate takes "today" as the later
/// of the clock and a trusted floor: the date of the commit the build was made from, and the latest date this install has
/// seen while a key was in use (a high-water mark kept beside the licence file). Setting the clock back therefore no
/// longer revives an expired key, as long as the mark file is kept. Everything is offline: nothing is fetched. Every test
/// is new; every file is in a temporary folder of its own (never the machine's real licence folder).
/// </summary>
public sealed class LicenceClockTests
{
    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

    private static Entitlement Unlimited(DateOnly issued, DateOnly expires) =>
        new("a@example.com", "Example Ltd", LicenceTier.CommercialDeployment, 0, issued, expires, "r5clock");

    private static string TempFolder()
    {
        string d = TestTemp.Under("gridsim-r5-licence-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(d);
        return d;
    }

    [Fact]
    public void R5_421_a_floor_later_than_the_clock_expires_a_key_the_clock_would_still_honour()
    {
        // The hole: the clock set back to before the expiry day made an expired key apply again.
        var gate = new LicenceGate(Unlimited(Today.AddDays(-30), Today.AddDays(10)), null, BuildInfo.MajorVersion, Today.AddDays(20));
        Assert.False(gate.Entitlement.IsExpired);          // the clock alone says valid
        Assert.True(gate.IsExpired);                        // the gate does not
        Assert.Equal(Today.AddDays(20), gate.Today);
        Assert.True(gate.FreeRulesApply);
        Assert.True(gate.Check(Entitlement.FreeBusLimit, bundled: false).Allowed);
        GateResult over = gate.Check(Entitlement.FreeBusLimit + 1, bundled: false);
        Assert.False(over.Allowed);
        Assert.Contains("expired on", over.Message, StringComparison.Ordinal);
        Assert.Contains("behind", over.Message, StringComparison.Ordinal);
        Assert.Contains($"{Today.AddDays(20):yyyy-MM-dd}", over.Message, StringComparison.Ordinal);
        Assert.Contains("EXPIRED", gate.Describe(), StringComparison.Ordinal);
    }

    [Fact]
    public void R5_421_a_floor_at_or_before_the_clock_changes_nothing()
    {
        foreach (DateOnly floor in new[] { DateOnly.MinValue, Today.AddDays(-400), Today })
        {
            var gate = new LicenceGate(Unlimited(Today.AddDays(-30), Today.AddDays(10)), null, BuildInfo.MajorVersion, floor);
            Assert.Equal(Today, gate.Today);
            Assert.False(gate.IsExpired);
            Assert.False(gate.IsNotYetValid);
            Assert.True(gate.Check(50_000, bundled: false).Allowed);
            Assert.DoesNotContain("behind", gate.Describe(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void R5_421_the_public_constructor_uses_the_build_floor_which_never_passes_the_real_clock()
    {
        var gate = new LicenceGate(Unlimited(Today.AddDays(-30), Today.AddDays(10)));
        Assert.True(gate.TrustedFloor <= Today, $"floor {gate.TrustedFloor} is after today {Today}");
        Assert.Equal(Today, gate.Today);
        Assert.False(gate.IsExpired);
    }

    [Fact]
    public void R5_421_the_build_records_the_date_of_its_source_commit()
    {
        DateOnly? source = LicenceClock.SourceDate;
        Assert.NotNull(source);
        Assert.InRange(source!.Value, new DateOnly(2026, 1, 1), Today);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not a date")]
    [InlineData("2026-13-40")]
    [InlineData("'git' is not recognized")]
    public void R5_421_an_unreadable_source_date_is_no_floor(string? value)
        => Assert.Null(LicenceClock.ParseDate(value));

    [Fact]
    public void R5_421_the_mark_only_ever_moves_forward()
    {
        string mark = Path.Combine(TempFolder(), LicenceClock.MarkFileName);
        Assert.Null(LicenceClock.ReadMark(mark));
        LicenceClock.AdvanceMark(mark, new DateOnly(2026, 11, 20));
        Assert.Equal(new DateOnly(2026, 11, 20), LicenceClock.ReadMark(mark));
        LicenceClock.AdvanceMark(mark, new DateOnly(2026, 11, 1));      // the clock set back: the mark stays
        Assert.Equal(new DateOnly(2026, 11, 20), LicenceClock.ReadMark(mark));
        LicenceClock.AdvanceMark(mark, new DateOnly(2026, 11, 25));
        Assert.Equal(new DateOnly(2026, 11, 25), LicenceClock.ReadMark(mark));
    }

    [Fact]
    public void R5_421_a_damaged_or_unwritable_mark_never_stops_the_program()
    {
        string folder = TempFolder();
        string mark = Path.Combine(folder, LicenceClock.MarkFileName);
        File.WriteAllText(mark, "garbage");
        Assert.Null(LicenceClock.ReadMark(mark));
        LicenceClock.AdvanceMark(mark, new DateOnly(2026, 11, 20));     // a damaged mark is replaced
        Assert.Equal(new DateOnly(2026, 11, 20), LicenceClock.ReadMark(mark));
        // A folder in place of the file: reads as no mark, and an advance is skipped without throwing.
        string asFolder = Path.Combine(folder, "folder-mark");
        Directory.CreateDirectory(asFolder);
        Assert.Null(LicenceClock.ReadMark(asFolder));
        LicenceClock.AdvanceMark(asFolder, new DateOnly(2026, 11, 20));
    }

    [Fact]
    public void R5_421_resolving_a_key_advances_the_mark_and_a_mark_ahead_of_the_clock_expires_it()
    {
        using ECDsa signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string token = LicenceKey.Encode(Unlimited(Today.AddDays(-30), Today.AddDays(10)), signer);

        // First use: the key applies and the mark records today.
        string mark = Path.Combine(TempFolder(), LicenceClock.MarkFileName);
        LicenceGate first = LicenceGate.Resolve(token, null, null, signer, BuildInfo.MajorVersion, mark);
        Assert.False(first.IsExpired);
        Assert.Equal(Today, LicenceClock.ReadMark(mark));

        // The install has seen a date past the expiry (the real date then), and the clock is now set back: still expired.
        File.WriteAllText(mark, $"{Today.AddDays(20):yyyy-MM-dd}\n");
        LicenceGate later = LicenceGate.Resolve(token, null, null, signer, BuildInfo.MajorVersion, mark);
        Assert.NotSame(Entitlement.FreeDefault, later.Entitlement);    // the key is still the one in use
        Assert.True(later.IsExpired);
        Assert.False(later.Check(Entitlement.FreeBusLimit + 1, bundled: false).Allowed);
        Assert.Equal(Today.AddDays(20), LicenceClock.ReadMark(mark));   // never moved back
    }

    [Fact]
    public void R5_421_the_free_tier_writes_no_mark()
    {
        string mark = Path.Combine(TempFolder(), LicenceClock.MarkFileName);
        using ECDsa signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        LicenceGate free = LicenceGate.Resolve(null, null, null, signer, BuildInfo.MajorVersion, mark);
        Assert.Same(Entitlement.FreeDefault, free.Entitlement);
        Assert.False(File.Exists(mark));
    }

    [Fact]
    public void R5_421_the_mark_lives_beside_the_licence_file()
        => Assert.Equal(Path.Combine(Path.GetDirectoryName(Path.GetFullPath("x/licence.gridsim"))!, LicenceClock.MarkFileName),
            LicenceClock.MarkFilePathFor(Path.GetFullPath("x/licence.gridsim")));
}
