using System.Runtime.InteropServices;
using GridSim.Core.Abstractions;
using GridSim.Core.Analysis;
using GridSim.Core.Analysis.Contingency;
using GridSim.Drivers;

namespace GridSim.Gpu;

/// <summary>
/// The N-2 / N-1-1 pair screen on an AMD device through the native ROCm stack, with no OpenCL: the kernel is HIP C++
/// compiled at first use by hipRTC (<see cref="RocmPairScreenKernel"/>) and launched with <c>hipModuleLaunchKernel</c>.
/// The ROCm counterpart of <see cref="GpuPairScreenBackend"/> (ILGPU, which reaches AMD only through OpenCL; the
/// DigitalOcean ROCm image has no working OpenCL platform, clGetPlatformIDs -1001).
/// <para>
/// <b>Agreement with the CPU reference.</b> The kernel repeats <see cref="PairScreenMath.EvaluatePair"/> operation for
/// operation with FP contraction off, so the design expectation is bit-identical verdicts and loadings; the contract it
/// is held to is the one every pair-screen backend has, agreement within the machine-epsilon bound of
/// <see cref="PairScreenMath"/> (an exact violation is flagged by both). UNVERIFIED ON HARDWARE until
/// <c>RocmPairScreenDeviceTests</c> and the AccelBench ladder (<c>--backend rocm --verify-rows</c>) run on an AMD card.
/// </para>
/// <para>
/// <b>Device frame and pipelining.</b> <see cref="Bind"/> uploads the problem once (branch-major LODF, candidates,
/// islanding flags, base and first-state flows, limits) and keeps it resident; a re-bind of a same-size problem reuses
/// the buffers. Chunks are double-buffered (<see cref="Depth"/> = 2): each slot has its own device outputs, its own
/// pinned host outputs (pinned-heap arrays, page-locked with <c>hipHostRegister</c> when the runtime allows) and a HIP
/// event, so the host compacts chunk n while chunk n+1 runs. Everything goes to one non-blocking HIP stream at the
/// device's lowest priority (<see cref="HipStreams"/>), or the null stream when the runtime refuses one
/// (<see cref="StreamNote"/>).
/// </para>
/// </summary>
public sealed class RocmPairScreenBackend : IPipelinedPairScreenBackend, IPrecisionTiered
{
    /// <summary>Tier B until the device run proves the kernel bit-identical to PairScreenMath (it is built for that:
    /// -ffp-contract=off, the CPU operation order); then it may be raised to A.</summary>
    public PrecisionTier Tier => PrecisionTier.B;

    private readonly object _lock = RocmContext.Lock;
    private readonly IntPtr _function;
    private readonly IntPtr _stream;
    private readonly bool _ownsStream;
    private readonly Slot[] _slots;
    private DeviceArray _cand, _lodf, _islands, _base, _first, _limit;
    private PairScreenProblem? _p;
    private bool _disposed;

    private RocmPairScreenBackend(IntPtr function, string kernelNote)
    {
        _function = function;
        KernelNote = kernelNote;
        lock (_lock)
        {
            _stream = HipStreams.TryCreateLowestPriority(out string note);
            _ownsStream = _stream != IntPtr.Zero;
            StreamNote = _ownsStream ? note : $"the null stream ({note})";
            _slots = new Slot[2];
            for (int s = 0; s < _slots.Length; s++) _slots[s] = new Slot(HipEvent.TryCreate(out _));
        }
    }

    /// <summary>
    /// A backend on the ROCm device, or null with the reason in <paramref name="note"/>: no ROCm device
    /// (<see cref="RocmContext.IsAvailable"/>), no hipRTC, or a kernel that would not compile or load (the hipRTC log is in
    /// the note). The kernel is compiled once per process; later calls reuse it.
    /// </summary>
    public static RocmPairScreenBackend? TryCreate(out string note)
    {
        if (!RocmContext.IsAvailable) { note = RocmContext.DeviceDescription; return null; }
        IntPtr fn = RocmPairScreenKernel.Function(out string kernelNote);
        if (fn == IntPtr.Zero) { note = kernelNote; return null; }
        note = $"{RocmContext.DeviceDescription}; {kernelNote}";
        return new RocmPairScreenBackend(fn, kernelNote);
    }

    /// <summary>As <see cref="TryCreate(out string)"/>, without the reason.</summary>
    public static RocmPairScreenBackend? TryCreate() => TryCreate(out _);

    /// <inheritdoc/>
    public string Name => "rocm" + (_ownsStream ? "+lowprio" : "");

    /// <summary>How the kernel was built (hipRTC version, target, options).</summary>
    public string KernelNote { get; }

    /// <summary>Which stream the backend runs on, and why.</summary>
    public string StreamNote { get; }

