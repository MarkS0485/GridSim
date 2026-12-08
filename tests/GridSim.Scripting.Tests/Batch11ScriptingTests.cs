using Xunit;

namespace GridSim.Scripting.Tests;

/// <summary>Batch 11 regressions: the session's public views are read-only (#574 #793), a refused statement uses none of the host's
/// output (#1367) or tick (#1428) budget and leaves no exported file behind (#828), and an oversized GRAMMAR version is a syntax
/// refusal (#525).</summary>
public sealed class Batch11ScriptingTests
{
    private static Session Case9(params string[] lines)
    {
        var s = new Session(TestPaths.TempDir());
        TestPaths.Exec(s, [TestPaths.Load("case9"), .. lines]);
        return s;
    }

    [Fact]
    public void The_session_views_cannot_be_cast_back_to_their_backing_collections()
    {
        Session s = Case9("SELECT ENGINE LIVE", "AT 100 MS TRIP LINE \"4-5\"", "LET x = 1 MW");
        Assert.Single(s.Pending);
        Assert.IsNotType<List<PendingEvent>>(s.Pending);
        Assert.Throws<NotSupportedException>(() => ((ICollection<PendingEvent>)s.Pending).Clear());
        Assert.Single(s.Pending);
        Assert.IsNotType<List<StatementEntry>>(s.Statements);
        Assert.IsNotType<List<InputEntry>>(s.Inputs);
        Assert.IsNotType<List<EngineEntry>>(s.Engines);
        Assert.IsNotType<Dictionary<string, Value>>(s.Globals);
        Assert.Throws<NotSupportedException>(() => ((IDictionary<string, Value>)s.Globals).Remove("x"));
        Assert.True(s.Globals.ContainsKey("x"));
    }

    [Fact]
    public void A_refused_output_statement_leaves_the_output_budget_for_the_next()
    {
        var s = new Session(TestPaths.TempDir());
        TestPaths.Exec(s, TestPaths.Load("case9"));
        s.Limits = new SessionLimits { MaxOutputChars = 30 };
        ScriptException e = Assert.Throws<ScriptException>(() => s.Execute(Parser.ParseStatementText("FOR EACH BUS b\n  PRINT 1 MW\nEND")!));
        Assert.Contains("30 characters of output", e.Message, StringComparison.Ordinal);
        Assert.NotEmpty(TestPaths.Exec(s, "PRINT 1 MW"));
    }

    [Fact]
    public void A_step_refused_by_its_dry_run_uses_none_of_the_tick_budget()
    {
        Session s = Case9("SELECT ENGINE LIVE", "AT 100 MS TRIP GENERATOR \"G3\"", "TRIP GENERATOR \"G3\"");
        s.Limits = new SessionLimits(MaxTotalTicks: 10);
        ScriptException e = Assert.Throws<ScriptException>(() => TestPaths.Exec(s, "STEP SIM 200 MS"));   // 10 ticks; the scheduled trip is refused
        Assert.Contains("already tripped", e.Message, StringComparison.Ordinal);
        Assert.Equal(0, s.ClockUs);
        TestPaths.Exec(s, "STEP SIM 80 MS");   // 4 ticks, before the scheduled event: within the 10
        Assert.Equal(80_000, s.ClockUs);
    }

    [Fact]
    public void An_export_refused_by_the_output_budget_leaves_no_file()
    {
        string dir = TestPaths.TempDir();
        var s = new Session(dir);
        TestPaths.Exec(s, TestPaths.Load("case9"), "SOLVE POWERFLOW");
        s.Limits = new SessionLimits { MaxOutputChars = 5 };
        ScriptException e = Assert.Throws<ScriptException>(() => TestPaths.Exec(s, "EXPORT RESULT \"out/r.json\""));
        Assert.Contains("characters of output", e.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(dir, "out", "r.json")));
        Assert.DoesNotContain(s.Outputs, o => o.Kind == "export");
    }

    [Fact]
    public void An_existing_identical_export_is_kept_when_a_later_statement_is_refused()
    {
        string dir = TestPaths.TempDir();
        var s = new Session(dir);
        TestPaths.Exec(s, TestPaths.Load("case9"), "SOLVE POWERFLOW", "EXPORT RESULT \"out/r.json\"");
        string path = Path.Combine(dir, "out", "r.json");
        Assert.True(File.Exists(path));
        s.Limits = new SessionLimits { MaxOutputChars = 5 };
        Assert.Throws<ScriptException>(() => TestPaths.Exec(s, "EXPORT RESULT \"out/r.json\""));   // same bytes, not written again
        Assert.True(File.Exists(path));
    }

    [Fact]
    public void An_oversized_grammar_version_is_a_syntax_error_at_the_number()
    {
        ScriptException e = Assert.Throws<ScriptException>(() => Parser.ParseScript("GRAMMAR 999999999999999999999999\n"));
        Assert.Equal(ErrorPhase.Syntax, e.Phase);
        Assert.Equal(1, e.Pos.Line);
        Assert.Contains("999999999999999999999999", e.Message, StringComparison.Ordinal);
    }
}
