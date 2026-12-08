using Xunit;

namespace GridSim.Tests;

/// <summary>
/// N310 (LF4; follows N278, which removed the middle dots): every web and desktop UI source file (display text, tooltips, CSS
/// content, comments) is plain ASCII. The symbols that were left became ASCII words or marks: degree sign -> " deg" /
/// "degC", pound sign -> "GBP", arrows -> "->" / "&lt;-" / "&lt;->", ellipsis -> "...", multiplication sign -> "x",
/// plus-minus -> "+/-", super / subscripts -> "^2" / "2", Greek letters -> their names, trend triangles -> "^" / "v" / "=",
/// status dots -> "*", tick / cross -> "OK" / "X" (the conformance verdict "PASS" / "FAIL"), warning sign -> "!", em and
/// en dashes -> "-", and the pictographs (calendar, clock, pin, sun, lightning) dropped.
/// </summary>
public sealed partial class LF4LeftoversTests
{
    [Fact]
    public void N310_every_web_and_ui_source_file_is_plain_ascii()
    {
        string root = PresentationConstantsAntiDriftTests.RepoRoot();
        var offenders = new List<string>();
        foreach (string project in new[] { "GridSim.Web", "GridSim.Ui" })
        {
            string dir = Path.Combine(root, "src", project);
            foreach (string file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
                         .Where(f => f.EndsWith(".razor") || f.EndsWith(".cs") || f.EndsWith(".js") || f.EndsWith(".xaml")
                                     || f.EndsWith(".css") || f.EndsWith(".html") || f.EndsWith(".json") || f.EndsWith(".resx"))
                         .Where(f => !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar)
                                     && !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar))
                         .OrderBy(f => f, StringComparer.Ordinal))
            {
                // ReadAllLines drops a UTF-8 byte-order mark, which is file encoding, not text.
                string[] lines = File.ReadAllLines(file);
                for (int i = 0; i < lines.Length; i++)
                {
                    int col = lines[i].ToList().FindIndex(c => c > '\u007f');   // first non-ASCII character, -1 for none
                    if (col >= 0)
                        offenders.Add($"{Path.GetRelativePath(root, file)}:{i + 1}:{col + 1} U+{(int)lines[i][col]:X4}");
                }
            }
        }
        Assert.True(offenders.Count == 0, "non-ASCII characters left: " + string.Join(", ", offenders));
    }

    [Fact]
    public void N310_the_desktop_angle_text_is_formatted_once_and_never_parsed_back()
    {
        // The HUMAN SCALE model (src/GridSim.Ui/Tabs/HumanScale/HumanScaleModel.cs) formats its DegText ("+12.3 deg" since
        // N310) and orders machines and corridors by the exact angles, never by parsing the text back; the order is
        // also checked by behaviour (UiTabsThirdBatchParityTests orders the machine rows of real frames).
        string src = File.ReadAllText(Path.Combine(PresentationConstantsAntiDriftTests.RepoRoot(), "src", "GridSim.Ui", "Tabs", "HumanScale", "HumanScaleModel.cs"));
        // Corrected 2026-11-01: since 2.1.010 the text is built with the invariant culture
        // (string.Create(inv, ...)), so it reads "+12.3 deg" on every machine; the format is unchanged, so the pin follows
        // the invariant form. Bug #181 also removed the parse-back entirely: the machine order and the corridor gap now
        // use the exact angles, so there is no parser left to keep in step with the " deg" suffix. The old pin on the
        // parser's suffix strip is replaced by the stronger rule that the display text is never parsed back at all.
        // Nothing is loosened.
        Assert.Contains("DegText = string.Create(inv, $\"{mean:+0.0;-0.0;0.0} deg\")", src, StringComparison.Ordinal);
        Assert.DoesNotContain("ParseDeg(", src, StringComparison.Ordinal);
    }
}
