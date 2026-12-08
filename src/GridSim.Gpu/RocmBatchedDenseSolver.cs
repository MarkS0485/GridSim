using GridSim.Core.Abstractions;
using GridSim.Core.Numerics;
using GridSim.Core.PowerFlow;

namespace GridSim.Gpu;

/// <summary>
/// AMD ROCm batched dense linear solver: solves <c>count</c> independent <c>n x n</c> systems <c>A_s x_s = b_s</c> with
/// rocSOLVER's strided-batched LU (<c>rocsolver_dgetrf_strided_batched</c> + <c>rocsolver_dgetrs_strided_batched</c>), the
/// ROCm counterpart of <see cref="GpuBatchedDenseSolver"/> (ILGPU, CUDA / OpenCL) behind the same
/// <see cref="IBatchedLinearSolver"/> seam.
/// <para>
/// <b>Sequence (one host synchronisation per batch).</b> Under one <see cref="RocmContext.Lock"/> acquisition: two
/// host-to-device copies (every system's matrix, packed column-major, and every right-hand side), the batched
/// factorisation and the batched solve queued back to back on the handle's stream with no host stall between them, ONE
/// <c>hipDeviceSynchronize</c>, then four device-to-host copies (the per-system info flags, the pivots, the factors and
/// the solutions). The factors come back because the near-singular verdict is taken on the host, below.
/// </para>
/// <para>
/// <b>Singular systems (the seam's convention).</b> A singular system never fails the batch. A system is reported solved
/// only when (1) rocSOLVER's info for it is 0 (no EXACTLY zero pivot), (2) every pivot of its factors clears the CPU
/// LU's row-relative floor (<see cref="NumericTolerances.FirstSingularPivot(ReadOnlySpan{double}, int, ReadOnlySpan{int}, ReadOnlySpan{double})"/>,
/// the check <see cref="RocmDenseLinearSolver"/> makes after its own getrf) and (3) every entry of its solution is finite.
/// Otherwise its segment of <c>bFlat</c> is filled with <see cref="double.NaN"/> and its flag is false; the other systems
/// are unaffected (each lives in its own strided slice on the device). <c>aFlat</c> is never written.
/// </para>
/// <para>
/// <b>Agreement with the CPU (outside the bit-identity contract).</b> rocSOLVER's getrf is a blocked, device-ordered
/// partial-pivoting LU that may use fused multiply-adds, so the solutions agree with <see cref="CpuBatchedLuSolver"/> to
/// rounding, not to the bit, exactly as the other GPU solvers (see the <see cref="NewtonRaphsonPowerFlow"/> class
/// comment). The pass bar is the one <c>batchsolve</c> applies to every device backend
/// (<c>CliDefaults.BatchedSolveAgreementTolerance</c>, 1e-6 absolute, and an identical NaN mask). A matrix whose pivot
/// lies within rounding of the 1e-12 row floor can get a different verdict on the device than on the CPU; that is stated,
/// not hidden.
/// </para>
/// <para>
/// <b>Fallbacks.</b> No ROCm device, or no rocSOLVER library: the whole call defers to <see cref="CpuBatchedLuSolver"/>
/// (bit-identical to it, since it IS it), so this is always safe to construct and call. Running out of device memory
/// (GR-475's rule) also falls back to the CPU batch, counted in <see cref="OutOfMemoryFallbacks"/> and said on stderr.
/// Any other device fault fails loud with <see cref="InvalidOperationException"/>: an unknown device result is never
/// reported as a solution.
/// </para>
/// UNVERIFIED ON HARDWARE as written (December 2026): the P/Invoke shapes follow rocsolver-functions.h; the first device
/// run is <c>batchsolve --gpu=rocm</c> and <c>RocmBatchedDeviceTests</c> on the next MI300X slot.
/// </summary>
public sealed class RocmBatchedDenseSolver : IBatchedLinearSolver, IPrecisionTiered
{
    /// <summary>Tier B: FP64 on the device, agreeing with the CPU LU to rounding (not bitwise); confirm reported results on the CPU.</summary>
    public PrecisionTier Tier => PrecisionTier.B;

