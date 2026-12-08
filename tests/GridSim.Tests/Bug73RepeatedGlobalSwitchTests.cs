using System;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// Bug #73 (B220): the boolean global switches were taken off the line once (List.Remove), so a second copy stayed, passed
/// the flag gates as a known flag and was read by Positionals as a value flag that swallowed the next token ("trip --bfs
/// --bfs Torness" lost the generator name). A repeated switch is now refused with exit 2 naming it, as a repeated value
/// flag is (GR-670) and as --allow-unmodelled, --dyr-extended, --tap-control and --shunt-control already were. One copy
/// runs as before.
/// </summary>
public sealed class Bug73RepeatedGlobalSwitchTests
{
    [Theory]
    [InlineData("--once", "case9", "--once", "--once")]
    [InlineData("--cpu", "--cpu", "case9", "--cpu", "--once")]
    [InlineData("--gpu", "case9", "--gpu=cpu", "--gpu", "--once")]
    [InlineData("--bfs", "case9", "--bfs", "--bfs", "--once")]
    [InlineData("--export-jacobian", "case9", "--once", "--export-jacobian", "--export-jacobian")]
    [InlineData("--export-tight", "case9", "--once", "--export-tight", "--export-tight")]
    [InlineData("--enableExport", "case9", "--once", "--enableExport", "--enableExport=bug73-never-written.json")]
    [InlineData("--bus-vlimits", "nminus1", "case9", "--bus-vlimits", "--bus-vlimits")]
    [InlineData("--global-vlimits", "nminus1", "case9", "--global-vlimits", "--global-vlimits")]
    [InlineData("--cpu", "--cpu", "--cpu", "case-diff")]   // an early study verb: it used to take off every copy
    public void Bug73_a_repeated_global_switch_is_refused_naming_it(string name, params string[] args)
    {
        CliProcess.Result r = CliProcess.RunBuilt(args);
        Assert.True(r.ExitCode == 2, r.ToString());
        Assert.Contains($"error: {name} given more than once.", r.StdErr, StringComparison.Ordinal);
    }

    /// <summary>One copy of a switch, before or after the case, runs exactly as no switch does (--cpu is the default
    /// backend), so the refusal above is the repeat's.</summary>
    [Fact]
    public void Bug73_one_copy_runs_as_before()
    {
        CliProcess.Result plain = CliProcess.RunBuilt("case9", "--once");
        CliProcess.Result before = CliProcess.RunBuilt("--cpu", "case9", "--once");
        CliProcess.Result after = CliProcess.RunBuilt("case9", "--once", "--cpu");
        Assert.True(plain.ExitCode == 0, plain.ToString());
        Assert.Equal(0, before.ExitCode);
        Assert.Equal(0, after.ExitCode);
        Assert.Equal(plain.StdOut, before.StdOut);
        Assert.Equal(plain.StdOut, after.StdOut);
    }
}