    /// <summary>True when every slot's host outputs were page-locked by the HIP runtime (true async copies).</summary>
    public bool AllOutputsPageLocked => _slots.All(s => s.Capacity == 0 || s.PageLocked);

    /// <summary>Bytes the bound problem holds on the device.</summary>
    public long DeviceBytes => _cand.Bytes + _lodf.Bytes + _islands.Bytes + _base.Bytes + _first.Bytes + _limit.Bytes;

    /// <summary>Times a problem buffer had to be (re)allocated; a re-bind of a same-size case adds none.</summary>
    public int Reallocations { get; private set; }

    /// <summary>Chunks in flight: 2 (double buffering).</summary>
    public int Depth => _slots.Length;

    private static readonly double[] NoFirstState = new double[1];

    /// <inheritdoc/>
    public void Bind(PairScreenProblem problem)
    {
        ArgumentNullException.ThrowIfNull(problem);
        ObjectDisposedException.ThrowIf(_disposed, this);
        foreach (Slot s in _slots)
            if (s.Pending) throw new InvalidOperationException("A chunk is still in flight on the old problem; complete it before re-binding.");
        // Branch-major for coalesced reads along j (the kernel's layout), transposed on the host before the lock.
        double[] lodfT = GpuPairScreenBackend.Transpose(problem.Lodf, problem.CandidateCount, problem.BranchCount);
        lock (_lock)
        {
            // Earlier chunks may still be reading the old frame on the stream; the synchronous uploads below are ordered on
            // the null stream, so wait for our stream first.
            Sync();
            Upload(ref _cand, problem.Candidates, "candidates");
            Upload(ref _lodf, lodfT, "LODF");
            Upload(ref _islands, problem.CandidateIslands, "islanding flags");
            Upload(ref _base, problem.BaseFlow, "base flows");
            Upload(ref _first, problem.FirstFlow ?? NoFirstState, "first-state flows");
            Upload(ref _limit, problem.Limit, "limits");
            _p = problem;
        }
    }

    /// <inheritdoc/>
    public void RunChunk(int rowStart, int rowCount, PairScreenChunk output)
    {
        ArgumentNullException.ThrowIfNull(output);
        Submit(0, rowStart, rowCount, output.MaxRows);
        PairScreenChunk done = Complete(0);
        int n = rowCount * done.CandidateCount;
        Array.Copy(done.Status, output.Status, n);
        Array.Copy(done.Violations, output.Violations, n);
        Array.Copy(done.WorstBranch, output.WorstBranch, n);
        Array.Copy(done.WorstLoadingPct, output.WorstLoadingPct, n);
        output.RowStart = rowStart;
        output.RowCount = rowCount;
    }