    private static readonly Lazy<(bool Available, string Note)> Probe = new(ProbeNow, LazyThreadSafetyMode.ExecutionAndPublication);
    private static long _oomFallbacks, _deviceBatches;

    /// <inheritdoc/>
    public string Name => "batched-dense-lu (gpu/rocm)";

    /// <summary>True when a ROCm device is present (<see cref="RocmContext.IsAvailable"/>) AND rocSOLVER loads by the
    /// P/Invokes' own route. Never throws.</summary>
    public static bool IsAvailable => Probe.Value.Available;

    /// <summary>Why <see cref="IsAvailable"/> is what it is (for <c>gpucheck</c>-style reports).</summary>
    public static string AvailabilityNote => Probe.Value.Note;

    /// <summary>Batches that ran on the device in this process.</summary>
    public static long DeviceBatches => Interlocked.Read(ref _deviceBatches);

    /// <summary>Batches that ran out of device memory and were solved by the CPU batch instead (GR-475's rule).</summary>
    public static long OutOfMemoryFallbacks => Interlocked.Read(ref _oomFallbacks);

    private static (bool, string) ProbeNow()
    {
        if (!RocmContext.IsAvailable) return (false, RocmContext.DeviceDescription);
        try
        {
            return RocmInterop.TryLoadLikePInvoke(RocmInterop.RocSolverLib)
                ? (true, $"rocSOLVER strided-batched LU on {RocmContext.DeviceDescription}")
                : (false, $"ROCm HIP present but '{RocmInterop.RocSolverLib}' library missing; the batched solve runs on the CPU");
        }
        catch (Exception ex)
        {
            return (false, $"rocSOLVER probe failed ({ex.GetType().Name}: {ex.Message}); the batched solve runs on the CPU");
        }
    }

    /// <inheritdoc/>
    public bool[] SolveBatch(int count, int n, double[] aFlat, double[] bFlat)
    {
        ArgumentNullException.ThrowIfNull(aFlat);
        ArgumentNullException.ThrowIfNull(bFlat);
        if (count < 0 || n < 0) throw new ArgumentOutOfRangeException(nameof(count), "count and n must be non-negative.");
        if (aFlat.Length < (long)count * n * n) throw new ArgumentException("aFlat is too short for count*n*n.", nameof(aFlat));
        if (bFlat.Length < (long)count * n) throw new ArgumentException("bFlat is too short for count*n.", nameof(bFlat));

        // No device (or a trivial batch): the CPU reference IS the fallback, per the seam's contract.
        if (count == 0 || n == 0 || !IsAvailable)
            return new CpuBatchedLuSolver().SolveBatch(count, n, aFlat, bFlat);

        long nn = (long)n * n;
        long total = nn * count;

        // Column-major pack per system (LAPACK layout: element (i, j) of system s at s*n*n + j*n + i), and each system's
        // row scales for its own row-relative pivot floor, as GpuBatchedDenseSolver forms them (a NaN entry never wins a
        // comparison, so it does not reach the floors; the system then fails on its non-finite solution instead).
        var aCol = new double[total];
        var floors = new double[(long)count * n];
        Parallel.For(0, count, s =>
        {
            long aBase = s * nn;
            long fBase = (long)s * n;
            double aNorm = 0.0;
            for (int i = 0; i < n; i++)
            {
                long aRow = aBase + (long)i * n;
                double rowMax = 0.0;
                for (int j = 0; j < n; j++)
                {
                    double v = aFlat[aRow + j];
                    aCol[aBase + (long)j * n + i] = v;
                    double av = Math.Abs(v);
                    if (av > rowMax) rowMax = av;
                }
                floors[fBase + i] = rowMax;
                if (rowMax > aNorm) aNorm = rowMax;
            }
            NumericTolerances.ToRowPivotFloors(floors.AsSpan((int)fBase, n), aNorm);
        });

        var x = new double[(long)count * n];
        Array.Copy(bFlat, x, x.Length);
        var info = new int[count];
        var ipiv = new int[(long)count * n];

        try
        {
            RunOnDevice(count, n, aCol, x, ipiv, info);   // aCol comes back holding the factors
        }
        catch (RocmOutOfMemoryException ex)
        {
            Interlocked.Increment(ref _oomFallbacks);
            Console.Error.WriteLine($"GridSim: {ex.Message} The batch of {count} systems was solved on the CPU (batched dense LU) instead.");
            return new CpuBatchedLuSolver().SolveBatch(count, n, aFlat, bFlat);
        }
        Interlocked.Increment(ref _deviceBatches);

        return Assemble(count, n, aCol, ipiv, info, floors, x, bFlat);
    }

