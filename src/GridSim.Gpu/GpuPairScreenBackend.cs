using GridSim.Core.Analysis;
using GridSim.Core.Analysis.Contingency;
using GridSim.Drivers;
using ILGPU;
using ILGPU.Runtime;
using ILGPU.Runtime.Cuda;

namespace GridSim.Gpu;

/// <summary>
/// experiment/accel-tier: the N-2 / N-1-1 pair screen on an ILGPU accelerator (CUDA, OpenCL, or ILGPU's CPU accelerator for
/// tests). One thread per pair; each thread runs the loop of <see cref="PairScreenMath.EvaluatePair"/> over the monitored
/// branches in the same order. The problem is uploaded once by <see cref="Bind"/> (the device frame) and stays resident;
/// each chunk allocates nothing and copies back only its per-pair verdicts.
/// <para>
/// <b>Agreement with the CPU reference.</b> Not bit for bit (the device may contract a multiply and an add into an FMA, which
/// removes a rounding); within the machine-epsilon bound of <see cref="PairScreenMath"/>, which is evaluated here exactly as
/// on the CPU, so an exact violation is flagged by both.
/// </para>
/// <para>
/// <b>Stream.</b> On CUDA every upload, launch and copy goes to a non-blocking stream at the device's LOWEST priority, made
/// by the stock driver through GridSim.Drivers (<see cref="CudaStreams"/>) and handed to ILGPU, so the bulk tier yields to
/// other GridSim work on the card and synchronises only its own stream, never the whole device. Elsewhere (OpenCL, the CPU
/// accelerator), or if the driver refuses, the accelerator's default stream is used; <see cref="StreamNote"/> says which.
/// </para>
/// <para>
/// <b>Frame and overlap (plan phases 2 and "pinned staging").</b> The problem goes up through a <see cref="DeviceFrame"/>:
/// persistent device buffers fed from pinned staging, uploaded async on the bulk stream, so a re-bind of a same-size case
/// allocates nothing and does not block the host. Chunk outputs are double-buffered (<see cref="Depth"/> = 2): each slot
/// has its own device outputs, pinned host outputs and completion event, so the driver loop compacts chunk n on the host
/// while chunk n+1 runs on the device.
/// </para>
/// </summary>
public sealed class GpuPairScreenBackend : IPipelinedPairScreenBackend
{
    /// <summary>How the LODF columns sit in device memory.</summary>
    public enum LodfLayout
    {
        /// <summary>Branch-major, <c>Lt[l * K + i] = L[l, cand i]</c>, launched with the second outage j as the fastest
        /// thread index: at every step of the branch loop the threads of a warp read consecutive addresses (coalesced),
        /// and the first-outage column is one broadcast address. The default.</summary>
        BranchMajor,

        /// <summary>Candidate-major, as the CPU reference holds it (<c>L[i * B + l]</c>), launched with the row index fastest:
        /// the threads of a warp read addresses B apart (one memory transaction each). Kept to measure the difference.</summary>
        CandidateMajor,

        /// <summary>experiment/accel-tier ("kernel shape"): branch-major in memory, launched in explicit groups that all
        /// share one first outage (one row of the pair grid). Each group stages a tile of branches' first-outage column
        /// L[l, i], base or first-state flow and limit in shared memory once; every thread then reads them from there,
        /// and only the second-outage column L[l, j] comes from global memory (coalesced). The same arithmetic in the
        /// same order as the other layouts. Kept selectable to measure against <see cref="BranchMajor"/>.</summary>
        BranchMajorTiled,
    }

    /// <summary>Branches staged in shared memory per tile (three doubles each: 6 KiB per group).</summary>
    private const int TileBranches = 256;

    /// <summary>Preferred threads per group of the tiled kernel (along the second outage j); the accelerator's own limits
    /// cap it (ILGPU's CPU accelerator allows 16 per dimension). The kernel reads the size from Group.DimX.</summary>
    private const int TileGroupSize = 128;

