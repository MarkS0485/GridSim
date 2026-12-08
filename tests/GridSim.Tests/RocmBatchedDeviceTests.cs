using System;
using GridSim.Core.Analysis;
using GridSim.Core.Model;
using GridSim.Core.PowerFlow;
using GridSim.Gpu;
using Xunit;
using Xunit.Abstractions;

namespace GridSim.Tests;

/// <summary>
/// The ROCm batched dense LU (rocSOLVER strided-batched getrf / getrs) on a real AMD device. Runs only where a ROCm device
/// is present (<see cref="RocmDeviceFactAttribute"/>; elsewhere reported skipped with the reason) and asserts that the
/// device path ran (<see cref="RocmBatchedDenseSolver.DeviceBatches"/> moved), so a pass means rocSOLVER did the work.
/// Agreement with <see cref="CpuBatchedLuSolver"/> is to rounding (1e-9 relative), with an identical NaN mask: the device
/// path is outside the bit-identity contract. Device run only.
/// </summary>
public class RocmBatchedDeviceTests
{
    private readonly ITestOutputHelper _out;

    public RocmBatchedDeviceTests(ITestOutputHelper output) => _out = output;

    private void RequireDevice()
    {
        Assert.True(RocmContext.IsAvailable, "the ROCm device vanished after discovery");
        Assert.True(RocmBatchedDenseSolver.IsAvailable, RocmBatchedDenseSolver.AvailabilityNote);
        _out.WriteLine($"device: {RocmContext.DeviceDescription}; {RocmBatchedDenseSolver.AvailabilityNote}");
    }

    private void SolveAndCompare(int count, int n, int seed, Action<double[]>? corrupt = null)
    {
        RequireDevice();
        (double[] a, double[] b) = RocmBatchedSeamTests.DiagonallyDominant(count, n, seed);
        corrupt?.Invoke(a);
        double[] a1 = (double[])a.Clone(), b1 = (double[])b.Clone();
        double[] a2 = (double[])a.Clone(), b2 = (double[])b.Clone();
        bool[] okCpu = new CpuBatchedLuSolver().SolveBatch(count, n, a1, b1);
        long before = RocmBatchedDenseSolver.DeviceBatches;
        bool[] okDev = new RocmBatchedDenseSolver().SolveBatch(count, n, a2, b2);
        Assert.Equal(before + 1, RocmBatchedDenseSolver.DeviceBatches);
        Assert.Equal(0, RocmBatchedDenseSolver.OutOfMemoryFallbacks);
        RocmBatchedSeamTests.AssertAgrees(okCpu, b1, okDev, b2);
        Assert.Equal(a, a2);   // the device path never writes aFlat
    }

    [RocmDeviceFact]
    public void Small_batch_matches_the_cpu_batch_on_the_device() => SolveAndCompare(16, 8, 11);

    [RocmDeviceFact]
    public void Batchsolve_default_shape_matches_the_cpu_batch_on_the_device() => SolveAndCompare(64, 64, 20260725);

    [RocmDeviceFact]
    public void Large_batch_matches_the_cpu_batch_on_the_device() => SolveAndCompare(1024, 32, 5);

    [RocmDeviceFact]
    public void Singular_and_near_singular_systems_are_masked_on_the_device() =>
        SolveAndCompare(8, 6, 3, a =>
        {
            const int n = 6;
            for (int j = 0; j < n; j++) a[2 * n * n + 4 * n + j] = a[2 * n * n + 1 * n + j];   // system 2: exactly singular
            for (int j = 0; j < n; j++) a[5 * n * n + 3 * n + j] = 0.0;                         // system 5: a zero row
        });

    [RocmDeviceFact]
    public void A_nan_entry_masks_only_its_own_system_on_the_device() =>
        SolveAndCompare(4, 5, 9, a => a[1 * 25 + 7] = double.NaN);

    [RocmDeviceFact]
    public void The_batched_contingency_sweep_runs_on_rocm_and_matches_the_cpu_sweep_to_rounding()
    {
        RequireDevice();
        GridModel model = S10TestSupport.LoadMatpower("lib/case14.m").Model;
        var cpu = ContingencyAnalysis.ScreenBranchesBatched(model, null, null, 4);
        long before = RocmBatchedDenseSolver.DeviceBatches;
        var dev = ContingencyAnalysis.ScreenBranchesBatched(model, new DenseBatchSparseAdapter(new RocmBatchedDenseSolver()), null, 4);
        Assert.True(RocmBatchedDenseSolver.DeviceBatches > before, "no batch reached the device");
        Assert.Equal(cpu.Count, dev.Count);
        for (int i = 0; i < cpu.Count; i++)
        {
            Assert.Equal(cpu[i].Converged, dev[i].Converged);
            Assert.Equal(cpu[i].Islanded, dev[i].Islanded);
            Assert.Equal(cpu[i].Violations.Count, dev[i].Violations.Count);
        }
    }
}
