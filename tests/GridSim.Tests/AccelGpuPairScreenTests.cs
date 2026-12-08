using GridSim.Core.Analysis.Contingency;
using GridSim.Core.Model;
using GridSim.Gpu;
using ILGPU;
using ILGPU.Runtime;
using ILGPU.Runtime.CPU;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// experiment/accel-tier: the ILGPU pair-screen kernel against the CPU reference. Runs on ILGPU's CPU accelerator, so the
/// kernel's arithmetic and indexing are proven on every machine; on a CUDA or OpenCL device the same comparison applies
/// (bit identity is not required on this branch; agreement within the machine-epsilon bound is).
/// </summary>
public class AccelGpuPairScreenTests
{
    private static GridModel Case(string rel, double ratingScale)
    {
        GridModel m = S10TestSupport.LoadMatpower(rel).Model;
        var br = m.Branches.Select(b => b with { RateAMva = b.RateAMva * ratingScale, RateBMva = b.RateBMva * ratingScale, RateCMva = b.RateCMva * ratingScale }).ToList();
        return m.CopyWith(branches: br);
    }

    private static void AssertAgrees(PairScreenProblem p)
    {
        AssertAgrees(p, GpuPairScreenBackend.LodfLayout.BranchMajor);
        AssertAgrees(p, GpuPairScreenBackend.LodfLayout.CandidateMajor);
    }

    private static void AssertAgrees(PairScreenProblem p, GpuPairScreenBackend.LodfLayout layout)
    {
        int kc = p.CandidateCount;
        var cpu = new PairScreenChunk(kc, kc);
        using (var be = new CpuPairScreenBackend()) { be.Bind(p); be.RunChunk(0, kc, cpu); }

        using var ctx = Context.Create(b => b.CPU().Math(MathMode.Default));
        using CPUAccelerator acc = ctx.CreateCPUAccelerator(0);
        // Run in uneven chunks so the row offset of the kernel is exercised, not just row 0.
        const int rows = 7;
        var dev = new PairScreenChunk(rows, kc);
        using var gpu = new GpuPairScreenBackend(acc, new object(), "ilgpu-cpu", layout);
        gpu.Bind(p);
        for (int start = 0; start < kc; start += rows)
        {
            int n = Math.Min(rows, kc - start);
            gpu.RunChunk(start, n, dev);
            for (int r = 0; r < n; r++)
            for (int j = 0; j < kc; j++)
            {
                int sd = r * kc + j, sc = (start + r) * kc + j;
                Assert.Equal(cpu.Status[sc], dev.Status[sd]);
                Assert.Equal(cpu.Violations[sc], dev.Violations[sd]);
                Assert.Equal(cpu.WorstBranch[sc], dev.WorstBranch[sd]);
                double a = cpu.WorstLoadingPct[sc], b = dev.WorstLoadingPct[sd];
                Assert.True(Math.Abs(a - b) <= 1e-12 * Math.Max(1.0, Math.Abs(a)), $"pair ({start + r},{j}): {a} vs {b}");
            }
        }
    }

    [Fact]
    public void N2_kernel_agrees_with_the_cpu_reference_on_case30() =>
        AssertAgrees(PairScreenProblem.Build(Case("lib/case30.m", 0.6), PairScreenMode.NMinus2));

    [Fact]
    public void N11_kernel_agrees_with_the_cpu_reference_on_case30() =>
        AssertAgrees(PairScreenProblem.Build(Case("lib/case30.m", 0.6), PairScreenMode.NMinus1Minus1));

    // experiment/accel-tier ("kernel shape"): the shared-memory tiled layout against the same CPU reference. case30 fits
    // one tile (41 branches); case300 (411 branches) crosses a tile boundary at 256, with 40 candidates to keep the CPU
    // accelerator's run short.
    [Fact]
    public void N2_tiled_kernel_agrees_with_the_cpu_reference_on_case30() =>
        AssertAgrees(PairScreenProblem.Build(Case("lib/case30.m", 0.6), PairScreenMode.NMinus2), GpuPairScreenBackend.LodfLayout.BranchMajorTiled);

    [Fact]
    public void N11_tiled_kernel_agrees_with_the_cpu_reference_on_case30() =>
        AssertAgrees(PairScreenProblem.Build(Case("lib/case30.m", 0.6), PairScreenMode.NMinus1Minus1), GpuPairScreenBackend.LodfLayout.BranchMajorTiled);

    [Fact]
    public void Tiled_kernel_agrees_across_a_tile_boundary_on_case300()
    {
        GridModel m = Case("lib/case300.m", 0.6);
        int[] cand = Enumerable.Range(0, m.Branches.Count).Where(i => m.Branches[i].InService).Take(40).ToArray();
        Assert.True(m.Branches.Count > 256, "case300 must have more branches than one tile");
        AssertAgrees(PairScreenProblem.Build(m, PairScreenMode.NMinus2, candidates: cand), GpuPairScreenBackend.LodfLayout.BranchMajorTiled);
    }

    [Fact]
    public void Transpose_is_exact_on_a_ragged_shape()
    {
        const int k = 67, b = 131;   // neither a multiple of the 64 tile
        var a = new double[k * b];
        for (int x = 0; x < a.Length; x++) a[x] = x * 0.5 + 1;
        double[] t = GpuPairScreenBackend.Transpose(a, k, b);
        for (int i = 0; i < k; i++)
        for (int l = 0; l < b; l++)
            Assert.Equal(a[i * b + l], t[l * k + i]);
    }

    [Fact]
    public void Driver_loop_on_the_kernel_returns_the_same_findings_as_the_cpu()
    {
        PairScreenProblem p = PairScreenProblem.Build(Case("lib/case30.m", 0.6), PairScreenMode.NMinus2);
        PairScreenResult cpu = PairOutageScreen.Run(p, new CpuPairScreenBackend(), chunkRows: 5);
        using var ctx = Context.Create(b => b.CPU());
        using CPUAccelerator acc = ctx.CreateCPUAccelerator(0);
        PairScreenResult dev = PairOutageScreen.Run(p, new GpuPairScreenBackend(acc, new object(), "ilgpu-cpu"), chunkRows: 5);
        Assert.Equal(cpu.PairsScreened, dev.PairsScreened);
        Assert.Equal(cpu.Flagged, dev.Flagged);
        Assert.Equal(cpu.Islanded, dev.Islanded);
        Assert.Equal(cpu.Findings.Select(f => (f.First, f.Second, f.Status)), dev.Findings.Select(f => (f.First, f.Second, f.Status)));
        Assert.Equal("ilgpu-cpu", dev.Backend);   // no "+lowprio": the CPU accelerator has no stream priorities
    }
}
