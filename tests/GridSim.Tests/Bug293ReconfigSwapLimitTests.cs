using GridSim.Core.IO.Matpower;
using GridSim.Core.Model;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// Bug #293 (B187): <c>reconfig</c> stopped at <c>--max-swaps</c> (status SwapLimit) exited 0 like a local optimum; it
/// now exits 3, as every other search cut off by its cap does, and still prints and writes its result. The second read
/// of a .m file (kept so its open tie branches survive) was accepted when only the bus ids matched the gated load; every
/// in-service element is now compared (<see cref="OpenBranchReread"/>).
/// </summary>
public sealed class Bug293ReconfigSwapLimitTests
{
    private static string Case33bw => Path.Combine(S10TestSupport.DataDir, "matpower", "dist", "case33bw.m");

    private static (GridModel Gated, GridModel WithOpen) TwoReads()
    {
        string text = S10TestSupport.MatpowerText("dist/case33bw.m");
        GridModel gated = MatpowerUnitNormalizer.Normalize(MatpowerParser.Parse(text, "case33bw"));
        GridModel withOpen = MatpowerUnitNormalizer.Normalize(MatpowerParser.ParseWithOpenBranches(text, "case33bw").Model);
        return (gated, withOpen);
    }

    private static GridModel With(GridModel src, IReadOnlyList<Bus>? buses = null, IReadOnlyList<Branch>? branches = null,
        IReadOnlyList<Generator>? generators = null) => new()
    {
        BaseMva = src.BaseMva,
        Buses = buses ?? src.Buses,
        Generators = generators ?? src.AllGenerators,
        Branches = branches ?? src.Branches,
    };

    [Fact]
    public void An_unchanged_file_reads_the_same_twice()
    {
        (GridModel gated, GridModel withOpen) = TwoReads();
        Assert.Equal(32, gated.Branches.Count);
        Assert.Equal(37, withOpen.Branches.Count);
        Assert.Null(OpenBranchReread.ChangedBetweenReads(gated, withOpen));
    }

    [Fact]
    public void A_changed_in_service_branch_load_or_unit_is_caught_and_an_open_branch_may_differ()
    {
        (GridModel gated, GridModel withOpen) = TwoReads();

        Branch[] br = withOpen.Branches.ToArray();
        br[3] = br[3] with { R = br[3].R * 2.0 };
        Assert.Equal("its in-service branches", OpenBranchReread.ChangedBetweenReads(gated, With(withOpen, branches: br)));

        Bus[] buses = withOpen.Buses.ToArray();
        buses[5] = buses[5] with { Pd = buses[5].Pd + 0.01 };
        Assert.Equal("its buses", OpenBranchReread.ChangedBetweenReads(gated, With(withOpen, buses: buses)));

        Generator[] gens = withOpen.AllGenerators.ToArray();
        gens[0] = gens[0] with { Vg = gens[0].Vg + 0.01 };
        Assert.Equal("its generators", OpenBranchReread.ChangedBetweenReads(gated, With(withOpen, generators: gens)));

        // The open tie branches are not in the gated load at all, so a change there is not a change of what was admitted.
        Branch[] ties = withOpen.Branches.ToArray();
        int open = Array.FindIndex(ties, b => !b.InService);
        ties[open] = ties[open] with { X = ties[open].X * 3.0 };
        Assert.Null(OpenBranchReread.ChangedBetweenReads(gated, With(withOpen, branches: ties)));
    }

    [Fact]
    public void A_run_stopped_at_the_swap_cap_exits_3_and_still_writes_its_result()
    {
        string dir = TestTemp.Under("gridsim-bug293-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string outFile = Path.Combine(dir, "r.csv");
            CliProcess.Result r = CliProcess.RunBuilt("reconfig", Case33bw, "--max-swaps", "1", "--out", outFile);
            Assert.True(r.ExitCode == 3, r.ToString());
            Assert.Contains("SwapLimit: stopped at the swap cap (1)", r.StdOut, StringComparison.Ordinal);
            Assert.Contains("swap 1: close", r.StdOut, StringComparison.Ordinal);
            Assert.Contains("error: reconfig: stopped at --max-swaps 1 before a local optimum", r.StdErr, StringComparison.Ordinal);
            Assert.True(File.Exists(outFile), r.ToString());

            // A cap of 0 always ends at the cap.
            CliProcess.Result zero = CliProcess.RunBuilt("reconfig", Case33bw, "--max-swaps", "0");
            Assert.True(zero.ExitCode == 3, zero.ToString());
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void A_local_optimum_still_exits_0()
    {
        // No swap saves 1e9 MW, so the start is a local optimum for this gain: done, exit 0.
        CliProcess.Result r = CliProcess.RunBuilt("reconfig", Case33bw, "--min-gain-mw", "1e9");
        Assert.True(r.ExitCode == 0, r.ToString());
        Assert.Contains("LocalOptimum:", r.StdOut, StringComparison.Ordinal);
    }
}
