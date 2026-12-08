using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using GridSim.Core.PowerFlow;
using GridSim.Drivers;
using GridSim.Gpu;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// The ROCm batched dense LU (<see cref="RocmBatchedDenseSolver"/>, rocSOLVER strided-batched getrf / getrs) behind the
/// <c>IBatchedLinearSolver</c> seam, hardware-free. On a box with no ROCm the solver defers to
/// <see cref="CpuBatchedLuSolver"/>, so the comparisons pin the fallback; on an AMD box the same comparisons pin the device
/// to the CPU reference within rounding (the device path is outside the bit-identity contract). The host-side verdict
/// (<c>Assemble</c>: info flag, finite solution, row-relative pivot floor) is driven directly with hand-made factors, and
/// the rocSOLVER / library-table shapes are pinned by reflection. <see cref="RocmBatchedDeviceTests"/> repeats the
/// comparisons where a device is present.
/// </summary>
public class RocmBatchedSeamTests
{
    internal static (double[] A, double[] B) DiagonallyDominant(int count, int n, int seed)
    {
        var rng = new Random(seed);
        var a = new double[count * n * n];
        var b = new double[count * n];
        for (int s = 0; s < count; s++)
            for (int i = 0; i < n; i++)
            {
                double rowAbs = 0;
                for (int j = 0; j < n; j++)
                {
                    if (i == j) continue;
                    double v = rng.NextDouble() * 2 - 1;
                    a[s * n * n + i * n + j] = v;
                    rowAbs += Math.Abs(v);
                }
                a[s * n * n + i * n + i] = rowAbs + 1.0 + rng.NextDouble();
                b[s * n + i] = rng.NextDouble() * 10 - 5;
            }
        return (a, b);
    }

    internal static void AssertAgrees(bool[] okCpu, double[] xCpu, bool[] okDev, double[] xDev)
    {
        Assert.Equal(okCpu, okDev);
        for (int i = 0; i < xCpu.Length; i++)
        {
            if (double.IsNaN(xCpu[i]) || double.IsNaN(xDev[i]))
            {
                Assert.True(double.IsNaN(xCpu[i]) && double.IsNaN(xDev[i]), $"NaN mask differs at {i}: {xCpu[i]} vs {xDev[i]}");
                continue;
            }
            Assert.True(Math.Abs(xCpu[i] - xDev[i]) <= 1e-9 * Math.Max(1.0, Math.Abs(xCpu[i])), $"entry {i}: {xCpu[i]:R} vs {xDev[i]:R}");
        }
    }

    [Fact]
    public void Name_says_rocm()
    {
        Assert.Equal("batched-dense-lu (gpu/rocm)", new RocmBatchedDenseSolver().Name);
    }

    [Fact]
    public void A_batch_agrees_with_the_cpu_batched_reference()
    {
        (double[] a, double[] b) = DiagonallyDominant(12, 9, 20261205);
        double[] a1 = (double[])a.Clone(), b1 = (double[])b.Clone();
        double[] a2 = (double[])a.Clone(), b2 = (double[])b.Clone();
        bool[] okCpu = new CpuBatchedLuSolver().SolveBatch(12, 9, a1, b1);
        bool[] okDev = new RocmBatchedDenseSolver().SolveBatch(12, 9, a2, b2);
        Assert.All(okCpu, Assert.True);
        AssertAgrees(okCpu, b1, okDev, b2);
    }

    [Fact]
    public void A_singular_system_is_nan_and_does_not_touch_its_neighbours()
    {
        const int count = 3, n = 3;
        (double[] a, double[] b) = DiagonallyDominant(count, n, 7);
        // System 1: a repeated row (exactly singular).
        for (int j = 0; j < n; j++) a[1 * n * n + 1 * n + j] = a[1 * n * n + 0 * n + j];
        double[] a1 = (double[])a.Clone(), b1 = (double[])b.Clone();
        double[] a2 = (double[])a.Clone(), b2 = (double[])b.Clone();
        bool[] okCpu = new CpuBatchedLuSolver().SolveBatch(count, n, a1, b1);
        bool[] okDev = new RocmBatchedDenseSolver().SolveBatch(count, n, a2, b2);
        Assert.Equal(new[] { true, false, true }, okDev);
        Assert.All(b2.Skip(n).Take(n), x => Assert.True(double.IsNaN(x)));
        AssertAgrees(okCpu, b1, okDev, b2);
    }

