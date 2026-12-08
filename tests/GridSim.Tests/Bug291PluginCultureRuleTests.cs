using GridSim.Core.Dynamics.Plugins;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// Bug #291 (B190): the plug-in determinism lint denied the explicit culture getters but not the framework members that
/// read the current culture inside (culture comparison, casing and formatting), so a plug-in passed the lint and still
/// behaved differently on a tr-TR or de-DE machine. <see cref="PluginDenylist.CultureRefusal"/> refuses them; the ordinal,
/// IFormatProvider, CultureInfo and char overloads stay allowed. The verifier applies it to every method reference.
/// </summary>
public sealed class Bug291PluginCultureRuleTests
{
    private const string S = "System.String", C = "System.Char", Sb = "System.Text.StringBuilder";

    private static string? R(string type, string member, params string[] parameters) =>
        PluginDenylist.CultureRefusal(type, type, member, parameters);

    [Fact]
    public void The_culture_sensitive_overloads_are_refused()
    {
        Assert.NotNull(R(S, "Compare", S, S));
        Assert.NotNull(R(S, "Compare", S, S, "System.Boolean"));
        Assert.NotNull(R(S, "CompareTo", S));
        Assert.NotNull(R(S, "CompareTo", "System.Object"));
        Assert.NotNull(R(S, "StartsWith", S));
        Assert.NotNull(R(S, "EndsWith", S));
        Assert.NotNull(R(S, "IndexOf", S));
        Assert.NotNull(R(S, "IndexOf", S, "System.Int32"));
        Assert.NotNull(R(S, "LastIndexOf", S));
        Assert.NotNull(R(S, "ToUpper"));
        Assert.NotNull(R(S, "ToLower"));
        Assert.NotNull(R(C, "ToUpper", C));
        Assert.NotNull(R(C, "ToLower", C));
        Assert.NotNull(R(S, "Format", S, "System.Object"));
        Assert.NotNull(R(Sb, "AppendFormat", S, "System.Object"));
        Assert.NotNull(R(Sb, "Append", "System.Double"));
        Assert.NotNull(R(Sb, "Append", "System.Decimal"));
        Assert.NotNull(R(Sb, "Insert", "System.Int32", "System.Double"));
        Assert.NotNull(R("System.Runtime.CompilerServices.DefaultInterpolatedStringHandler", ".ctor", "System.Int32", "System.Int32"));
        Assert.NotNull(R("System.Text.StringBuilder+AppendInterpolatedStringHandler", ".ctor", "System.Int32", "System.Int32", Sb));
        Assert.NotNull(PluginDenylist.CultureRefusal("System.Collections.Generic.Comparer`1",
            "System.Collections.Generic.Comparer`1<System.String>", "get_Default", []));
        Assert.NotNull(PluginDenylist.CultureRefusal("System.Collections.Generic.List`1",
            "System.Collections.Generic.List`1<System.String>", "Sort", []));
    }

    [Fact]
    public void The_ordinal_invariant_and_char_overloads_stay_allowed()
    {
        Assert.Null(R(S, "Compare", S, S, "System.StringComparison"));
        Assert.Null(R(S, "Compare", S, S, "System.Boolean", "System.Globalization.CultureInfo"));
        Assert.Null(R(S, "CompareOrdinal", S, S));
        Assert.Null(R(S, "StartsWith", S, "System.StringComparison"));
        Assert.Null(R(S, "StartsWith", C));
        Assert.Null(R(S, "EndsWith", C));
        Assert.Null(R(S, "IndexOf", C));
        Assert.Null(R(S, "IndexOf", C, "System.Int32"));
        Assert.Null(R(S, "LastIndexOf", C));
        Assert.Null(R(S, "IndexOf", S, "System.StringComparison"));
        Assert.Null(R(S, "ToUpper", "System.Globalization.CultureInfo"));
        Assert.Null(R(S, "ToUpperInvariant"));
        Assert.Null(R(S, "ToLowerInvariant"));
        Assert.Null(R(C, "ToUpperInvariant", C));
        Assert.Null(R(C, "ToUpper", C, "System.Globalization.CultureInfo"));
        Assert.Null(R(S, "Format", "System.IFormatProvider", S, "System.Object"));
        Assert.Null(R(Sb, "AppendFormat", "System.IFormatProvider", S, "System.Object"));
        Assert.Null(R(Sb, "Append", S));
        Assert.Null(R(Sb, "Append", C));
        Assert.Null(R(Sb, "Append", "System.Int32"));
        Assert.Null(R("System.Runtime.CompilerServices.DefaultInterpolatedStringHandler", ".ctor", "System.Int32", "System.Int32", "System.IFormatProvider"));
        Assert.Null(R("System.Text.StringBuilder+AppendInterpolatedStringHandler", ".ctor", "System.Int32", "System.Int32", Sb, "System.IFormatProvider"));
        Assert.Null(R(S, "Equals", S, S));
        Assert.Null(R(S, "Concat", S, S));
        // Only the string instantiations: a number comparer is culture-free, and Sort with a comparer is the caller's own.
        Assert.Null(PluginDenylist.CultureRefusal("System.Collections.Generic.Comparer`1",
            "System.Collections.Generic.Comparer`1<System.Double>", "get_Default", []));
        Assert.Null(PluginDenylist.CultureRefusal("System.Collections.Generic.List`1",
            "System.Collections.Generic.List`1<System.Double>", "Sort", []));
        Assert.Null(PluginDenylist.CultureRefusal("System.Collections.Generic.List`1",
            "System.Collections.Generic.List`1<System.String>", "Sort", ["System.Collections.Generic.IComparer`1<!0>"]));
    }

    [Fact]
    public void The_shipped_sample_plug_ins_still_verify_clean_of_culture_refusals()
    {
        // The sample plug-ins (built with the solution) use none of the refused members: the culture rule adds no refusal.
        foreach (string project in new[] { "GridSim.ModelPlugin.Sample", "GridSim.ModelPlugin.Contract2Sample", "GridSim.ModelPlugin.Contract2Clock" })
        {
            // As Rc5Wp12UserModelRouteTests finds them: the plug-in's bin folder for this build's configuration and framework.
            var tfmDir = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            string dll = Path.Combine(CliProcess.Root(), "tests", project, "bin", tfmDir.Parent!.Name, tfmDir.Name, project + ".dll");
            Assert.True(File.Exists(dll), $"the sample plug-in {project} was not found; build the solution first");
            PluginVerification v = PluginVerifier.Verify(File.ReadAllBytes(dll));
            Assert.DoesNotContain(v.Refusals, r => r.Contains("current culture", StringComparison.Ordinal)
                || r.Contains("compares by the current culture", StringComparison.Ordinal));
        }
    }
}
