using GridSim.Core.Analysis.DynamicsStudy;
using GridSim.Core.Dynamics.Models;
using GridSim.Core.Dynamics.UserModels;
using GridSim.Core.IO.Psse;
using Xunit;
using static GridSim.Tests.DynamicsStudyTestSupport;

namespace GridSim.Tests;

/// <summary>
/// Bug #386: after a user-model replacement the coverage verdict is re-derived from the rewritten rows. A record the
/// overlay rewrites to SUPPORTED (USER MODEL) no longer blocks; a unit that was APPROXIMATED only because of that record is
/// BOUND again; the blocking reasons, the status and the like-for-like flag follow. A block the model does not replace
/// stays. Under the Refuse policy a report that is still BLOCKED after the overlay is not simulable.
/// <para>The blocked report is made from the real case14 binding (COMPLETE, every unit BOUND) by marking bus 1's TGOV1
/// record APPROXIMATED and its unit APPROXIMATED, as the coverage builder does for a value GridSim cannot honour.</para>
/// </summary>
public class Bug386UserModelVerdictTests
{
    private static Dictionary<string, double> P(params (string, double)[] kv) => kv.ToDictionary(p => p.Item1, p => p.Item2);

    private static (PsseParseResult Raw, DynamicsModelBinding Complete, UserModel Gov) Fixture()
    {
        PsseParseResult raw = Raw(Psse("case14.raw"));
        DynamicsModelBinding complete = DynamicsModelCoverage.Build(raw, Text(Study("case14-study.dyr")), "case14-study.dyr", Schemas,
            DynamicsUnmodelledPolicy.LeaveOut);
        Assert.Equal("COMPLETE", complete.Report.Status);
        int g1 = Enumerable.Range(0, raw.Model.Generators.Count).First(k => raw.Model.Generators[k].Bus == 1);
        var tg = Assert.IsType<Tgov1Data>(complete.Set!.For(g1)!.Data.Governor);
        UserModel gov = UserModelLibrary.Load("TGOV1", P(("R", tg.DroopPu), ("T1", tg.ValveTimeSeconds), ("T2", tg.ReheatLeadSeconds),
            ("T3", tg.ReheatLagSeconds), ("Dt", tg.TurbineDampingPu), ("Vmin", tg.ValveMinPu), ("Vmax", tg.ValveMaxPu)));
        return (raw, complete, gov);
    }

    /// <summary>The complete binding with the given records of bus 1 marked APPROXIMATED and bus 1's unit APPROXIMATED, the
    /// verdict made by the builder's own rule.</summary>
    private static DynamicsModelBinding Blocked(DynamicsModelBinding complete, params string[] models)
    {
        var records = complete.Report.Records.Select(r => r.Bus == 1 && models.Contains(r.Model)
            ? r with { Status = DyrRecordStatus.Approximated, Semantics = "values left out", Reasons = new[] { "a value left out" } } : r).ToList();
        var units = complete.Report.Units.Select(u => u.Bus == 1 ? u with { Status = "APPROXIMATED" } : u).ToList();
        List<string> blocking = DynamicsModelCoverage.BlockingReasonsOf(records, units);
        Assert.NotEmpty(blocking);
        var report = complete.Report with { Status = "BLOCKED", LikeForLike = false, Simulable = true, BlockingReasons = blocking, Records = records, Units = units };
        return new DynamicsModelBinding(report, complete.Set);
    }

    [Fact]
    public void A_user_model_that_replaces_the_blocking_record_lifts_the_block()
    {
        (PsseParseResult raw, DynamicsModelBinding complete, UserModel gov) = Fixture();
        DynamicsModelBinding blocked = Blocked(complete, "TGOV1");
        Assert.Contains(blocked.Report.BlockingReasons, b => b.Contains("TGOV1", StringComparison.Ordinal));

        DynamicsModelBinding after = UserModelOverlay.Apply(raw, blocked, new[] { new UserModelAssignment(M(1), gov) });

        Assert.Equal($"SUPPORTED (USER MODEL, sha256:{gov.Hash})", after.Report.Records.Single(r => r.Model == "TGOV1").Status);
        Assert.Equal("BOUND", after.Report.Units.Single(u => u.Bus == 1).Status);
        Assert.Empty(after.Report.BlockingReasons);
        Assert.Equal("COMPLETE", after.Report.Status);
        Assert.True(after.Report.LikeForLike);
        Assert.True(after.Report.Simulable);
        Assert.NotNull(after.Set);
        // Under Refuse the lifted report stays simulable.
        Assert.Same(after, UserModelOverlay.ApplyPolicy(after, DynamicsUnmodelledPolicy.Refuse));
    }

    [Fact]
    public void A_block_the_model_does_not_replace_stays_and_refuse_makes_it_not_simulable()
    {
        (PsseParseResult raw, DynamicsModelBinding complete, UserModel gov) = Fixture();
        DynamicsModelBinding blocked = Blocked(complete, "TGOV1", "SEXS");

        DynamicsModelBinding after = UserModelOverlay.Apply(raw, blocked, new[] { new UserModelAssignment(M(1), gov) });

        // The governor record no longer blocks; the exciter record and the unit still do.
        Assert.DoesNotContain(after.Report.BlockingReasons, b => b.Contains("TGOV1", StringComparison.Ordinal));
        Assert.Contains(after.Report.BlockingReasons, b => b.Contains("SEXS", StringComparison.Ordinal) && b.EndsWith(": APPROXIMATED", StringComparison.Ordinal));
        Assert.Contains("machine '1' at bus 1: APPROXIMATED", after.Report.BlockingReasons);
        Assert.Equal("APPROXIMATED", after.Report.Units.Single(u => u.Bus == 1).Status);
        Assert.Equal("BLOCKED", after.Report.Status);
        Assert.False(after.Report.LikeForLike);

        // LeaveOut keeps the binding; Refuse makes the still-blocked report not simulable, with no machine data.
        Assert.Same(after, UserModelOverlay.ApplyPolicy(after, DynamicsUnmodelledPolicy.LeaveOut));
        DynamicsModelBinding refused = UserModelOverlay.ApplyPolicy(after, DynamicsUnmodelledPolicy.Refuse);
        Assert.False(refused.Report.Simulable);
        Assert.Null(refused.Set);
        Assert.Equal(after.Report.BlockingReasons, refused.Report.BlockingReasons);
    }

    [Fact]
    public void The_builder_and_the_overlay_share_the_blocking_words()
    {
        (_, DynamicsModelBinding complete, _) = Fixture();
        DynamicsModelBinding blocked = Blocked(complete, "TGOV1");
        DyrRecordCoverage tg = blocked.Report.Records.Single(r => r.Model == "TGOV1");
        Assert.Equal(
            $"DYR line {tg.Line} TGOV1 for machine '{tg.Id}' at bus 1: APPROXIMATED",
            blocked.Report.BlockingReasons[0]);
    }
}