    [Fact]
    public void Malformed_arguments_throw_and_an_empty_batch_is_all_true()
    {
        var s = new RocmBatchedDenseSolver();
        Assert.Throws<ArgumentOutOfRangeException>(() => s.SolveBatch(-1, 2, new double[4], new double[2]));
        Assert.Throws<ArgumentException>(() => s.SolveBatch(2, 2, new double[7], new double[4]));
        Assert.Throws<ArgumentException>(() => s.SolveBatch(2, 2, new double[8], new double[3]));
        Assert.Empty(s.SolveBatch(0, 4, Array.Empty<double>(), Array.Empty<double>()));
        Assert.Equal(new[] { true, true }, s.SolveBatch(2, 0, Array.Empty<double>(), Array.Empty<double>()));
    }

    // ---- the host-side verdict, with hand-made factors (no device needed) ----

    private static double[] Floors(params double[] rowScales)
    {
        var f = (double[])rowScales.Clone();
        GridSim.Core.Numerics.NumericTolerances.ToRowPivotFloors(f, rowScales.Max());
        return f;
    }

    [Fact]
    public void Assemble_keeps_a_good_system_and_masks_info_nonfinite_and_near_singular_ones()
    {
        const int n = 2, count = 4;
        // Column-major 2x2 factors per system; identity pivots (1-based, no swap).
        double[] lu =
        {
            2, 0, 0, 3,          // s0: U = diag(2, 3): fine
            2, 0, 0, 3,          // s1: fine factors but info = 1 (device said exactly singular)
            2, 0, 0, 3,          // s2: fine factors but a non-finite solution
            2, 0, 0, 1e-13,      // s3: second pivot below 1e-12 x its row scale (1.0)
        };
        int[] ipiv = { 1, 2, 1, 2, 1, 2, 1, 2 };
        int[] info = { 0, 1, 0, 0 };
        double[] floors = Floors(2, 3).Concat(Floors(2, 3)).Concat(Floors(2, 3)).Concat(Floors(2, 1)).ToArray();
        double[] x = { 1, 2, 1, 2, double.PositiveInfinity, 2, 1, 2 };
        var b = new double[count * n];
        bool[] ok = RocmBatchedDenseSolver.Assemble(count, n, lu, ipiv, info, floors, x, b);
        Assert.Equal(new[] { true, false, false, false }, ok);
        Assert.Equal(1.0, b[0]);
        Assert.Equal(2.0, b[1]);
        Assert.All(b.Skip(2), v => Assert.True(double.IsNaN(v)));
    }

    [Fact]
    public void Assemble_fails_loud_on_a_pivot_vector_outside_getrf_range()
    {
        double[] lu = { 2, 0, 0, 3 };
        int[] ipiv = { 0, 2 };   // 0 is not a 1-based pivot
        Assert.Throws<InvalidOperationException>(() =>
            RocmBatchedDenseSolver.Assemble(1, 2, lu, ipiv, new[] { 0 }, Floors(2, 3), new double[] { 1, 1 }, new double[2]));
    }

    [Fact]
    public void Without_a_device_the_probe_says_why_and_counts_no_device_batch()
    {
        if (RocmContext.IsAvailable) return;   // on an AMD box RocmBatchedDeviceTests covers the device side
        Assert.False(RocmBatchedDenseSolver.IsAvailable);
        Assert.False(string.IsNullOrWhiteSpace(RocmBatchedDenseSolver.AvailabilityNote));
        long before = RocmBatchedDenseSolver.DeviceBatches;
        (double[] a, double[] b) = DiagonallyDominant(2, 3, 1);
        new RocmBatchedDenseSolver().SolveBatch(2, 3, a, b);
        Assert.Equal(before, RocmBatchedDenseSolver.DeviceBatches);
    }

    // ---- the rocSOLVER P/Invoke shapes and the library table ----

    private static readonly Type Interop =
        typeof(RocmDenseLinearSolver).Assembly.GetType("GridSim.Gpu.RocmInterop")
        ?? throw new InvalidOperationException("GridSim.Gpu.RocmInterop not found.");