    /// <summary>The launch shape for a chunk of <paramref name="rowCount"/> rows of a <paramref name="k"/>-candidate grid:
    /// blocks per row and the total block count (one-dimensional grid). Public for the hardware-free shape tests.</summary>
    public static (int BlocksPerRow, uint GridBlocks) LaunchShape(int k, int rowCount)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(k);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(rowCount);
        int perRow = (k + RocmPairScreenKernel.BlockSize - 1) / RocmPairScreenKernel.BlockSize;
        long blocks = (long)perRow * rowCount;
        if (blocks > int.MaxValue) throw new ArgumentOutOfRangeException(nameof(rowCount), "The chunk needs more blocks than one launch takes; use fewer rows.");
        return (perRow, (uint)blocks);
    }

    /// <summary>The kernel arguments for one launch, in the kernel's parameter order (see <see cref="RocmPairScreenKernel.Source"/>).</summary>
    internal static HipKernelArgs Arguments(
        IntPtr cand, IntPtr lodfT, IntPtr islands, IntPtr f, IntPtr g, IntPtr lim,
        int b, int k, int rowStart, int rowCount, int blocksPerRow, PairScreenMode mode,
        IntPtr status, IntPtr viol, IntPtr worst, IntPtr load)
    {
        var a = new HipKernelArgs(RocmPairScreenKernel.ArgumentCount);
        a.Ptr(0, cand).Ptr(1, lodfT).Ptr(2, islands).Ptr(3, f).Ptr(4, g).Ptr(5, lim)
         .Int(6, b).Int(7, k).Int(8, rowStart).Int(9, rowCount).Int(10, blocksPerRow).Int(11, mode == PairScreenMode.NMinus2 ? 0 : 1)
         .Double(12, PairScreenMath.Gamma).Double(13, PairScreenMath.LimitTolerance).Double(14, DistributionFactors.IslandingSensitivityTolerance)
         .Ptr(15, status).Ptr(16, viol).Ptr(17, worst).Ptr(18, load);
        return a;
    }

    /// <inheritdoc/>
    public void Submit(int slot, int rowStart, int rowCount, int maxRows)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        PairScreenProblem p = _p ?? throw new InvalidOperationException("Bind a problem first.");
        if ((uint)slot >= (uint)_slots.Length) throw new ArgumentOutOfRangeException(nameof(slot));
        int kc = p.CandidateCount;
        // #722: the range test subtracts (kc - rowStart cannot overflow once rowStart >= 0); rowStart + rowCount wrapped
        // negative for a start near int.MaxValue and passed. Every range it accepted before is accepted now.
        if (maxRows < 1 || rowCount < 1 || rowCount > maxRows || rowStart < 0 || rowCount > kc - rowStart)
            throw new ArgumentOutOfRangeException(nameof(rowCount));
        long capL = (long)maxRows * kc;
        if (capL > int.MaxValue) throw new ArgumentOutOfRangeException(nameof(maxRows));
        Slot s = _slots[slot];
        if (s.Pending) throw new InvalidOperationException($"Slot {slot} is still in flight; complete it first.");
        (int perRow, uint blocks) = LaunchShape(kc, rowCount);
        lock (_lock)
        {
            s.Ensure((int)capL, maxRows, kc);
            using (HipKernelArgs args = Arguments(_cand.Ptr, _lodf.Ptr, _islands.Ptr, _base.Ptr, _first.Ptr, _limit.Ptr,
                       p.BranchCount, kc, rowStart, rowCount, perRow, p.Mode, s.DStatus.Ptr, s.DViol.Ptr, s.DWorst.Ptr, s.DLoad.Ptr))
            {
                Check(RocmInterop.hipModuleLaunchKernel(_function, blocks, 1, 1, (uint)RocmPairScreenKernel.BlockSize, 1, 1, 0,
                    _stream, args.Pointers, IntPtr.Zero), "hipModuleLaunchKernel");
            }
            // Only this chunk's rows come back, async on the stream, into the slot's pinned host arrays.
            int n = rowCount * kc;
            Check(RocmInterop.hipMemcpyAsync(s.HStatus.Address, s.DStatus.Ptr, (nuint)n, RocmInterop.HipMemcpyKind.DeviceToHost, _stream), "D2H status");
            Check(RocmInterop.hipMemcpyAsync(s.HViol.Address, s.DViol.Ptr, (nuint)n * sizeof(int), RocmInterop.HipMemcpyKind.DeviceToHost, _stream), "D2H violations");
            Check(RocmInterop.hipMemcpyAsync(s.HWorst.Address, s.DWorst.Ptr, (nuint)n * sizeof(int), RocmInterop.HipMemcpyKind.DeviceToHost, _stream), "D2H worst");
            Check(RocmInterop.hipMemcpyAsync(s.HLoad.Address, s.DLoad.Ptr, (nuint)n * sizeof(double), RocmInterop.HipMemcpyKind.DeviceToHost, _stream), "D2H loading");
            s.Recorded = s.Done is not null && s.Done.Record(_stream) == RocmInterop.HipSuccess;
        }
        s.RowStart = rowStart;
        s.RowCount = rowCount;
        s.Pending = true;
    }

    /// <inheritdoc/>
    public PairScreenChunk Complete(int slot)
    {
        if ((uint)slot >= (uint)_slots.Length) throw new ArgumentOutOfRangeException(nameof(slot));
        Slot s = _slots[slot];
        if (!s.Pending) throw new InvalidOperationException($"Slot {slot} has nothing in flight.");
        // Wait for THIS chunk only (its event), outside the device lock so other ROCm work is not held up meanwhile.
        bool waited = s.Recorded && s.Done!.Synchronize() == RocmInterop.HipSuccess;
        if (!waited)
            lock (_lock) Check(RocmInterop.hipStreamSynchronize(_stream), "hipStreamSynchronize");
        s.Pending = false;
        PairScreenChunk c = s.Chunk!;
        c.RowStart = s.RowStart;
        c.RowCount = s.RowCount;
        return c;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            // Nothing may still be copying into the slots' pinned arrays or reading the frame when they are freed.
            try { Sync(); } catch (InvalidOperationException) { /* freeing regardless */ }
            foreach (Slot s in _slots) { s.Pending = false; s.Dispose(); }
            _cand.Free(); _lodf.Free(); _islands.Free(); _base.Free(); _first.Free(); _limit.Free();
            _p = null;
            if (_ownsStream) _ = HipStreams.Destroy(_stream);
        }
    }

    private void Sync() => Check(RocmInterop.hipStreamSynchronize(_stream), "hipStreamSynchronize");

    private void Upload<T>(ref DeviceArray d, T[] host, string what) where T : unmanaged
    {
        long bytes = (long)host.Length * Marshal.SizeOf<T>();
        if (d.Ensure(bytes, what)) Reallocations++;
        GCHandle h = GCHandle.Alloc(host, GCHandleType.Pinned);
        try
        {
            Check(RocmInterop.hipMemcpy(d.Ptr, h.AddrOfPinnedObject(), (nuint)bytes, RocmInterop.HipMemcpyKind.HostToDevice), "H2D " + what);
        }
        finally { h.Free(); }
    }

    private static void Check(int status, string what)
    {
        if (status == RocmInterop.HipSuccess) return;
        throw new InvalidOperationException($"ROCm pair screen: {what} failed ({RocmInterop.HipErrorText(status)}).");
    }

    /// <summary>One device allocation, reused while the size fits exactly.</summary>
    private struct DeviceArray
    {
        public IntPtr Ptr;
        public long Bytes;

        /// <summary>Make it exactly <paramref name="bytes"/> long (at least 1); true when it had to allocate.</summary>
        public bool Ensure(long bytes, string what)
        {
            long want = Math.Max(1, bytes);
            if (Ptr != IntPtr.Zero && Bytes == want) return false;
            Free();
            Check(RocmInterop.hipMalloc(out IntPtr p, (nuint)want), "hipMalloc(" + what + ")");
            Ptr = p;
            Bytes = want;
            return true;
        }

        public void Free()
        {
            if (Ptr != IntPtr.Zero) _ = RocmInterop.hipFree(Ptr);   // teardown: status intentionally ignored
            Ptr = IntPtr.Zero;
            Bytes = 0;
        }
    }

    /// <summary>A pinned-heap host array, page-locked with the HIP runtime when it allows (else pinned managed memory).</summary>
    private sealed class HostArray<T> : IDisposable where T : unmanaged
    {
        public HostArray(int length)
        {
            Array = GC.AllocateUninitializedArray<T>(length, pinned: true);
            Address = length == 0 ? IntPtr.Zero : Marshal.UnsafeAddrOfPinnedArrayElement(Array, 0);
            PageLocked = length > 0 && HipHostRegistration.TryRegister(Address, (ulong)length * (ulong)Marshal.SizeOf<T>(), out _);
        }

        public T[] Array { get; }
        public IntPtr Address { get; }
        public bool PageLocked { get; private set; }

        public void Dispose()
        {
            if (!PageLocked) return;
            PageLocked = false;
            _ = HipHostRegistration.Unregister(Address);
        }
    }

    /// <summary>One in-flight chunk's buffers: device outputs, pinned host outputs (the chunk handed back), and its event.</summary>
    private sealed class Slot(HipEvent? done) : IDisposable
    {
        public readonly HipEvent? Done = done;
        public DeviceArray DStatus, DViol, DWorst, DLoad;
        public HostArray<byte> HStatus = null!;
        public HostArray<int> HViol = null!, HWorst = null!;
        public HostArray<double> HLoad = null!;
        public PairScreenChunk? Chunk;
        public int Capacity, RowStart, RowCount;
        public bool Pending, Recorded;

        public bool PageLocked => HStatus.PageLocked && HViol.PageLocked && HWorst.PageLocked && HLoad.PageLocked;

        /// <summary>(Re)size for chunks of <paramref name="maxRows"/> rows of K = <paramref name="kc"/>. Allocates only when the shape changes.</summary>
        public void Ensure(int cap, int maxRows, int kc)
        {
            if (Capacity == cap && Chunk is not null && Chunk.MaxRows == maxRows && Chunk.CandidateCount == kc) return;
            FreeBuffers();
            DStatus.Ensure(cap, "status");
            DViol.Ensure((long)cap * sizeof(int), "violations");
            DWorst.Ensure((long)cap * sizeof(int), "worst branch");
            DLoad.Ensure((long)cap * sizeof(double), "loading");
            HStatus = new HostArray<byte>(cap);
            HViol = new HostArray<int>(cap);
            HWorst = new HostArray<int>(cap);
            HLoad = new HostArray<double>(cap);
            Chunk = new PairScreenChunk(maxRows, kc, HStatus.Array, HViol.Array, HWorst.Array, HLoad.Array);
            Capacity = cap;
        }

        private void FreeBuffers()
        {
            DStatus.Free(); DViol.Free(); DWorst.Free(); DLoad.Free();
            if (Capacity > 0) { HStatus.Dispose(); HViol.Dispose(); HWorst.Dispose(); HLoad.Dispose(); }
            Chunk = null;
            Capacity = 0;
        }

        public void Dispose()
        {
            FreeBuffers();
            Done?.Dispose();
        }
    }
}
