using GridSim.Cli;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// Bug #74 (B221): per-verb help looked only at the first token, so a global switch before the verb ('gridsim --cpu pf
/// --help') printed the general verb list, and an early study verb ('--frequency-hz 60 cable-rating --help') got
/// '--help' as an argument. The help lookup now skips the global switches that may come before a verb (--cpu,
/// --gpu[=vendor], --frequency-hz), as the early-verb loop does. Modelled on CliVerbHelpProcessTests: the printed help
/// must equal the chapter on disk rendered by the same code.
/// </summary>
public sealed class Bug74HelpAfterGlobalSwitchTests
{
    private static string Chapter() => File.ReadAllText(Path.Combine(CliProcess.Root(), "docs", "manual", "0019 CLI reference.md")).Replace("\r\n", "\n");

    private static string Out(CliProcess.Result r) => r.StdOut.Replace("\r\n", "\n");

    [Theory]
    [InlineData("--cpu pf --help", "pf", null)]
    [InlineData("--gpu=cpu nminus1 -h", "nminus1", null)]
    [InlineData("--frequency-hz 60 cable-rating --help", "cable-rating", null)]
    [InlineData("--frequency-hz=60 --cpu dynamics-study --help", "dynamics-study", null)]
    [InlineData("--cpu bench --estimate --help", "bench", "--estimate")]
    [InlineData("--cpu help pf", "pf", null)]
    public void Bug74_verb_help_is_found_after_a_global_switch(string line, string verb, string? mode)
    {
        CliProcess.Result r = CliProcess.RunBuilt(line.Split(' '));
        Assert.True(r.ExitCode == 0, r.ToString());
        Assert.Equal(VerbHelp.Render(Chapter(), verb, mode), Out(r));
        Assert.Equal("", r.StdErr);
    }

    /// <summary>The same help with the switch left out is the same text, so the switch changes nothing.</summary>
    [Theory]
    [InlineData("--cpu pf --help", "pf --help")]
    [InlineData("--frequency-hz 60 cable-rating --help", "cable-rating --help")]
    public void Bug74_the_switch_does_not_change_the_help(string withSwitch, string without)
    {
        CliProcess.Result a = CliProcess.RunBuilt(withSwitch.Split(' '));
        CliProcess.Result b = CliProcess.RunBuilt(without.Split(' '));
        Assert.True(b.ExitCode == 0, b.ToString());
        Assert.Equal(b.ExitCode, a.ExitCode);
        Assert.Equal(b.StdOut, a.StdOut);
    }

    /// <summary>A switch with no verb after it, or a non-verb after the switch, still prints the verb list.</summary>
    [Theory]
    [InlineData("--cpu --help")]
    [InlineData("--cpu case9 --help")]
    public void Bug74_no_verb_after_the_switch_is_still_the_verb_list(string line)
    {
        CliProcess.Result r = CliProcess.RunBuilt(line.Split(' '));
        Assert.True(r.ExitCode == 0, r.ToString());
        Assert.Contains("verb help:  gridsim <verb> --help", r.StdOut, StringComparison.Ordinal);
    }
}
