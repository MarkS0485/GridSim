using System;
using System.IO;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// B222 (the late-validation pattern of #125 / #252, in two more verbs): experimental boundaries / carbon / trace read
/// --top, experimental passivity read --bus, and cycle read --window-ms / --workers / --cycles / --shards /
/// --hot-loading / --jobs only after the case was loaded, so on a case that cannot be loaded the load error was reported
/// (exit 1) and the bad flag never was. The flags are now read first: exit 2 naming the flag on any case. A valid line
/// runs as before (the values and messages are unchanged).
/// </summary>
public sealed class LateFlagCheckFollowUpTests : IDisposable
{
    private readonly string _dir = TestTemp.Under("gridsim-lateflag-" + Guid.NewGuid().ToString("N"));

    public LateFlagCheckFollowUpTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (IOException) { /* best effort */ }
        catch (UnauthorizedAccessException) { /* best effort */ }
    }

    /// <summary>A MATPOWER file path that does not exist (a load error, exit 1, when the load is reached).</summary>
    private string BrokenCase() => Path.Combine(_dir, "missing-case.m");

    [Theory]
    [InlineData("error: --top expected a whole number, 0 or more but got '-1'", "experimental", "boundaries", "{case}", "--top", "-1")]
    [InlineData("error: --top expected a whole number, 0 or more but got '-1'", "experimental", "carbon", "{case}", "--top", "-1")]
    [InlineData("error: --top expected a whole number, 0 or more but got '-1'", "experimental", "trace", "{case}", "--top", "-1")]
    [InlineData("error: --bus expected an integer but got 'two'", "experimental", "passivity", "{case}", "--bus", "two")]
    [InlineData("error: --cycles expected a whole number, 1 or more but got '0'", "cycle", "{case}", "--cycles", "0")]
    [InlineData("error: --window-ms expected a whole number, 1 or more but got '0'", "cycle", "{case}", "--window-ms", "0")]
    [InlineData("error: --hot-loading expected a loading of 0 % or above but got '-5'", "cycle", "{case}", "--hot-loading", "-5")]
    [InlineData("error: cycle --jobs:", "cycle", "{case}", "--jobs", "no-such-job")]
    public void A_bad_flag_is_exit_2_before_the_load_of_a_case_that_cannot_be_loaded(string message, params string[] args)
    {
        string broken = BrokenCase();
        string[] line = Array.ConvertAll(args, t => t == "{case}" ? broken : t);
        CliProcess.Result r = CliProcess.RunBuilt(line);
        Assert.True(r.ExitCode == 2, r.ToString());
        Assert.Contains(message, r.StdErr, StringComparison.Ordinal);
        Assert.DoesNotContain("error loading case", r.StdErr, StringComparison.Ordinal);
    }

    /// <summary>The pairing: the same missing case with valid flags is still the load error (not exit 2), so the exit 2
    /// above is the flag's.</summary>
    [Theory]
    [InlineData("experimental", "carbon", "{case}", "--top", "3")]
    [InlineData("experimental", "passivity", "{case}", "--bus", "2")]
    public void Valid_flags_on_the_missing_case_still_reach_the_load(params string[] args)
    {
        string broken = BrokenCase();
        string[] line = Array.ConvertAll(args, t => t == "{case}" ? broken : t);
        CliProcess.Result r = CliProcess.RunBuilt(line);
        Assert.True(r.ExitCode == 1, r.ToString());
        Assert.Contains("error loading case", r.StdErr, StringComparison.Ordinal);
    }
}