    private static MethodInfo Method(string name) =>
        Interop.GetMethod(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
        ?? throw new InvalidOperationException($"{name} missing");

    [Fact]
    public void Rocsolver_strided_batched_signatures_match_rocsolver_functions_h()
    {
        // getrf(handle, m, n, A, lda, strideA, ipiv, strideP, info, batch_count)
        ParameterInfo[] f = Method("rocsolver_dgetrf_strided_batched").GetParameters();
        Assert.Equal(10, f.Length);
        Assert.Equal(typeof(long), f[5].ParameterType);   // rocblas_stride is int64_t
        Assert.Equal(typeof(long), f[7].ParameterType);
        Assert.Equal(typeof(int), f[9].ParameterType);    // rocblas_int batch_count

        // getrs(handle, trans, n, nrhs, A, lda, strideA, ipiv, strideP, B, ldb, strideB, batch_count)
        ParameterInfo[] s = Method("rocsolver_dgetrs_strided_batched").GetParameters();
        Assert.Equal(13, s.Length);
        Assert.Equal(typeof(long), s[6].ParameterType);
        Assert.Equal(typeof(long), s[8].ParameterType);
        Assert.Equal(typeof(long), s[11].ParameterType);
        Assert.True(s[1].ParameterType.IsEnum);
        Assert.Equal(111, Convert.ToInt32(Enum.Parse(s[1].ParameterType, "None")));   // rocblas_operation_none

        foreach (string name in new[] { "rocsolver_dgetrf_strided_batched", "rocsolver_dgetrs_strided_batched" })
        {
            DllImportAttribute dll = Method(name).GetCustomAttribute<DllImportAttribute>()!;
            Assert.Equal("rocsolver", dll.Value);
            Assert.Equal(name, dll.EntryPoint);
        }
    }

    [Fact]
    public void The_library_table_knows_rocsolver_and_hiprtc_as_amd_names()
    {
        Assert.True(NativeDriverLibraries.IsRocm(NativeDriverLibraries.RocSolver));
        Assert.True(NativeDriverLibraries.IsRocm(NativeDriverLibraries.HipRtc));
        Assert.Contains("librocsolver.so", NativeDriverLibraries.Candidates(NativeDriverLibraries.RocSolver));
        Assert.Contains("libhiprtc.so", NativeDriverLibraries.Candidates(NativeDriverLibraries.HipRtc));
        Assert.Equal("rocsolver", NativeDriverLibraries.RocSolver);
        Assert.Equal("hiprtc", NativeDriverLibraries.HipRtc);
    }

    [Fact]
    public void Versioned_siblings_find_a_newer_soname_and_ignore_other_files()
    {
        using var dir = TestTemp.NewDir("rocm-lib-");
        foreach (string f in new[] { "libhiprtc.so.10", "libhiprtc.so.10.2.0", "libhiprtc.so.bak", "librocblas.so.5" })
            File.WriteAllText(Path.Combine(dir.Path, f), "");
        IReadOnlyList<string> found = NativeDriverLibraries.VersionedSiblings(NativeDriverLibraries.HipRtc, dir.Path);
        Assert.Equal(new[] { "libhiprtc.so.10", "libhiprtc.so.10.2.0" }, found.Select(Path.GetFileName).ToArray());
        Assert.Empty(NativeDriverLibraries.VersionedSiblings(NativeDriverLibraries.Nvml, dir.Path));
        Assert.Empty(NativeDriverLibraries.VersionedSiblings(NativeDriverLibraries.HipRtc, Path.Combine(dir.Path, "missing")));
    }

    [Fact]
    public void The_accelerator_tier_offers_rocm()
    {
        Assert.Contains("rocm", AcceleratorTierDevices.Kinds);
        var template = new GridSim.Core.Scheduling.AcceleratorTierOptions();
        GridSim.Core.Scheduling.AcceleratorTierOptions? opt = AcceleratorTierDevices.TryFor("rocm", template, out string note);
        if (RocmContext.IsAvailable && opt is not null)
        {
            Assert.Equal("rocm", opt.BackendLabel);
            Assert.NotNull(opt.BackendFactory);
        }
        else
        {
            Assert.Null(opt);
            Assert.StartsWith("no usable rocm device", note, StringComparison.Ordinal);
        }
    }
}