    /// <summary>
    /// The host-side verdict and write-back, separated so the hardware-free tests can drive it with factors and pivots of
    /// their own: system s is solved when <paramref name="info"/>[s] is 0, its solution is finite and its factors clear
    /// the row floors; its solution then goes into <paramref name="bFlat"/>, otherwise NaN does. A pivot vector outside
    /// getrf's range on a system that otherwise looks solved is a malformed device result and fails loud.
    /// </summary>
    internal static bool[] Assemble(int count, int n, double[] luCol, int[] ipiv, int[] info, double[] floors, double[] x, double[] bFlat)
    {
        long nn = (long)n * n;
        var ok = new bool[count];
        Exception? malformed = null;
        Parallel.For(0, count, s =>
        {
            long xOff = (long)s * n;
            bool good = info[s] == 0;
            for (int i = 0; i < n && good; i++) good = double.IsFinite(x[xOff + i]);
            if (good)
            {
                try
                {
                    good = NumericTolerances.FirstSingularPivot(
                        luCol.AsSpan((int)(s * nn), (int)nn), n, ipiv.AsSpan((int)xOff, n), floors.AsSpan((int)xOff, n)) < 0;
                }
                catch (ArgumentException ex)
                {
                    Interlocked.CompareExchange(ref malformed, new InvalidOperationException(
                        $"ROCm batched solve: system {s} came back with a malformed pivot vector ({ex.Message}).", ex), null);
                    good = false;
                }
            }
            if (good) Array.Copy(x, xOff, bFlat, xOff, n);
            else Array.Fill(bFlat, double.NaN, (int)xOff, n);
            ok[s] = good;
        });
        if (malformed is not null) throw malformed;
        return ok;
    }

