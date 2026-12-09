using GridSim.Core;
using GridSim.Core.Diagnostics;
using GridSim.Core.IO;
using GridSim.Core.Model;
using GridSim.Core.Numerics;
using GridSim.Core.Presentation.Workbench;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// Library fixes from the ranked bug queue of the 2026-11-28/29 sweep (bug job, pass 4). Each test fails without its fix.
/// </summary>
public sealed class Regression1129Queue4Tests
{
    // #70 / #163 / #399 / #234: Enum.TryParse takes "2" and ORs "A, B"; a member name is all EnumNames takes.
    [Fact]
    public void EnumNames_takes_a_member_name_only()
    {
        Assert.True(EnumNames.TryParse(" delta ", ignoreCase: true, out WindingConnection w));
        Assert.Equal(WindingConnection.Delta, w);
        Assert.False(EnumNames.TryParse("delta", ignoreCase: false, out WindingConnection _));
        Assert.False(EnumNames.TryParse("Delta, WyeGrounded", ignoreCase: true, out WindingConnection _));
        Assert.False(EnumNames.TryParse("1", ignoreCase: true, out WindingConnection _));
        Assert.False(EnumNames.TryParse("Sse128,Avx256", ignoreCase: true, out SimdTier _));
        Assert.False(EnumNames.TryParse("2", ignoreCase: true, out SimdTier _));
        Assert.False(EnumNames.TryParse("CuratedPlaceholder,DerivedFromRecorded", ignoreCase: true, out ProvenanceTag _));
        Assert.False(EnumNames.TryParse("", ignoreCase: true, out ProvenanceTag _));
        Assert.False(EnumNames.TryParse(null, ignoreCase: true, out ProvenanceTag _));
        Assert.True(EnumNames.TryParse("Avx512", ignoreCase: false, out SimdTier t));
        Assert.Equal(SimdTier.Avx512, t);
    }

    // #234 corerest-030 (a): a numeric or combined rating is not a rating.
    [Theory]
    [InlineData("7")]
    [InlineData("RateA, RateB")]
    public void Corerest030_a_workbench_rating_must_be_a_name(string rating)
    {
        WorkbenchResult r = WorkbenchStudies.Run(IeeeCases.Case9(), null,
            WorkbenchStudyDefinition.Of("sec", WorkbenchStudies.TransmissionSecurity, ("rating", rating)));
        Assert.Equal(WorkbenchStudies.InvalidStudy, r.Status);
    }

    // #234 corerest-030 (b): a request the engine would refuse is INVALID STUDY with its reason, not FAILED.
    [Theory]
    [InlineData("step", "0")]
    [InlineData("vMin", "1.3")]
    public void Corerest030_a_bad_qv_parameter_is_an_invalid_study(string key, string value)
    {
        WorkbenchResult r = WorkbenchStudies.Run(IeeeCases.Case9(), null,
            WorkbenchStudyDefinition.Of("qv", WorkbenchStudies.QvCurveKind, (key, value)));
        Assert.Equal(WorkbenchStudies.InvalidStudy, r.Status);
        Assert.Contains(key, r.Reason, StringComparison.Ordinal);
    }

    // #227 analysis-018: a number beyond the double range (1e400) made GetDouble throw a FormatException.
    [Fact]
    public void Analysis018_result_diff_compares_an_out_of_range_number_by_its_text()
    {
        byte[] a = System.Text.Encoding.UTF8.GetBytes("{\"x\": 1e400, \"y\": 1}");
        byte[] same = System.Text.Encoding.UTF8.GetBytes("{\"x\":1e400,\"y\":1}");
        byte[] other = System.Text.Encoding.UTF8.GetBytes("{\"x\":2e400,\"y\":1}");
        Assert.Equal(0, GridSim.Core.Analysis.StudyCases.ResultDiff.Compare(a, same).Differences);
        var r = GridSim.Core.Analysis.StudyCases.ResultDiff.Compare(a, other);
        Assert.Equal(1, r.Differences);
        Assert.Equal("1e400", r.First!.A);
        Assert.Null(r.First.UlpDistance);
    }

