using System;
using System.IO;
using GridSim.Core.Licensing;
using GridSim.Core.Presentation.Workbench.Sld;
using GridSim.Ui.Assets.Editing;
using GridSim.Ui.Assets.Index;
using Xunit;

namespace GridSim.Tests.Ui;

/// <summary>
/// Desktop authoring (CaseAuthoring) and the workbench SLD editor follow the case editor's licence rule (B183,
/// CaseLicenceRule.Warn): they never refuse a case on the licence. A user case over the free tier's 1,500 buses opens,
/// edits and saves with the editor's WARNING; a bundled network or a case within the cap gets none. Running such a case
/// is still gated where it runs: the gate itself is unchanged.
/// </summary>
public sealed class AuthoringLicenceWarningTests : IDisposable
{
    private readonly string _dir = TestTemp.Under("gridsim-author-licence-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private static LicenceGate Free() => new(Entitlement.FreeDefault);

    // gb-full (3,539 buses) copied out of the shipped data folder: a user case over the free tier's bus cap.
    private string UserCopyOfGbFull()
    {
        string src = Path.Combine(CliProcess.Root(), "data", "gb-full");
        string dst = Path.Combine(_dir, "my-gb-full");
        Directory.CreateDirectory(dst);
        foreach (string f in Directory.EnumerateFiles(src, "*.json", SearchOption.TopDirectoryOnly))
            File.Copy(f, Path.Combine(dst, Path.GetFileName(f)));
        return dst;
    }

    [Fact]
    public void Authoring_opens_a_user_case_over_the_free_bus_cap_with_the_case_editors_warning()
    {
        string dir = UserCopyOfGbFull();
        CaseAuthoring a = CaseAuthoring.Open(AssetCaseSource.V1(dir), Free(), bundledRoots: Array.Empty<string>());
        Assert.Equal("WARNING: This case has 3,539 buses. GridSim needs a licence to run cases over 1,500 buses (the case editor does not).",
            a.LicenceWarning);
        // Running it is still gated: the free gate refuses this user case exactly as before.
        Assert.False(Free().Check(3539, bundled: false).Allowed);
    }

    [Fact]
    public void The_sld_editor_opens_a_user_case_over_the_free_bus_cap_with_the_same_warning()
    {
        string dir = UserCopyOfGbFull();
        using SldCaseDocument d = SldCaseDocument.Open(dir, Free());
        Assert.Equal("WARNING: This case has 3,539 buses. GridSim needs a licence to run cases over 1,500 buses (the case editor does not).",
            d.LicenceWarning);
    }

    [Fact]
    public void A_case_within_the_cap_gets_no_warning()
    {
        using SldCaseDocument d = SldCaseDocument.OpenWorkingCopy(Path.Combine(CliProcess.Root(), "data", "uk"), Free());
        Assert.Null(d.LicenceWarning);
    }
}
