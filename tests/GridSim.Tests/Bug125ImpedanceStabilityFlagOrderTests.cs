using System;
using System.IO;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// Bug #125 (B218): impedance-stability read and checked --converter, --criterion, --grid, --bus, --fmin/--fmax/--ppd
/// and the SCR flags only after the case load and the power flow, so a usage error on a case that does not converge
/// exited 3 ("power flow did not converge") before the flag was looked at. The flags are now checked first: exit 2
/// naming the flag on any case, with the messages the checks always printed. A valid line runs as before.
/// </summary>
public sealed class Bug125ImpedanceStabilityFlagOrderTests : IDisposable
{
    private readonly string _dir = TestTemp.Under("gridsim-bug125-" + Guid.NewGuid().ToString("N"));

    public Bug125ImpedanceStabilityFlagOrderTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (IOException) { /* best effort */ }
        catch (UnauthorizedAccessException) { /* best effort */ }
    }

    /// <summary>The shipped case9 with every load multiplied by ten (the fixture of Gr403CliExitCodeBehaviourTests): no
    /// power-flow solution exists.</summary>
    private string Case9TimesTen()
    {
        string text = File.ReadAllText(Path.Combine(CliProcess.Root(), "data", "matpower", "lib", "case9.m"));
        foreach ((string from, string to) in new[]
                 {
                     ("\t5\t1\t90\t30\t", "\t5\t1\t900\t300\t"),
                     ("\t7\t1\t100\t35\t", "\t7\t1\t1000\t350\t"),
                     ("\t9\t1\t125\t50\t", "\t9\t1\t1250\t500\t"),
                 })
        {
            Assert.True(text.Contains(from, StringComparison.Ordinal), $"case9.m no longer holds '{from}'");
            text = text.Replace(from, to, StringComparison.Ordinal);
        }
        string path = Path.Combine(_dir, "case9-x10.m");
        File.WriteAllText(path, text);
        return path;
    }

    [Theory]
    [InlineData("error: --converter expected gfl or gfm but got 'gfx'", "--converter", "gfx")]
    [InlineData("error: --criterion expected auto, siso or mimo but got 'mim'", "--criterion", "mim")]
    [InlineData("error: --criterion mimo cannot be used with --outer-loop-only", "--outer-loop-only", "--criterion", "mimo")]
    [InlineData("error: --grid expected canonical or real but got 'reel'", "--grid", "reel")]
    [InlineData("error: --scr expected no value: the SCR sweep applies to --grid canonical only but got '2'", "--grid", "real", "--scr", "2")]
    [InlineData("error: --bus expected an integer but got 'two'", "--bus", "two")]
    [InlineData("error: --fmin expected a frequency above 0 Hz but got '-1'", "--fmin", "-1")]
    [InlineData("error: --fmax expected a frequency above --fmin (0.1 Hz) but got '0.05'", "--fmax", "0.05")]
    [InlineData("error: --ppd expected 1 or more points per decade but got '0'", "--ppd", "0")]
    [InlineData("error: --scr expected a short-circuit ratio above 0 but got '0'", "--scr", "0")]
    [InlineData("error: --scr-max expected a short-circuit ratio no lower than --scr-min (1) but got '0.5'", "--scr-max", "0.5")]
    [InlineData("error: --scr-steps expected 1 or more steps but got '0'", "--scr-steps", "0")]
    [InlineData("error: --pll-bw expected a finite PLL (or grid-forming power-loop) bandwidth in Hz above 0 but got '0'", "--pll-bw", "0")]
    [InlineData("error: --pll-damping expected no value: the grid-forming model does not take a PLL damping ratio but got '0.7'", "--converter", "gfm", "--pll-damping", "0.7")]
    [InlineData("error: --fmin given more than once", "--fmin", "1", "--fmin", "2")]
    public void Bug125_a_usage_error_is_exit_2_before_the_solve_of_a_case_that_does_not_converge(string message, params string[] flags)
    {
        string[] args = new string[2 + flags.Length];
        args[0] = "impedance-stability";
        args[1] = Case9TimesTen();
        flags.CopyTo(args, 2);
        CliProcess.Result r = CliProcess.RunBuilt(args);
        Assert.True(r.ExitCode == 2, r.ToString());
        Assert.Contains(message, r.StdErr, StringComparison.Ordinal);
        Assert.DoesNotContain("did not converge", r.StdErr, StringComparison.Ordinal);
    }

    /// <summary>The pairing: valid flags on the same case still reach the solve and exit 3, so the exit 2 above is the
    /// flag's.</summary>
    [Fact]
    public void Bug125_valid_flags_on_the_same_case_still_reach_the_solve()
    {
        CliProcess.Result r = CliProcess.RunBuilt("impedance-stability", Case9TimesTen(), "--converter", "gfm", "--ppd", "5", "--grid", "canonical");
        Assert.True(r.ExitCode == 3, r.ToString());
        Assert.Contains("impedance-stability: power flow did not converge.", r.StdErr, StringComparison.Ordinal);
    }

    /// <summary>A valid line is unchanged: the scan defaults given explicitly print the same report as no scan flags.</summary>
    [Fact]
    public void Bug125_the_scan_defaults_given_explicitly_print_the_same_report()
    {
        CliProcess.Result plain = CliProcess.RunBuilt("impedance-stability", "case9", "--ppd", "5");
        CliProcess.Result given = CliProcess.RunBuilt("impedance-stability", "case9", "--ppd", "5",
            "--converter", "gfl", "--criterion", "auto", "--grid", "canonical", "--fmin", "0.1", "--fmax", "250",
            "--scr", "3", "--scr-min", "1", "--scr-max", "10", "--scr-steps", "37");
        Assert.True(plain.ExitCode == 0, plain.ToString());
        Assert.Equal(0, given.ExitCode);
        Assert.Equal(plain.StdOut, given.StdOut);
    }
}
