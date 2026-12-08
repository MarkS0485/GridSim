using GridSim.Core.IO.Json;
using GridSim.Core.Model;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// Bug #334 (B191): <c>V2CaseWriter</c> wrote every asset-class parameter as a plain number without checking it against
/// the v2 kind spec, so a class the loader refuses (a v1 numeric code where the kind declares an enum, such as
/// <c>batteryChemistry</c>; a key the kind does not declare) was written into a case that could not be read back. The
/// writer now checks each class by the loader's own rule (<c>KindSpecRegistry.CheckParams</c>) and, when any fails, writes
/// none of the bundle and says why in a note, as it does for the other content v2 cannot hold exactly.
/// </summary>
public sealed class Bug334V2WriterKindSpecTests
{
    private static string Root(params string[] parts) => Path.Combine(new[] { CliProcess.Root() }.Concat(parts).ToArray());
    private static string SchemasDir => Root("schemas", "v2");
    private static GridModel GbSynthetic() => JsonGridLoader.LoadDirectory(Root("data", "gb-synthetic"));

    private static string NewDir()
    {
        string d = TestTemp.Under("gridsim-bug334-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(d);
        return d;
    }

    // Fixture fixed 2026-12-01 (it never ran; the box's first run of it proved it broken). Patching only m.AssetDynamics
    // left the protection library's copy of 'gfl-wind-2024' (built from the same asset-classes.json) unchanged, so
    // V2CaseWriter refused "two different classes named 'gfl-wind-2024'" before its kind check ran; and
    // GridModel.Protections cannot be replaced after construction. So the class is edited where a user edits it, in a copy
    // of the case folder, and both libraries load the same edited class.
    private static GridModel GbSyntheticWithWindParam(string key, double value)
    {
        string dir = NewDir();
        foreach (string f in Directory.GetFiles(Root("data", "gb-synthetic"))) File.Copy(f, Path.Combine(dir, Path.GetFileName(f)));
        string path = Path.Combine(dir, "asset-classes.json");
        System.Text.Json.Nodes.JsonNode root = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!;
        foreach (System.Text.Json.Nodes.JsonNode? c in root.AsArray())
            if ((string?)c!["name"] == "gfl-wind-2024") c["params"]![key] = value;
        File.WriteAllText(path, root.ToJsonString());
        return JsonGridLoader.LoadDirectory(dir);
    }

    [Fact]
    public void The_shipped_classes_pass_the_kind_specs_and_are_written()
    {
        string dir = NewDir();
        try
        {
            V2CaseWriteResult w = V2CaseWriter.Write(GbSynthetic(), Path.Combine(dir, "ok.case.json"));
            Assert.DoesNotContain(w.Notes, n => n.StartsWith("the asset-dynamics / protection bundle cannot be written exactly", StringComparison.Ordinal));
            Assert.Contains("localTemplates", File.ReadAllText(w.ManifestPath), StringComparison.Ordinal);
            Assert.NotNull(V2CaseLoader.Load(w.ManifestPath, SchemasDir).AssetDynamics);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Theory]
    [InlineData("batteryChemistry", 1.0)]          // a v1 numeric code; the kind declares an enum of names
    // ("noSuchParameterOfTheKind" removed 2026-12-01: unreachable. A key a kind does not declare is refused by R073 in
    // the AssetClassLibrary constructor, which every model route builds through (the v1 loader included), so no model
    // can carry such a class to the writer; the box run threw InvalidDataException R073 from that constructor.)
    public void A_class_the_loader_would_refuse_leaves_the_whole_bundle_out_with_a_note(string key, double value)
    {
        string dir = NewDir();
        try
        {
            V2CaseWriteResult w = V2CaseWriter.Write(GbSyntheticWithWindParam(key, value), Path.Combine(dir, "bad.case.json"));
            Assert.Contains(w.Notes, n => n.StartsWith("the asset-dynamics / protection bundle cannot be written exactly", StringComparison.Ordinal)
                                          && n.Contains("class 'gfl-wind-2024' parameter /params/" + key, StringComparison.Ordinal)
                                          && n.Contains("(the gridFollowingInverter kind spec)", StringComparison.Ordinal));
            Assert.DoesNotContain("localTemplates", File.ReadAllText(w.ManifestPath), StringComparison.Ordinal);
            // The written case reads back (it used to be refused at the loader's local-template check).
            GridModel back = V2CaseLoader.Load(w.ManifestPath, SchemasDir);
            Assert.Null(back.AssetDynamics);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }
}
