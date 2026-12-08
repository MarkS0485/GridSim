using System;
using System.Linq;
using GridSim.Core.Analysis.Contingency;
using GridSim.Core.Model;
using GridSim.Gpu;
using Xunit;
using Xunit.Abstractions;

namespace GridSim.Tests;

/// <summary>
/// The hipRTC pair-screen kernel (<see cref="RocmPairScreenBackend"/>) on a real AMD device, against the canonical CPU
/// backend. Runs only where a ROCm device is present (<see cref="RocmDeviceFactAttribute"/>; elsewhere reported skipped).
/// The kernel repeats <see cref="PairScreenMath.EvaluatePair"/> operation for operation with FP contraction off, so these
/// tests assert the design claim, BIT identity of every output (status, violation count, worst branch and the loading's
/// bits); the contract a pair-screen backend must meet is the weaker machine-epsilon bound (AccelBench <c>--verify-rows</c>),
/// so a failure here with the bound still met is a finding about the toolchain, not a wrong screen. Device run only.
/// </summary>
public class RocmPairScreenDeviceTests
{
    private readonly ITestOutputHelper _out;

    public RocmPairScreenDeviceTests(ITestOutputHelper output) => _out = output;

    private static GridModel Case(string rel, double ratingScale)
    {
        GridModel m = S10TestSupport.LoadMatpower(rel).Model;
        var br = m.Branches.Select(b => b with { RateAMva = b.RateAMva * ratingScale, RateBMva = b.RateBMva * ratingScale, RateCMva = b.RateCMva * ratingScale }).ToList();
        return m.CopyWith(branches: br);
    }

    private RocmPairScreenBackend Create()
    {
        Assert.True(RocmContext.IsAvailable, "the ROCm device vanished after discovery");
        RocmPairScreenBackend? be = RocmPairScreenBackend.TryCreate(out string note);
        _out.WriteLine(note);
        Assert.True(be is not null, $"the hipRTC kernel did not build or load: {note}");
        return be!;
    }

    private void AssertBitIdentical(PairScreenProblem p, int rows)
    {
        int kc = p.CandidateCount;
        var cpu = new PairScreenChunk(kc, kc);
        using (var be = new CpuPairScreenBackend()) { be.Bind(p); be.RunChunk(0, kc, cpu); }
        using RocmPairScreenBackend dev = Create();
        dev.Bind(p);
        var got = new PairScreenChunk(rows, kc);
        for (int start = 0; start < kc; start += rows)   // uneven chunks, so the row offset is exercised
        {
            int n = Math.Min(rows, kc - start);
            dev.RunChunk(start, n, got);
            for (int r = 0; r < n; r++)
            for (int j = 0; j < kc; j++)
            {
                int sd = r * kc + j, sc = (start + r) * kc + j;
                Assert.True(cpu.Status[sc] == got.Status[sd] && cpu.Violations[sc] == got.Violations[sd] && cpu.WorstBranch[sc] == got.WorstBranch[sd]
                    && BitConverter.DoubleToInt64Bits(cpu.WorstLoadingPct[sc]) == BitConverter.DoubleToInt64Bits(got.WorstLoadingPct[sd]),
                    $"pair ({start + r},{j}): cpu {(PairStatus)cpu.Status[sc]}/{cpu.Violations[sc]}/{cpu.WorstBranch[sc]}/{cpu.WorstLoadingPct[sc]:R} "
                    + $"vs rocm {(PairStatus)got.Status[sd]}/{got.Violations[sd]}/{got.WorstBranch[sd]}/{got.WorstLoadingPct[sd]:R}");
            }
        }
    }

    [RocmDeviceFact]
    public void N2_kernel_is_bit_identical_to_the_cpu_on_case30() =>
        AssertBitIdentical(PairScreenProblem.Build(Case("lib/case30.m", 0.6), PairScreenMode.NMinus2), 7);

    [RocmDeviceFact]
    public void N11_kernel_is_bit_identical_to_the_cpu_on_case30() =>
        AssertBitIdentical(PairScreenProblem.Build(Case("lib/case30.m", 0.6), PairScreenMode.NMinus1Minus1), 7);

    [RocmDeviceFact]
    public void N2_kernel_is_bit_identical_to_the_cpu_on_case300_across_blocks()
    {
        // 411 branches and 300 candidates: two blocks per row (256 threads each), so the block-to-pair mapping is exercised.
        GridModel m = Case("lib/case300.m", 0.8);
        int[] set = GridSim.Core.Analysis.ContingencyAnalysis.InServiceBranchIndices(m).Take(300).ToArray();
        AssertBitIdentical(PairScreenProblem.Build(m, PairScreenMode.NMinus2, candidates: set), 64);
    }

    [RocmDeviceFact]
    public void The_pipelined_run_gives_the_cpu_counts_and_findings()
    {
        PairScreenProblem p = PairScreenProblem.Build(Case("lib/case118.m", 0.7), PairScreenMode.NMinus2);
        PairScreenResult cpu = PairOutageScreen.Run(p, new CpuPairScreenBackend(), 16);
        using RocmPairScreenBackend dev = Create();
        PairScreenResult gpu = PairOutageScreen.Run(p, dev, 16);   // Depth 2: Submit / Complete with two chunks in flight
        Assert.Equal((cpu.PairsScreened, cpu.Secure, cpu.Flagged, cpu.Islanded, cpu.MemberIslanded),
            (gpu.PairsScreened, gpu.Secure, gpu.Flagged, gpu.Islanded, gpu.MemberIslanded));
        Assert.Equal(cpu.Findings, gpu.Findings);

        // A re-bind of the same problem reuses every device buffer.
        int before = dev.Reallocations;
        PairOutageScreen.Run(p, dev, 16);
        Assert.Equal(before, dev.Reallocations);
        _out.WriteLine($"{dev.Name}: {dev.KernelNote}; {dev.StreamNote}; outputs page-locked {dev.AllOutputsPageLocked}");
    }
}
