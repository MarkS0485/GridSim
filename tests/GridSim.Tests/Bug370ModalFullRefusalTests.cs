using Xunit;

namespace GridSim.Tests;

/// <summary>
/// #370 modal-full: every refusal of the bindings document, a model document it names, and the modal analysis itself is
/// reported with an exit code and a message naming the file or the analysis, never as an internal error; a base solve that
/// does not converge is the verdict code (3).
/// </summary>
public sealed class Bug370ModalFullRefusalTests : IDisposable
{
    private readonly string _dir = TestTemp.Under("gridsim-bug370-" + Guid.NewGuid().ToString("N"));

    public Bug370ModalFullRefusalTests() => Directory.CreateDirectory(_dir);

    public void Dispose() { try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } }

    private static string Source => File.ReadAllText(Path.Combine(CliProcess.Root(), "src", "GridSim.Cli", "ModalFullCommand.cs"));

    [Fact]
    public void The_analysis_is_guarded_and_each_refusal_has_its_own_message_and_code()
    {
        string src = Source;
        Assert.Contains("try { r = FullModalAnalysis.Analyze(fm, options); }", src, StringComparison.Ordinal);
        Assert.Contains("the modal analysis refused the assembled model: ", src, StringComparison.Ordinal);
        Assert.Contains("the modal analysis could not be completed: ", src, StringComparison.Ordinal);
        Assert.Contains("(or a model document it names) was refused: ", src, StringComparison.Ordinal);
        Assert.Contains("if (!pf.Converged) { Console.Error.WriteLine($\"error: {verb}: the power flow did not converge.\"); return CliExit.Verdict; }", src, StringComparison.Ordinal);
    }

    [Fact]
    public void A_bindings_document_that_is_not_json_is_an_input_error_naming_the_file()
    {
        string models = Path.Combine(_dir, "bad");
        Directory.CreateDirectory(models);
        File.WriteAllText(Path.Combine(models, "machines.json"), "{ not json");
        CliProcess.Result r = CliProcess.RunBuilt("modal-full", "case9", "--models", models);
        Assert.True(r.ExitCode == 1, r.ToString());
        Assert.Contains("error: modal-full: ", r.StdErr, StringComparison.Ordinal);
        Assert.Contains("machines.json", r.StdErr, StringComparison.Ordinal);
        Assert.DoesNotContain("internal error", r.StdErr, StringComparison.OrdinalIgnoreCase);
    }
}