    private readonly int _tileGroup;

    private readonly Accelerator _acc;
    private readonly object _lock;
    private readonly Action<AcceleratorStream, Index2D, ArrayView<int>, ArrayView<double>, ArrayView<byte>, ArrayView<double>, ArrayView<double>,
        ArrayView<double>, KernelParams, ArrayView<byte>, ArrayView<int>, ArrayView<int>, ArrayView<double>> _kernel;
    private readonly Action<AcceleratorStream, KernelConfig, ArrayView<int>, ArrayView<double>, ArrayView<byte>, ArrayView<double>,
        ArrayView<double>, ArrayView<double>, KernelParams, ArrayView<byte>, ArrayView<int>, ArrayView<int>, ArrayView<double>>? _tiledKernel;
    private readonly AcceleratorStream _stream;
    private readonly bool _ownsStream;

    private readonly DeviceFrame _frame;
    private readonly OutputSlot[] _slots;
    private ArrayView1D<int, Stride1D.Dense> _cand;
    private ArrayView1D<double, Stride1D.Dense> _lodf, _base, _first, _limit;
    private ArrayView1D<byte, Stride1D.Dense> _islands;
    private PairScreenProblem? _p;
    private long _tick;
    private readonly LodfLayout _layout;
    private static readonly double[] NoFirstState = new double[1];

    /// <summary>Chunks in flight: 2 (double buffering).</summary>
    public int Depth => _slots.Length;

    /// <summary>The device frame the problem lives in (diagnostics: reallocations, bytes, page-locking).</summary>
    public DeviceFrame Frame => _frame;

    /// <summary>Use the shared accelerator of <paramref name="type"/> from <see cref="GpuContext"/> (serialised on its lock).</summary>
    public static GpuPairScreenBackend? TryCreate(AcceleratorType type)
    {
        // #1023: initialise outside the device lock (lock order InitLock then Lock), then read the accelerator and build on
        // it under the lock, so a GpuContext.Shutdown cannot dispose it in between.
        if (!GpuContext.IsAvailableFor(type)) return null;
        lock (GpuContext.Lock)
        {
            Accelerator? acc = GpuContext.AcceleratorUnderLock(type);
            return acc is null ? null : new GpuPairScreenBackend(acc, GpuContext.Lock, type.ToString().ToLowerInvariant());
        }
    }

    /// <summary>As <see cref="TryCreate(AcceleratorType)"/>, with a chosen device layout.</summary>
    public static GpuPairScreenBackend? TryCreate(AcceleratorType type, LodfLayout layout)
    {
        // #1023: as TryCreate(type).
        if (!GpuContext.IsAvailableFor(type)) return null;
        lock (GpuContext.Lock)
        {
            Accelerator? acc = GpuContext.AcceleratorUnderLock(type);
            return acc is null ? null : new GpuPairScreenBackend(acc, GpuContext.Lock, type.ToString().ToLowerInvariant(), layout);
        }
    }

