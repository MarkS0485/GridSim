using System;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// Bug #242 (B219): every experimental subcommand read its case from the fixed token after the subcommand, so a flag
/// before the case ("experimental trace --losses case9", "... carbon --top 3 case14") was loaded as the case name, and a
/// second case ("... wave case9 case14") was silently ignored. The case is now the first free token wherever it sits,
/// and a second free token is refused with exit 2 naming the tokens. A line with the case straight after the
/// subcommand prints what it printed before.
/// </summary>
public sealed class Bug242ExperimentalCasePositionalTests
{
    [Theory]
    [InlineData(new[] { "experimental", "trace", "case9", "--losses" }, new[] { "experimental", "trace", "--losses", "case9" })]
    [InlineData(new[] { "experimental", "carbon", "case14", "--top", "3" }, new[] { "experimental", "carbon", "--top", "3", "case14" })]
    [InlineData(new[] { "experimental", "boundaries", "case9", "--top", "2" }, new[] { "experimental", "boundaries", "--top", "2", "case9" })]
    [InlineData(new[] { "experimental", "passivity", "case9", "--bus", "2" }, new[] { "experimental", "passivity", "--bus", "2", "case9" })]
    public void Bug242_a_flag_before_the_case_gives_the_run_of_the_case_first(string[] caseFirst, string[] flagFirst)
    {
        CliProcess.Result before = CliProcess.RunBuilt(caseFirst);
        CliProcess.Result after = CliProcess.RunBuilt(flagFirst);
        Assert.True(before.ExitCode == 0, before.ToString());
        Assert.True(after.ExitCode == 0, after.ToString());
        Assert.Equal(before.StdOut, after.StdOut);
        Assert.DoesNotContain("error loading case", after.StdErr, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("wave", "case9 case14", "experimental", "wave", "case9", "case14")]
    [InlineData("reciprocity", "case9 extra", "experimental", "reciprocity", "case9", "extra")]
    [InlineData("trace", "case9 case14", "experimental", "trace", "case9", "--losses", "case14")]
    [InlineData("carbon", "case14 case9", "experimental", "carbon", "case14", "--top", "3", "case9")]
    public void Bug242_a_second_case_is_refused_naming_the_tokens(string sub, string tokens, params string[] args)
    {
        CliProcess.Result r = CliProcess.RunBuilt(args);
        Assert.True(r.ExitCode == 2, r.ToString());
        Assert.Contains($"error: experimental {sub} takes one case argument but got: {tokens}", r.StdErr, StringComparison.Ordinal);
        Assert.DoesNotContain("error loading case", r.StdErr, StringComparison.Ordinal);   // refused before any load
    }

    /// <summary>No case at all is still the usage line (exit 2), with a flag on the line or not.</summary>
    [Theory]
    [InlineData("experimental", "reciprocity")]
    [InlineData("experimental", "passivity", "--bus", "2")]
    [InlineData("experimental", "trace", "--losses")]
    public void Bug242_no_case_is_still_the_usage_error(params string[] args)
    {
        CliProcess.Result r = CliProcess.RunBuilt(args);
        Assert.True(r.ExitCode == 2, r.ToString());
        Assert.Contains("usage: gridsim experimental", r.StdErr, StringComparison.Ordinal);
    }
}