    // #197 dynamics-023: a user-model number beyond the double range is a UserModelException, not a FormatException.
    [Fact]
    public void Dynamics023_a_user_model_number_beyond_the_double_range_is_refused()
    {
        const string json = """
        {
          "format": "gridsim-model/1", "id": "T", "role": "generic", "source": "test",
          "ports": { "inputs": [ { "name": "u", "unit": "pu" } ], "outputs": [ { "name": "y", "unit": "pu", "from": "b" } ] },
          "blocks": [ { "id": "b", "type": "gain", "inputs": ["u"], "params": { "k": 1e400 } } ],
          "initialisation": { "inputs": [ { "name": "u0", "unit": "pu" } ], "steps": [ ] }
        }
        """;
        Assert.Throws<GridSim.Core.Dynamics.UserModels.UserModelException>(
            () => GridSim.Core.Dynamics.UserModels.ModelCompiler.Compile(GridSim.Core.Dynamics.UserModels.ModelDocument.Parse(json)));
    }

    // #214 numerics-012: a simplex collapsed by the last allowed iteration is converged.
    [Fact]
    public void Numerics012_nelder_mead_judges_the_simplex_after_its_last_iteration()
    {
        // f is flat, so iteration 0 reflects, contracts and then shrinks: the spread goes from 1.6e-8 (above the 1e-8
        // tolerance) to 0.8e-8 (below it). With one allowed iteration the old loop never judged the shrunk simplex.
        var opt = new NelderMead.Options { InitialStep = 1.6e-8, MaxIterations = 1 };
        NelderMead.Result r = NelderMead.Minimize(_ => 0.0, new[] { 1.0 }, opt);
        Assert.True(r.Converged);
        Assert.Equal(1, r.Iterations);
        // One step short of collapsing is still not converged.
        NelderMead.Result r0 = NelderMead.Minimize(_ => 0.0, new[] { 1.0 }, opt with { MaxIterations = 0 });
        Assert.False(r0.Converged);
    }

    // #63 protection-003: a cascade cap below one step is refused (it assessed nothing and said "still cascading").
    [Fact]
    public void Protection003_a_cascade_cap_below_one_is_refused()
    {
        GridModel m = IeeeCases.Case9();
        GridSim.Core.PowerFlow.PowerFlowResult r = GridSim.Core.PowerFlow.SolverSelector.CreateNewton(m)
            .Solve(m, GridSim.Core.Analysis.ContingencyAnalysis.StudyOptions);
        Assert.Throws<ArgumentOutOfRangeException>(() => GridSim.Core.Protection.ProtectionCascade.Simulate(m, r, null, 0));
    }

    // #178 analysis-013: a restoration model with no slack bus is refused by name.
    [Fact]
    public void Analysis013_restoration_without_a_slack_bus_is_refused_by_name()
    {
        var m = new GridModel
        {
            Name = "no-slack", BaseMva = 100,
            Buses = new[] { new Bus(1, BusType.Pv, BaseKv: 11), new Bus(2, BusType.Pq, Pd: 1, BaseKv: 11) },
            Generators = new[] { new Generator(1, Pg: 1, Vg: 1.0) },
            Branches = new[] { new Branch(1, 2, 0.01, 0.02, Name: "L1") },
        };
        var ex = Assert.Throws<ArgumentException>(() => GridSim.Core.Analysis.RestorationSequencer.Evaluate(m, new[] { "L1" }));
        Assert.Contains("no slack", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Corerest030_a_bad_security_band_is_an_invalid_study()
    {
        WorkbenchResult r = WorkbenchStudies.Run(IeeeCases.Case9(), null,
            WorkbenchStudyDefinition.Of("sec", WorkbenchStudies.TransmissionSecurity, ("minPu", "1.1"), ("maxPu", "1.0")));
        Assert.Equal(WorkbenchStudies.InvalidStudy, r.Status);
    }
}