    /// <summary>Factor and solve the packed batch on the device: one lock, two uploads, getrf + getrs, ONE synchronisation,
    /// four downloads. <paramref name="aCol"/> is replaced by the factors, <paramref name="x"/> by the solutions.</summary>
    private static void RunOnDevice(int count, int n, double[] aCol, double[] x, int[] ipiv, int[] info)
    {
        long nn = (long)n * n;
        nuint aBytes = (nuint)aCol.LongLength * sizeof(double);
        nuint xBytes = (nuint)x.LongLength * sizeof(double);
        nuint pivBytes = (nuint)ipiv.LongLength * sizeof(int);
        nuint infoBytes = (nuint)info.LongLength * sizeof(int);

        lock (RocmContext.Lock)
        {
            IntPtr handle = IntPtr.Zero, dA = IntPtr.Zero, dX = IntPtr.Zero, dPiv = IntPtr.Zero, dInfo = IntPtr.Zero;
            try
            {
                CheckBlas(RocmInterop.rocblas_create_handle(out handle), "rocblas_create_handle");
                CheckHip(RocmInterop.hipMalloc(out dA, aBytes), "hipMalloc(A)");
                CheckHip(RocmInterop.hipMalloc(out dX, xBytes), "hipMalloc(b)");
                CheckHip(RocmInterop.hipMalloc(out dPiv, pivBytes), "hipMalloc(ipiv)");
                CheckHip(RocmInterop.hipMalloc(out dInfo, infoBytes), "hipMalloc(info)");

                CheckHip(RocmInterop.hipMemcpy(dA, aCol, aBytes, RocmInterop.HipMemcpyKind.HostToDevice), "H2D A");
                CheckHip(RocmInterop.hipMemcpy(dX, x, xBytes, RocmInterop.HipMemcpyKind.HostToDevice), "H2D b");

                // Every system: A_s = P_s L_s U_s in place (stride n*n), pivots at stride n, one info flag each.
                CheckBlas(RocmInterop.rocsolver_dgetrf_strided_batched(handle, n, n, dA, n, nn, dPiv, n, dInfo, count),
                    "rocsolver_dgetrf_strided_batched");
                // Every system: x_s = A_s^-1 b_s with its own factors (one right-hand side, ldb = n, stride n). A singular
                // system's slice may fill with Inf / NaN; no other slice is touched.
                CheckBlas(RocmInterop.rocsolver_dgetrs_strided_batched(handle, RocmInterop.RocsparseOperation.None, n, 1,
                        dA, n, nn, dPiv, n, dX, n, n, count),
                    "rocsolver_dgetrs_strided_batched");

                CheckHip(RocmInterop.hipDeviceSynchronize(), "hipDeviceSynchronize");   // the batch's one host synchronisation

                CheckHip(RocmInterop.hipMemcpy(info, dInfo, infoBytes, RocmInterop.HipMemcpyKind.DeviceToHost), "D2H info");
                CheckHip(RocmInterop.hipMemcpy(ipiv, dPiv, pivBytes, RocmInterop.HipMemcpyKind.DeviceToHost), "D2H ipiv");
                CheckHip(RocmInterop.hipMemcpy(aCol, dA, aBytes, RocmInterop.HipMemcpyKind.DeviceToHost), "D2H LU");
                CheckHip(RocmInterop.hipMemcpy(x, dX, xBytes, RocmInterop.HipMemcpyKind.DeviceToHost), "D2H x");
            }
            finally
            {
                // teardown: status intentionally ignored (freeing resources on cleanup)
                if (dInfo != IntPtr.Zero) _ = RocmInterop.hipFree(dInfo);
                if (dPiv != IntPtr.Zero) _ = RocmInterop.hipFree(dPiv);
                if (dX != IntPtr.Zero) _ = RocmInterop.hipFree(dX);
                if (dA != IntPtr.Zero) _ = RocmInterop.hipFree(dA);
                if (handle != IntPtr.Zero) _ = RocmInterop.rocblas_destroy_handle(handle);
            }
        }
    }

    /// <summary>Throw for a non-success rocBLAS / rocSOLVER status (an allocation failure as
    /// <see cref="RocmOutOfMemoryException"/>, GR-475).</summary>
    internal static void CheckBlas(int status, string what)
    {
        if (status == RocmInterop.RocBlasStatusSuccess) return;
        string text = $"ROCm batched solve: {what} failed (rocblas status={status}).";
        if (status == RocmInterop.RocBlasStatusMemoryError) throw new RocmOutOfMemoryException(text);
        throw new InvalidOperationException(text);
    }

    /// <summary>Throw for a non-success HIP status (hipErrorOutOfMemory as <see cref="RocmOutOfMemoryException"/>, GR-475).</summary>
    internal static void CheckHip(int status, string what)
    {
        if (status == RocmInterop.HipSuccess) return;
        string text = $"ROCm batched solve: {what} failed (hipError={status}).";
        if (status == RocmInterop.HipErrorOutOfMemory) throw new RocmOutOfMemoryException(text);
        throw new InvalidOperationException(text);
    }
}
