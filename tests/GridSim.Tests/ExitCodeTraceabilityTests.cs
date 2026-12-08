using Xunit;

namespace GridSim.Tests;

/// <summary>
/// The exit-code rule (an error that fits an existing category keeps its code; every refusal names the verb, the flag or
/// input and the reason, so it is unique and traceable): #381 fault-series's missing-earthing-data refusal keeps exit 1
/// with its own tagged message; #237 scopf's bad contingency index keeps exit 1 with a message naming the flag and index.
/// </summary>
public sealed class ExitCodeTraceabilityTests : IDisposable
{
    private readonly string _dir = TestTemp.Under("gridsim-exitcodes-" + Guid.NewGuid().ToString("N"));

    public ExitCodeTraceabilityTests() => Directory.CreateDirectory(_dir);

    public void Dispose() { try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } }

    [Fact]
    public void Bug381_fault_series_missing_earthing_data_keeps_exit_1_with_its_own_tagged_message()
    {
        CliProcess.Result r = CliProcess.RunBuilt("fault-series", "case9", "--branch", "3", "--open", "2");
        Assert.True(r.ExitCode == 1, r.ToString());
        Assert.Contains("error: fault-series: missing earthing data: --branch 3 --open 2: ", r.StdErr, StringComparison.Ordinal);
        Assert.Contains("earthed neutral", r.StdErr, StringComparison.Ordinal);
        Assert.DoesNotContain("break refused", r.StdErr, StringComparison.Ordinal);
    }

    [Fact]
    public void Bug268_the_rms_refusal_type_is_an_invalid_operation_so_every_existing_catch_still_holds()
    {
        // stability --rms catches it first (a tagged refusal, exit 2) and every other InvalidOperationException after it.
        var inner = new ArgumentOutOfRangeException("pm");
        InvalidOperationException e = new GridSim.Core.Dynamics.Models.RmsRefusedException("governor cannot start", inner);
        Assert.Equal("governor cannot start", e.Message);
        Assert.Same(inner, e.InnerException);
    }

    /// <summary>#268: the governor that cannot start is now a tagged refusal; it keeps exit 2 (B50) and the CLI says the
    /// RMS study refused the case, with the engine's message.</summary>
    [Fact]
    public void Bug268_stability_rms_tagged_refusal_keeps_exit_2_and_says_it_refused_the_case()
    {
        string psse = Path.Combine(CliProcess.Root(), "tests", "GridSim.Tests", "fixtures", "psse");
        CliProcess.Result r = CliProcess.RunBuilt("stability", Path.Combine(psse, "case14.raw"), "--rms", "--dyn-data", Path.Combine(psse, "case14.dyr"),
            "--events", "fault:4@0.1,clear:4@0.15,trip:6@0.15");
        Assert.True(r.ExitCode == 2, r.ToString());
        Assert.Contains("error: stability: --rms refused the case: ", r.StdErr, StringComparison.Ordinal);
        Assert.Contains("TGOV1 governor cannot start at the solved operating point", r.StdErr, StringComparison.Ordinal);
        Assert.DoesNotContain("internal fault", r.StdErr, StringComparison.Ordinal);
    }

    /// <summary>#268: the --rms study's catch sends the defect types to exit 5 with the crash log, before the tagged
    /// refusal and the plain refusals (which keep exit 2).</summary>
    [Fact]
    public void Bug268_stability_rms_sends_a_defect_to_exit_5_with_the_crash_log()
    {
        string src = File.ReadAllText(Path.Combine(CliProcess.Root(), "src", "GridSim.Cli", "Program.cs"));
        int fault = src.IndexOf("catch (Exception ex) when (CliExit.IsInternalFault(ex))", StringComparison.Ordinal);
        Assert.True(fault > 0, "the internal-fault catch is missing");
        int tagged = src.IndexOf("catch (GridSim.Core.Dynamics.Models.RmsRefusedException ex)", fault, StringComparison.Ordinal);
        int plain = src.IndexOf("catch (Exception ex) { Console.Error.WriteLine($\"error: stability: {ex.Message}\"); Environment.ExitCode = 2; return; }", fault, StringComparison.Ordinal);
        Assert.True(tagged > fault && plain > tagged, $"{fault} {tagged} {plain}");
        string block = src[fault..tagged];
        Assert.Contains("CrashReport.Write(ex, args);", block, StringComparison.Ordinal);
        Assert.Contains("Environment.ExitCode = CliExit.InternalFault;", block, StringComparison.Ordinal);
    }

    [Fact]
    public void Bug237_scopf_bad_contingency_index_keeps_exit_1_and_names_the_flag_and_index()
    {
        CliProcess.Result r = CliProcess.RunBuilt("scopf", "case9", "--contingencies", "99");
        Assert.True(r.ExitCode == 1, r.ToString());
        Assert.Contains("error: scopf --contingencies: branch index 99 is not in the case (it has 9 branches, indices from 0).", r.StdErr, StringComparison.Ordinal);
        CliProcess.Result twice = CliProcess.RunBuilt("scopf", "case9", "--contingencies", "3,3");
        Assert.True(twice.ExitCode == 1, twice.ToString());
        Assert.Contains("error: scopf --contingencies: branch index 3 is listed twice.", twice.StdErr, StringComparison.Ordinal);
    }

    [Fact]
    public void Bug279_planning_study_and_study_case_name_the_flag_and_reason_before_the_usage_line()
    {
        string m = Path.Combine(_dir, "m.json"), o = Path.Combine(_dir, "o");
        CliProcess.Result r = CliProcess.RunBuilt("planning-study", m, "--out", o, "--parallel", "1", "--parallel", "8");
        Assert.True(r.ExitCode == 2, r.ToString());
        Assert.Contains("error: planning-study: --parallel was given twice.", r.StdErr, StringComparison.Ordinal);
        Assert.Contains("usage: gridsim planning-study ", r.StdErr, StringComparison.Ordinal);

        r = CliProcess.RunBuilt("study-case", m, "--out", o, "--parallel", "65");
        Assert.True(r.ExitCode == 2, r.ToString());
        Assert.Contains("error: study-case: --parallel expected a whole number from 1 to 64 but got '65'.", r.StdErr, StringComparison.Ordinal);
        Assert.Contains("usage: gridsim study-case ", r.StdErr, StringComparison.Ordinal);

        r = CliProcess.RunBuilt("study-case", m, "--out", o, "--bogus", "2");
        Assert.True(r.ExitCode == 2, r.ToString());
        Assert.Contains("error: study-case: --bogus is not an option of this verb (it takes --out, --parallel and --max-jobs).", r.StdErr, StringComparison.Ordinal);

        r = CliProcess.RunBuilt("planning-study", m, "--parallel", "2");
        Assert.True(r.ExitCode == 2, r.ToString());
        Assert.Contains("error: planning-study: --out <dir> is required.", r.StdErr, StringComparison.Ordinal);
    }

    [Fact]
    public void Bug294_protection_audit_alongLine_branch_not_in_the_case_is_an_input_error()
    {
        File.WriteAllText(Path.Combine(_dir, "devices.json"), """
            { "manifestVersion": "gridsim-devices/1", "devices": [
              { "id": "R1", "type": "relay", "branch": { "index": 0, "from": 1, "to": 4, "end": "from" },
                "ct": { "primaryA": 1000, "secondaryA": 1 }, "shots": [ { "curve": "iec-si", "pickupA": 0.1, "timeDial": 0.2 } ] } ] }
            """);
        string study = Path.Combine(_dir, "audit.json");
        File.WriteAllText(study, """{ "manifestVersion": "gridsim-protection-audit/1", "case": "case9", "devices": "devices.json", "coordinationTimeIntervalS": 0.3, "faults": { "alongLine": [ { "branch": 99, "fractions": [ 0.5 ] } ] } }""");
        CliProcess.Result r = CliProcess.RunBuilt("protection-audit", study);
        Assert.True(r.ExitCode == 1, r.ToString());
        Assert.Contains("error: protection-audit: faults.alongLine: branch 99 is not in the case (case '", r.StdErr, StringComparison.Ordinal);
        Assert.Contains("has branches 0..8).", r.StdErr, StringComparison.Ordinal);
    }
}
