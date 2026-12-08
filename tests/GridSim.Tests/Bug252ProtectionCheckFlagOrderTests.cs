using System;
using System.IO;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// Bug #252 (B217): protection-check read and range-checked --uv/--ov/--uf/--of/--oc/--thermal/--rocof only after the
/// case load and the power flow, so a bad pickup on a case that does not converge exited 3 ("no assessment is
/// possible") before the flag was looked at. The flags are now checked first: a bad value is exit 2 naming the flag on
/// any case, with the messages the GR-198 checks always printed. A valid line runs as before.
/// </summary>
public sealed class Bug252ProtectionCheckFlagOrderTests : IDisposable
{
    private readonly string _dir = TestTemp.Under("gridsim-bug252-" + Guid.NewGuid().ToString("N"));

    public Bug252ProtectionCheckFlagOrderTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (IOException) { /* best effort */ }
        catch (UnauthorizedAccessException) { /* best effort */ }
    }

    /// <summary>The shipped case9 with every load multiplied by ten (the fixture of Gr403CliExitCodeBehaviourTests): no
    /// power-flow solution exists, so protection-check alone exits 3.</summary>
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
    [InlineData("error: --uv expected a finite number but got 'abc'", "--uv", "abc")]
    [InlineData("error: --uv expected a voltage above 0 pu but got '0'", "--uv", "0")]
    [InlineData("error: --ov expected a voltage above --uv (1.2 pu) but got '0.9'", "--uv", "1.2", "--ov", "0.9")]
    [InlineData("error: --uf expected a frequency above 0 Hz but got '-1'", "--uf", "-1")]
    [InlineData("error: --of expected a frequency above --uf (50 Hz) but got '49'", "--uf", "50", "--of", "49")]
    [InlineData("error: --oc expected a multiple above 0 but got '0'", "--oc", "0")]
    [InlineData("error: --thermal expected a fraction above 0 but got '0'", "--thermal", "0")]
    [InlineData("error: --rocof expected a rate above 0 Hz/s but got '-0.5'", "--rocof", "-0.5")]
    [InlineData("error: --rocof expected a number but got ''", "--rocof")]
    [InlineData("error: --uv given more than once", "--uv", "0.8", "--uv", "0.9")]
    public void Bug252_a_bad_pickup_is_a_usage_error_before_the_solve_of_a_case_that_does_not_converge(string message, params string[] flags)
    {
        string[] args = new string[2 + flags.Length];
        args[0] = "protection-check";
        args[1] = Case9TimesTen();
        flags.CopyTo(args, 2);
        CliProcess.Result r = CliProcess.RunBuilt(args);
        Assert.True(r.ExitCode == 2, r.ToString());
        Assert.Contains(message, r.StdErr, StringComparison.Ordinal);
        Assert.DoesNotContain("did not converge", r.StdErr, StringComparison.Ordinal);
    }

    /// <summary>The pairing: the same case with valid pickups still reaches the solve and is refused there with exit 3,
    /// so the exit 2 above is the flag's.</summary>
    [Fact]
    public void Bug252_valid_pickups_on_the_same_case_still_reach_the_solve()
    {
        CliProcess.Result r = CliProcess.RunBuilt("protection-check", Case9TimesTen(), "--uv", "0.85", "--rocof", "0.5");
        Assert.True(r.ExitCode == 3, r.ToString());
        Assert.Contains("protection-check: the power flow did not converge", r.StdErr, StringComparison.Ordinal);
    }

    /// <summary>A valid line is unchanged: the defaults given explicitly print the same report as no flags at all.
    /// (--uf and --of are left out: giving both takes them for the case's own nominal frequency, D2.)</summary>
    [Fact]
    public void Bug252_the_defaults_given_explicitly_print_the_same_report_as_no_flags()
    {
        CliProcess.Result plain = CliProcess.RunBuilt("protection-check", "case9");
        CliProcess.Result given = CliProcess.RunBuilt("protection-check", "case9",
            "--uv", "0.8", "--ov", "1.1", "--oc", "2.5", "--thermal", "1", "--rocof", "1");
        Assert.True(plain.ExitCode != 2 && plain.ExitCode != 3, plain.ToString());
        Assert.Equal(plain.ExitCode, given.ExitCode);
        Assert.Contains("Protection assessment", plain.StdOut, StringComparison.Ordinal);
        Assert.Equal(plain.StdOut, given.StdOut);
    }
}