    /// <summary>Run on <paramref name="accelerator"/>; every device touch takes <paramref name="deviceLock"/>.</summary>
    public GpuPairScreenBackend(Accelerator accelerator, object deviceLock, string name, LodfLayout layout = LodfLayout.BranchMajor)
    {
        // An undefined layout would set the kernel's branch-major flag but take the candidate-major launch extent, so the
        // kernel would decode transposed coordinates and write past the rowCount * K pair buffer when K > rowCount.
        if (!Enum.IsDefined(layout))
            throw new ArgumentOutOfRangeException(nameof(layout), layout, "Unknown LODF layout.");
        _layout = layout;
        _acc = accelerator ?? throw new ArgumentNullException(nameof(accelerator));
        _lock = deviceLock ?? throw new ArgumentNullException(nameof(deviceLock));
        lock (_lock)
        {
            _kernel = _acc.LoadAutoGroupedKernel<Index2D, ArrayView<int>, ArrayView<double>, ArrayView<byte>, ArrayView<double>,
                ArrayView<double>, ArrayView<double>, KernelParams, ArrayView<byte>, ArrayView<int>, ArrayView<int>, ArrayView<double>>(PairKernel);
            if (layout == LodfLayout.BranchMajorTiled)
                _tiledKernel = _acc.LoadKernel<ArrayView<int>, ArrayView<double>, ArrayView<byte>, ArrayView<double>,
                    ArrayView<double>, ArrayView<double>, KernelParams, ArrayView<byte>, ArrayView<int>, ArrayView<int>, ArrayView<double>>(PairKernelTiled);
            (_stream, _ownsStream, StreamNote) = MakeStream(_acc);
            _tileGroup = Math.Max(1, Math.Min(TileGroupSize, Math.Min(_acc.MaxGroupSize.X, _acc.MaxNumThreadsPerGroup)));
            _frame = new DeviceFrame(_acc, _stream);
            _slots = new OutputSlot[2];
            for (int s = 0; s < _slots.Length; s++)
            {
                (_acc as CudaAccelerator)?.Bind();
                _slots[s] = new OutputSlot(_acc is CudaAccelerator ? CudaEvent.TryCreate(out _) : null);
            }
        }
        Name = layout switch
        {
            LodfLayout.BranchMajor => name,
            LodfLayout.BranchMajorTiled => name + "/tiled",
            _ => name + "/cand-major",
        } + (_ownsStream ? "+lowprio" : "");
    }

    /// <summary>Which stream the backend runs on, and why.</summary>
    public string StreamNote { get; }

    private static (AcceleratorStream Stream, bool Owned, string Note) MakeStream(Accelerator acc)
    {
        if (acc is not CudaAccelerator cuda) return (acc.DefaultStream, false, "the accelerator's default stream (not CUDA)");
        cuda.Bind();   // the driver creates the stream in the current context: this accelerator's
        IntPtr native = CudaStreams.TryCreateLowestPriority(out string note);
        if (native == IntPtr.Zero) return (acc.DefaultStream, false, $"the default stream ({note})");
        return (cuda.CreateStream(native, true), true, note);   // ILGPU owns it from here and destroys it on dispose
    }

    /// <inheritdoc/>
    public string Name { get; }

    /// <inheritdoc/>
    public void Bind(PairScreenProblem problem)
    {
        ArgumentNullException.ThrowIfNull(problem);
        foreach (OutputSlot s in _slots)
            if (s.Pending) throw new InvalidOperationException("A chunk is still in flight on the old problem; complete it before re-binding.");
        lock (_lock)
        {
            // The frame reuses its device buffers and pinned staging when the case is the same size, and the copies are
            // queued on the bulk stream: kernels queued after this see the new frame by stream order, and the host does
            // not wait here.
            _cand = _frame.Put<int>("cand", problem.Candidates);
            if (_layout != LodfLayout.CandidateMajor)   // branch-major and tiled share the transposed layout
            {
                double[] staged = _frame.Staging<double>("lodf", problem.Lodf.Length);
                Transpose(problem.Lodf, problem.CandidateCount, problem.BranchCount, staged);   // straight into pinned memory
                _lodf = _frame.Upload<double>("lodf");
            }
            else
            {
                _lodf = _frame.Put<double>("lodf", problem.Lodf);
            }
            _islands = _frame.Put<byte>("islands", problem.CandidateIslands);
            _base = _frame.Put<double>("base", problem.BaseFlow);
            // The kernel takes a view either way; N-2 never reads it, so a one-element placeholder serves.
            _first = _frame.Put<double>("first", problem.FirstFlow ?? NoFirstState);
            _limit = _frame.Put<double>("limit", problem.Limit);
            _frame.Commit(++_tick);
            _p = problem;
        }
    }

