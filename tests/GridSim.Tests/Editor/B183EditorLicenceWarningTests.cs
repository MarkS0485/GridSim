using GridSim.Core.IO.Json.CaseEditing;
using GridSim.Core.Licensing;
using GridSim.SchemaEditor;
using Xunit;
using static GridSim.Tests.Editor.CaseSessionTests;
using static GridSim.Tests.Editor.EditorTestSupport;

namespace GridSim.Tests.Editor;

/// <summary>
/// B183 (Mark, 2026-11-29): "You can use the editor without a licence, but if more than 1,500 buses GridSim itself needs
/// a licence; we don't require one for a case editor." Under <see cref="CaseLicenceRule.Warn"/> (the case editor's rule)
/// any case opens, checks and saves with no licence; a user case over the free tier's 1,500 buses gets a WARNING note
/// in the report, never an error, and never changes the --check exit code. Under <see cref="CaseLicenceRule.Refuse"/>
/// (the default, kept by the hosts inside GridSim) nothing changes: CaseSessionTests and SaveGateTests still pin the
/// refusal at open and at save.
/// </summary>
public class B183EditorLicenceWarningTests
{
    /// <summary>The licence an unlicensed install gets: the free tier, 1,500 buses.</summary>
    private static LicenceGate Free() => new(Entitlement.FreeDefault);

    [Fact]
    public void The_warning_starts_above_1500_buses_and_never_for_a_bundled_network()
    {
        Assert.Null(SaveGate.LicenceWarning(1500, bundled: false));
        Assert.Null(SaveGate.LicenceWarning(3539, bundled: true));
        Assert.Equal(
            "WARNING: This case has 1,501 buses. GridSim needs a licence to run cases over 1,500 buses (the case editor does not).",
            SaveGate.LicenceWarning(1501, bundled: false));
    }

    [Fact]
    public void An_unlicensed_editor_opens_checks_and_saves_a_3539_bus_user_case_with_the_warning()
    {
        using var copy = new TempCopy(CaseDir("gb-full"));   // outside data/, so it counts toward a licence
        CaseSession s = CaseSession.OpenV1(copy.Dir, Free(), CaseLicenceRule.Warn);
        Assert.False(s.IsBundled);
        Assert.Equal(3539, s.BusCount);
        string expected = SaveGate.LicenceWarning(3539, bundled: false)!;

        SaveReport check = SaveGate.Run(s, new SaveOptions(CheckOnly: true));
        Assert.Equal(SaveOutcome.CheckPassed, check.Outcome);
        Assert.Empty(check.Errors);
        Assert.Contains(expected, check.Notes);
        Assert.DoesNotContain("within the licence", check.Headline, StringComparison.Ordinal);

        Assert.True(CaseOps.SetField(s, s.Doc("generation.json").Id, "/1", "capacityMva", "9.32").Changed);
        SaveReport save = SaveGate.Run(s, new SaveOptions(ConfirmNewWarnings: true));
        Assert.Equal(SaveOutcome.Saved, save.Outcome);
        Assert.Contains("generation.json", save.FilesWritten);
        Assert.Contains(expected, save.Notes);
        Assert.Contains("9.32", File.ReadAllText(Path.Combine(copy.Dir, "generation.json")), StringComparison.Ordinal);
    }

    [Fact]
    public void The_same_case_under_the_refuse_rule_is_still_refused_at_open()
    {
        using var copy = new TempCopy(CaseDir("gb-full"));
        var ex = Assert.Throws<CaseLicenceDeniedException>(() => CaseSession.OpenV1(copy.Dir, Free()));
        Assert.Contains("3539 buses", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Adding_a_bus_over_a_licence_limit_saves_under_the_warn_rule()
    {
        // SaveGateTests.Adding_a_bus_over_the_licence_limit_is_refused_at_save, under Warn: the same licence, the same
        // edit; the loader's own verdict on a bus with no branch decides, and the licence adds no error.
        using var copy = new TempCopy(CaseDir("uk"));
        CaseSession s = CaseSession.OpenV1(copy.Dir, Limited(20), CaseLicenceRule.Warn);
        Assert.True(CaseOps.DuplicateRecord(s, new RecordRef(s.Doc("buses.json").Id, "", 0)).Changed);
        Assert.Equal(21, s.BusCount);
        SaveReport r = SaveGate.Run(s);
        Assert.DoesNotContain(r.Errors, e => e.Message.StartsWith("licence:", StringComparison.Ordinal));
        Assert.DoesNotContain(r.Notes, n => n.StartsWith(SaveGate.LicenceWarningPrefix, StringComparison.Ordinal));   // 21 <= 1,500
    }

    [Fact]
    public void Console_check_of_a_3539_bus_user_case_with_no_licence_exits_0_and_prints_the_warning()
    {
        using var copy = new TempCopy(CaseDir("gb-full"));
        using var o = new StringWriter();
        using var e = new StringWriter();
        Assert.Equal(0, EntryPoint.Run(new[] { copy.Dir, "--check" }, _ => Free(), o, e));
        string output = o.ToString();
        Assert.StartsWith("CHECK PASSED", output, StringComparison.Ordinal);
        Assert.Contains("  note: " + SaveGate.LicenceWarning(3539, bundled: false), output, StringComparison.Ordinal);
        Assert.Equal("", e.ToString());
    }

    [Fact]
    public void Console_usage_no_longer_lists_licence_under_exit_2()
    {
        Assert.Contains("2 usage, 3 check failed", EntryPoint.Usage, StringComparison.Ordinal);
        Assert.DoesNotContain("usage or licence", EntryPoint.Usage, StringComparison.Ordinal);
    }
}
