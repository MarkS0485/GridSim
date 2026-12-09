using System.Text;
using Xunit;

namespace GridSim.Scripting.Tests;

/// <summary>defect sweep, batch 14a (#832): the whole-script procedure check is one iterative pass. A long acyclic call chain
/// used to start a fresh recursive walk per call (quadratic work, recursion as deep as the chain) before any execution limit
/// applied; a cycle is still refused at the same call, with the same words.</summary>
public sealed class RegressionBatch14aScriptingTests
{
    private static T OnSmallStack<T>(Func<T> work)
    {
        T result = default!;
        Exception? failure = null;
        var t = new Thread(() =>
        {
            try { result = work(); }
            catch (Exception ex) { failure = ex; }
        }, 256 * 1024);
        t.Start();
        t.Join();
        if (failure is not null) throw new InvalidOperationException("the work threw", failure);
        return result;
    }

    [Fact]
    public void Bug832_a_long_acyclic_procedure_chain_is_checked_on_a_small_stack()
    {
        const int n = 20000;
        var sb = new StringBuilder("GRAMMAR 1\n");
        for (int i = 0; i < n; i++)
            sb.Append("PROC p").Append(i).Append("\n  CALL ").Append(i + 1 < n ? "p" + (i + 1) : "tail").Append("\nEND\n");
        string script = sb.ToString();
        Assert.Null(OnSmallStack(() => Runner.Check(script)));
    }

    [Fact]
    public void Bug832_a_cycle_through_other_procedures_is_still_refused_at_the_closing_call()
    {
        ScriptException? e = Runner.Check("GRAMMAR 1\nPROC a\n  CALL b\nEND\nPROC b\n  CALL c\nEND\nPROC c\n  CALL a\nEND\n");
        Assert.NotNull(e);
        Assert.Contains("procedure 'a' calls 'b', which leads back to 'a': recursion is not allowed", e!.Message, StringComparison.Ordinal);
        Assert.Equal(3, e.Pos.Line);

        ScriptException? self = Runner.Check("GRAMMAR 1\nPROC d\n  CALL e\nEND\nPROC e\n  CALL e\nEND\n");
        Assert.NotNull(self);
        Assert.Contains("procedure 'e' calls itself", self!.Message, StringComparison.Ordinal);
    }
}