    /// <summary>K x B (candidate-major) to B x K (branch-major). Blocked so both sides stay in cache.</summary>
    internal static double[] Transpose(double[] a, int k, int b)
    {
        var t = new double[a.Length];
        Transpose(a, k, b, t);
        return t;
    }

    /// <summary>As <see cref="Transpose(double[], int, int)"/>, into <paramref name="t"/> (at least as long as <paramref name="a"/>).</summary>
    internal static void Transpose(double[] a, int k, int b, double[] t)
    {
        if (t.Length < a.Length) throw new ArgumentException("Destination too short.", nameof(t));
        const int Tile = 64;
        Parallel.For(0, (b + Tile - 1) / Tile, lb =>
        {
            int l0 = lb * Tile, l1 = Math.Min(b, l0 + Tile);
            for (int i0 = 0; i0 < k; i0 += Tile)
            {
                int i1 = Math.Min(k, i0 + Tile);
                for (int l = l0; l < l1; l++)
                for (int i = i0; i < i1; i++)
                    t[(long)l * k + i] = a[(long)i * b + l];
            }
        });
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

    /// <inheritdoc/>
    public void Submit(int slot, int rowStart, int rowCount, int maxRows)
    {
        PairScreenProblem p = _p ?? throw new InvalidOperationException("Bind a problem first.");
        if ((uint)slot >= (uint)_slots.Length) throw new ArgumentOutOfRangeException(nameof(slot));
        int kc = p.CandidateCount;
        // #722: the range test subtracts (kc - rowStart cannot overflow once rowStart >= 0); rowStart + rowCount wrapped
        // negative for a start near int.MaxValue and passed. Every range it accepted before is accepted now.
        if (maxRows < 1 || rowCount < 1 || rowCount > maxRows || rowStart < 0 || rowCount > kc - rowStart)
            throw new ArgumentOutOfRangeException(nameof(rowCount));
        long capL = (long)maxRows * kc;
        if (capL > int.MaxValue) throw new ArgumentOutOfRangeException(nameof(maxRows));
        OutputSlot s = _slots[slot];
        if (s.Pending) throw new InvalidOperationException($"Slot {slot} is still in flight; complete it first.");
        lock (_lock)
        {
            s.Ensure(_acc, (int)capL, maxRows, kc, register: _acc is CudaAccelerator);
            var prm = new KernelParams(
                p.BranchCount, kc, rowStart, p.Mode == PairScreenMode.NMinus2 ? 0 : 1,
                PairScreenMath.Gamma, PairScreenMath.LimitTolerance, DistributionFactors.IslandingSensitivityTolerance,
                _layout != LodfLayout.CandidateMajor ? 1 : 0);
            // The fastest-varying launch index (X) is the one the layout makes coalesced: j for branch-major, the row for
            // candidate-major (the original shape).
            if (_layout == LodfLayout.BranchMajorTiled)
            {
                // One group = _tileGroup consecutive j of ONE row (Grid.IdxY), so the group shares the first outage.
                var config = new KernelConfig(new Index2D((kc + _tileGroup - 1) / _tileGroup, rowCount), new Index2D(_tileGroup, 1));
                _tiledKernel!(_stream, config, _cand, _lodf, _islands, _base, _first, _limit,
                    prm, s.Status!.View, s.Viol!.View, s.Worst!.View, s.Load!.View);
            }
            else
            {
                Index2D extent = _layout == LodfLayout.BranchMajor ? new Index2D(kc, rowCount) : new Index2D(rowCount, kc);
                _kernel(_stream, extent, _cand, _lodf, _islands, _base, _first, _limit,
                    prm, s.Status!.View, s.Viol!.View, s.Worst!.View, s.Load!.View);
            }
            // Only the rows of this chunk come back, async, into the slot's pinned host buffers.
            int n = rowCount * kc;
            s.Status.View.SubView(0, n).CopyToCPU(_stream, new Span<byte>(s.HStatus!.Array, 0, n));
            s.Viol.View.SubView(0, n).CopyToCPU(_stream, new Span<int>(s.HViol!.Array, 0, n));
            s.Worst.View.SubView(0, n).CopyToCPU(_stream, new Span<int>(s.HWorst!.Array, 0, n));
            s.Load.View.SubView(0, n).CopyToCPU(_stream, new Span<double>(s.HLoad!.Array, 0, n));
            s.Recorded = false;
            if (s.Done is not null && _stream is CudaStream cs)
            {
                ((CudaAccelerator)_acc).Bind();
                s.Recorded = s.Done.Record(cs.StreamPtr) == 0;
            }
        }
        s.RowStart = rowStart;
        s.RowCount = rowCount;
        s.Pending = true;
    }

    /// <inheritdoc/>
    public PairScreenChunk Complete(int slot)
    {
        if ((uint)slot >= (uint)_slots.Length) throw new ArgumentOutOfRangeException(nameof(slot));
        OutputSlot s = _slots[slot];
        if (!s.Pending) throw new InvalidOperationException($"Slot {slot} has nothing in flight.");
        bool waited = false;
        if (s.Recorded)
        {
            // Wait for THIS chunk only (its event), outside the device lock so other GPU work is not held up meanwhile.
            lock (_lock) ((CudaAccelerator)_acc).Bind();
            waited = s.Done!.Synchronize() == 0;
        }
        if (!waited)
            lock (_lock) _stream.Synchronize();   // this stream only: other work on the device is not waited for
        s.Pending = false;
        PairScreenChunk c = s.Chunk!;
        c.RowStart = s.RowStart;
        c.RowCount = s.RowCount;
        return c;
    }

    /// <summary>One in-flight chunk's buffers: device outputs, pinned host outputs (the chunk handed back), and its event.</summary>
    private sealed class OutputSlot : IDisposable
    {
        public OutputSlot(CudaEvent? done) => Done = done;

        public readonly CudaEvent? Done;
        public MemoryBuffer1D<byte, Stride1D.Dense>? Status;
        public MemoryBuffer1D<int, Stride1D.Dense>? Viol, Worst;
        public MemoryBuffer1D<double, Stride1D.Dense>? Load;
        public PinnedArray<byte>? HStatus;
        public PinnedArray<int>? HViol, HWorst;
        public PinnedArray<double>? HLoad;
        public PairScreenChunk? Chunk;
        public int Capacity, RowStart, RowCount;
        public bool Pending, Recorded;

        /// <summary>(Re)size for chunks of <paramref name="maxRows"/> rows of K = <paramref name="kc"/>. Allocates only when the shape changes.</summary>
        public void Ensure(Accelerator acc, int cap, int maxRows, int kc, bool register)
        {
            if (Capacity == cap && Chunk is not null && Chunk.MaxRows == maxRows && Chunk.CandidateCount == kc) return;
            FreeBuffers();
            Status = acc.Allocate1D<byte>(cap);
            Viol = acc.Allocate1D<int>(cap);
            Worst = acc.Allocate1D<int>(cap);
            Load = acc.Allocate1D<double>(cap);
            HStatus = PinnedArray.Allocate<byte>(cap, register);
            HViol = PinnedArray.Allocate<int>(cap, register);
            HWorst = PinnedArray.Allocate<int>(cap, register);
            HLoad = PinnedArray.Allocate<double>(cap, register);
            Chunk = new PairScreenChunk(maxRows, kc, HStatus.Array, HViol.Array, HWorst.Array, HLoad.Array);
            Capacity = cap;
        }

        private void FreeBuffers()
        {
            Status?.Dispose(); Viol?.Dispose(); Worst?.Dispose(); Load?.Dispose();
            HStatus?.Dispose(); HViol?.Dispose(); HWorst?.Dispose(); HLoad?.Dispose();
            Status = null; Viol = null; Worst = null; Load = null;
            HStatus = null; HViol = null; HWorst = null; HLoad = null;
            Chunk = null;
            Capacity = 0;
        }

        public void Dispose()
        {
            FreeBuffers();
            Done?.Dispose();
        }
    }

    /// <summary>The scalars of one launch. Public only because ILGPU's runtime-generated kernel loader must see it.</summary>
    public readonly struct KernelParams
    {
        /// <summary>Pack the scalars.</summary>
        public KernelParams(int b, int k, int rowStart, int mode, double gamma, double limitTol, double islandTol, int branchMajor)
        {
            B = b; K = k; RowStart = rowStart; Mode = mode; Gamma = gamma; LimitTol = limitTol; IslandTol = islandTol;
            BranchMajor = branchMajor;
        }

        /// <summary>1 = LODF is branch-major (Lt[l * K + i]) and index.X is j; 0 = candidate-major and index.X is the row.</summary>
        public int BranchMajor { get; }

        /// <summary>Branch count.</summary>
        public int B { get; }
        /// <summary>Candidate count.</summary>
        public int K { get; }
        /// <summary>First row of the chunk.</summary>
        public int RowStart { get; }
        /// <summary>0 = N-2, 1 = N-1-1.</summary>
        public int Mode { get; }
        /// <summary>The round-off factor gamma.</summary>
        public double Gamma { get; }
        /// <summary>Relative limit tolerance.</summary>
        public double LimitTol { get; }
        /// <summary>Islanding tolerance on |d|.</summary>
        public double IslandTol { get; }
    }

    private const byte Secure = (byte)PairStatus.Secure, Flagged = (byte)PairStatus.Flagged,
        Islanded = (byte)PairStatus.Islanded, NotApplicable = (byte)PairStatus.NotApplicable,
        MemberIslands = (byte)PairStatus.MemberIslands;

    /// <summary>One pair per thread: index.X = row within the chunk, index.Y = second candidate j. Mirrors
    /// <see cref="PairScreenMath.EvaluatePair"/> line for line.</summary>
    private static void PairKernel(
        Index2D idx, ArrayView<int> cand, ArrayView<double> lodf, ArrayView<byte> islands, ArrayView<double> f,
        ArrayView<double> g, ArrayView<double> lim, KernelParams prm,
        ArrayView<byte> status, ArrayView<int> viol, ArrayView<int> worstOut, ArrayView<double> loadOut)
    {
        bool bm = prm.BranchMajor != 0;
        int r = bm ? idx.Y : idx.X, j = bm ? idx.X : idx.Y;
        int i = prm.RowStart + r;
        int slot = r * prm.K + j;
        viol[slot] = 0;
        worstOut[slot] = -1;
        loadOut[slot] = 0.0;
        bool applicable = i != j && (prm.Mode == 1 || j > i);
        if (!applicable) { status[slot] = NotApplicable; return; }

        int b = prm.B;
        int k = cand[i], m = cand[j];
        long ci = (long)i * b, cj = (long)j * b;   // row offsets of the first-state flows g (always candidate-major)
        int kc = prm.K;
        double lkm = bm ? lodf[(long)k * kc + j] : lodf[cj + k];
        double lmk = bm ? lodf[(long)m * kc + i] : lodf[ci + m];
        double d = 1.0 - lkm * lmk;
        double ad = d < 0 ? -d : d;
        if (islands[i] != 0 || islands[j] != 0) { status[slot] = MemberIslands; return; }
        if (!(ad >= prm.IslandTol)) { status[slot] = Islanded; return; }
        double pk = lkm * lmk;
        double amp = 1.0 + (pk < 0 ? -pk : pk) / ad;

        int count = 0, worst = -1;
        double worstLoading = 0.0;
        if (prm.Mode == 0)
        {
            double fk = f[k], fm = f[m];
            double xk = (fk + lkm * fm) / d;
            double xm = (fm + lmk * fk) / d;
            double xkAbs = (Abs(fk) + Abs(lkm) * Abs(fm)) / ad;
            double xmAbs = (Abs(fm) + Abs(lmk) * Abs(fk)) / ad;
            for (int l = 0; l < b; l++)
            {
                double limit = lim[l];
                if (l == k || l == m || !(limit < double.PositiveInfinity)) continue;
                long row = (long)l * kc;
                double lk = bm ? lodf[row + i] : lodf[ci + l];
                double lm = bm ? lodf[row + j] : lodf[cj + l];
                double post = f[l] + lk * xk + lm * xm;
                double bound = prm.Gamma * (Abs(f[l]) + Abs(lk) * xkAbs + Abs(lm) * xmAbs) * amp;
                double a = Abs(post);
                double loading = a / limit * 100.0;
                if (worst < 0 || loading > worstLoading) { worst = l; worstLoading = loading; }
                if (a + bound > limit * (1.0 + prm.LimitTol)) count++;
            }
        }
        else
        {
            double gm = g[ci + m];
            double gmAbs = Abs(gm);
            for (int l = 0; l < b; l++)
            {
                double limit = lim[l];
                if (l == k || l == m || !(limit < double.PositiveInfinity)) continue;
                long row = (long)l * kc;
                double lk = bm ? lodf[row + i] : lodf[ci + l];
                double lm = bm ? lodf[row + j] : lodf[cj + l];
                double lPrime = (lm + lk * lkm) / d;
                double post = g[ci + l] + lPrime * gm;
                double bound = prm.Gamma * (Abs(g[ci + l]) + (Abs(lm) + Abs(lk) * Abs(lkm)) / ad * gmAbs) * amp;
                double a = Abs(post);
                double loading = a / limit * 100.0;
                if (worst < 0 || loading > worstLoading) { worst = l; worstLoading = loading; }
                if (a + bound > limit * (1.0 + prm.LimitTol)) count++;
            }
        }
        status[slot] = count > 0 ? Flagged : Secure;
        viol[slot] = count;
        worstOut[slot] = worst;
        loadOut[slot] = worstLoading;
    }

    /// <summary>
    /// The tiled kernel (<see cref="LodfLayout.BranchMajorTiled"/>): the arithmetic of <see cref="PairKernel"/> (and so of
    /// <see cref="PairScreenMath.EvaluatePair"/>) in the same order, with the first-outage column, the row's flows and the
    /// limits read from a shared-memory tile. Every thread of the group takes part in every load and barrier, including
    /// threads past the last j and threads whose pair needs no branch loop; only active threads evaluate.
    /// </summary>
    private static void PairKernelTiled(
        ArrayView<int> cand, ArrayView<double> lodf, ArrayView<byte> islands, ArrayView<double> f,
        ArrayView<double> g, ArrayView<double> lim, KernelParams prm,
        ArrayView<byte> status, ArrayView<int> viol, ArrayView<int> worstOut, ArrayView<double> loadOut)
    {
        ArrayView<double> sLi = SharedMemory.Allocate<double>(TileBranches);
        ArrayView<double> sRow = SharedMemory.Allocate<double>(TileBranches);   // f[l] (N-2) or g[i, l] (N-1-1)
        ArrayView<double> sLim = SharedMemory.Allocate<double>(TileBranches);

        int kc = prm.K, b = prm.B;
        int j = Grid.IdxX * Group.DimX + Group.IdxX;
        int r = Grid.IdxY;
        int i = prm.RowStart + r;
        long ci = (long)i * b;   // row offset of the first-state flows g (always candidate-major)
        int slot = r * kc + j;

        bool active = false;
        int k = 0, m = 0;
        double lkm = 0, d = 1, ad = 1, amp = 1, xk = 0, xm = 0, xkAbs = 0, xmAbs = 0, gm = 0, gmAbs = 0;
        if (j < kc)
        {
            viol[slot] = 0;
            worstOut[slot] = -1;
            loadOut[slot] = 0.0;
            bool applicable = i != j && (prm.Mode == 1 || j > i);
            if (!applicable)
            {
                status[slot] = NotApplicable;
            }
            else
            {
                k = cand[i];
                m = cand[j];
                lkm = lodf[(long)k * kc + j];
                double lmk = lodf[(long)m * kc + i];
                d = 1.0 - lkm * lmk;
                ad = d < 0 ? -d : d;
                if (islands[i] != 0 || islands[j] != 0) status[slot] = MemberIslands;
                else if (!(ad >= prm.IslandTol)) status[slot] = Islanded;
                else
                {
                    active = true;
                    double pk = lkm * lmk;
                    amp = 1.0 + (pk < 0 ? -pk : pk) / ad;
                    if (prm.Mode == 0)
                    {
                        double fk = f[k], fm = f[m];
                        xk = (fk + lkm * fm) / d;
                        xm = (fm + lmk * fk) / d;
                        xkAbs = (Abs(fk) + Abs(lkm) * Abs(fm)) / ad;
                        xmAbs = (Abs(fm) + Abs(lmk) * Abs(fk)) / ad;
                    }
                    else
                    {
                        gm = g[ci + m];
                        gmAbs = Abs(gm);
                    }
                }
            }
        }

        int count = 0, worst = -1;
        double worstLoading = 0.0;
        for (int l0 = 0; l0 < b; l0 += TileBranches)
        {
            int tn = b - l0 < TileBranches ? b - l0 : TileBranches;
            for (int t = Group.IdxX; t < tn; t += Group.DimX)
            {
                int l = l0 + t;
                sLi[t] = lodf[(long)l * kc + i];
                sRow[t] = prm.Mode == 0 ? f[l] : g[ci + l];
                sLim[t] = lim[l];
            }
            Group.Barrier();
            if (active)
            {
                for (int t = 0; t < tn; t++)
                {
                    int l = l0 + t;
                    double limit = sLim[t];
                    if (l == k || l == m || !(limit < double.PositiveInfinity)) continue;
                    double lk = sLi[t];
                    double lm = lodf[(long)l * kc + j];
                    double post, bound;
                    if (prm.Mode == 0)
                    {
                        post = sRow[t] + lk * xk + lm * xm;
                        bound = prm.Gamma * (Abs(sRow[t]) + Abs(lk) * xkAbs + Abs(lm) * xmAbs) * amp;
                    }
                    else
                    {
                        double lPrime = (lm + lk * lkm) / d;
                        post = sRow[t] + lPrime * gm;
                        bound = prm.Gamma * (Abs(sRow[t]) + (Abs(lm) + Abs(lk) * Abs(lkm)) / ad * gmAbs) * amp;
                    }
                    double a = Abs(post);
                    double loading = a / limit * 100.0;
                    if (worst < 0 || loading > worstLoading) { worst = l; worstLoading = loading; }
                    if (a + bound > limit * (1.0 + prm.LimitTol)) count++;
                }
            }
            Group.Barrier();   // the next tile overwrites the shared arrays
        }
        if (active)
        {
            status[slot] = count > 0 ? Flagged : Secure;
            viol[slot] = count;
            worstOut[slot] = worst;
            loadOut[slot] = worstLoading;
        }
    }

    private static double Abs(double x) => x < 0 ? -x : x;

    /// <inheritdoc/>
    public void Dispose()
    {
        lock (_lock)
        {
            // Nothing may still be copying into the slots' pinned buffers or reading the frame when they are freed.
            try { _stream.Synchronize(); } catch (Exception) { /* freeing regardless */ }
            foreach (OutputSlot s in _slots) { s.Pending = false; s.Dispose(); }
            _frame.Dispose();
            _p = null;
            if (_ownsStream) _stream.Dispose();
        }
    }
}
