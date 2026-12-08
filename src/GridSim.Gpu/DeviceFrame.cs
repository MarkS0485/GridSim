using GridSim.Drivers;
using ILGPU;
using ILGPU.Runtime;
using ILGPU.Runtime.Cuda;

namespace GridSim.Gpu;

/// <summary>
/// experiment/accel-tier (plan phase 2): the per-cycle frame, resident on the device. Each named slot is a persistent
/// device buffer fed from a pinned host staging array:
/// <list type="bullet">
/// <item><b>Nothing is allocated per solve.</b> A slot's device buffer and staging array only grow (a bigger case); a frame
/// of the same size as the last reuses both. <see cref="Reallocations"/> counts the growths, so a test or AccelBench can
/// assert a steady state of zero.</item>
/// <item><b>The upload is async.</b> The host copies the frame into the pinned staging (a memcpy), then the copies to the
/// device are queued on the owner's stream and the host goes on. Kernels queued on the same stream after
/// <see cref="Commit"/> see the new frame by stream order; nothing on the host waits.</item>
/// <item><b>Ready event.</b> On CUDA, <see cref="Commit"/> records a <see cref="CudaEvent"/> after the copies, so another
/// stream or the host can wait for exactly the frame upload (<see cref="IsReady"/>, <see cref="WaitReady"/>,
/// <see cref="ReadyEvent"/>). Elsewhere (OpenCL, the CPU accelerator) Commit synchronises the stream.</item>
/// </list>
/// <para><b>Staging safety.</b> The DMA reads the staging arrays after Commit returns, so the next <see cref="Staging{T}"/>
/// call first waits for the previous upload. A caller never writes staging that is still being read.</para>
/// <para><b>Threading.</b> Not thread-safe: the owner calls it under its device lock (as every GridSim.Gpu backend does).</para>
/// </summary>
public sealed class DeviceFrame : IDisposable
{
    private readonly Accelerator _acc;
    private readonly AcceleratorStream _stream;
    private readonly CudaAccelerator? _cuda;
    private readonly CudaEvent? _ready;
    private readonly Dictionary<string, ISlot> _slots = new(StringComparer.Ordinal);
    private bool _inFlight;

    // #1317: slots uploaded since the last Commit. The ready event is recorded only by Commit, so it says nothing about
    // these copies; re-staging one of them must wait on the stream itself, not on the previous frame's event.
    private readonly HashSet<string> _uncommitted = new(StringComparer.Ordinal);
    private bool _disposed;

    /// <summary>A frame on <paramref name="accelerator"/> whose copies go to <paramref name="stream"/> (the owner's stream: a
    /// kernel on it sees the frame by stream order).</summary>
    public DeviceFrame(Accelerator accelerator, AcceleratorStream stream)
    {
        _acc = accelerator ?? throw new ArgumentNullException(nameof(accelerator));
        _stream = stream ?? throw new ArgumentNullException(nameof(stream));
        _cuda = accelerator as CudaAccelerator;
        if (_cuda is not null)
        {
            _cuda.Bind();   // the event and the host registrations are made in this accelerator's context
            _ready = CudaEvent.TryCreate(out string note);
            Note = _ready is null ? $"no ready event ({note}); Commit synchronises the stream" : "ready event on the frame stream";
        }
        else
        {
            Note = "not CUDA: Commit synchronises the stream";
        }
    }

    /// <summary>How readiness is tracked.</summary>
    public string Note { get; }

    /// <summary>The tick of the last committed frame (-1 before the first).</summary>
    public long Tick { get; private set; } = -1;

    /// <summary>How many times a slot's device buffer or staging array had to grow. Zero in a steady state.</summary>
    public int Reallocations { get; private set; }

    /// <summary>Device bytes held by all slots.</summary>
    public long DeviceBytes => _slots.Values.Sum(s => s.DeviceBytes);

    /// <summary>True when every slot's staging array is page-locked by the driver (async DMA). False on a non-CUDA
    /// accelerator, or when the driver refused a registration (copies then still work, synchronously).</summary>
    public bool AllStagingPageLocked => _slots.Count > 0 && _slots.Values.All(s => s.PageLocked);

    /// <summary>The CUDA event recorded after the last commit's copies (null when not CUDA or no event).</summary>
    public CudaEvent? ReadyEvent => _ready;

    /// <summary>
    /// The pinned staging array of slot <paramref name="name"/>, at least <paramref name="length"/> long; fill
    /// <c>[0, length)</c>, then <see cref="Upload{T}"/>. Waits first for any upload still reading the staging.
    /// </summary>
    public T[] Staging<T>(string name, int length) where T : unmanaged
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        ArgumentNullException.ThrowIfNull(name);
        // #1317: this slot was uploaded in the current (uncommitted) frame, so its copy may still be reading the staging
        // array; no event covers it yet, so the stream is synchronised. A slot used once per frame never takes this path.
        if (_uncommitted.Contains(name)) SynchronizeUncommitted();
        WaitReady();
        Slot<T> s = SlotOf<T>(name);
        if (s.Host is null || s.Host.Length < length)
        {
            s.Host?.Dispose();
            s.Host = PinnedArray.Allocate<T>(length, register: _cuda is not null);
            Reallocations++;
        }
        s.Length = length;
        return s.Host.Array;
    }

    /// <summary>Queue the copy of slot <paramref name="name"/>'s staged <c>[0, length)</c> to its device buffer (grown if
    /// needed) and return the device view of exactly that length. The copy completes in stream order.</summary>
    public ArrayView1D<T, Stride1D.Dense> Upload<T>(string name) where T : unmanaged
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Slot<T> s = SlotOf<T>(name);
        if (s.Host is null) throw new InvalidOperationException($"Slot '{name}' has nothing staged.");
        int n = s.Length;
        if (s.Device is null || s.Device.Length < Math.Max(1, n))
        {
            s.Device?.Dispose();
            s.Device = _acc.Allocate1D<T>(Math.Max(1, n));   // a 1-element floor: a zero-length device buffer is not allowed everywhere
            Reallocations++;
        }
        ArrayView1D<T, Stride1D.Dense> view = s.Device.View.SubView(0, n);
        if (n > 0) view.CopyFromCPU(_stream, new ReadOnlySpan<T>(s.Host.Array, 0, n));
        _inFlight = true;
        _uncommitted.Add(name);   // #1317
        return view;
    }

    /// <summary>Stage and upload <paramref name="data"/> into slot <paramref name="name"/> in one call.</summary>
    public ArrayView1D<T, Stride1D.Dense> Put<T>(string name, ReadOnlySpan<T> data) where T : unmanaged
    {
        T[] staging = Staging<T>(name, data.Length);
        data.CopyTo(staging);
        return Upload<T>(name);
    }

    /// <summary>Close frame <paramref name="tick"/>: record the ready event after the queued copies (CUDA), or synchronise
    /// the stream (elsewhere, or if the event could not be recorded).</summary>
    public void Commit(long tick)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Tick = tick;
        _uncommitted.Clear();   // #1317: the event recorded (or the synchronise) below covers every queued copy
        if (_ready is not null && _stream is CudaStream cs)
        {
            _cuda!.Bind();
            if (_ready.Record(cs.StreamPtr) == 0) return;   // _inFlight stays set until the event is seen complete
        }
        _stream.Synchronize();
        _inFlight = false;
    }

    /// <summary>True when the last committed frame is on the device (no upload in flight).</summary>
    public bool IsReady
    {
        get
        {
            if (!_inFlight) return true;
            if (_ready is null) return false;
            _cuda!.Bind();
            if (!_ready.IsComplete) return false;
            _inFlight = false;
            return true;
        }
    }

    /// <summary>Block until the last committed frame's copies have finished.</summary>
    public void WaitReady()
    {
        if (!_inFlight) return;
        if (_ready is not null)
        {
            _cuda!.Bind();
            if (_ready.Synchronize() == 0) { _inFlight = false; return; }
        }
        _stream.Synchronize();
        _inFlight = false;
    }

    // #1317: wait for every copy queued on the stream (those of the uncommitted frame included).
    private void SynchronizeUncommitted()
    {
        _stream.Synchronize();
        _uncommitted.Clear();
        _inFlight = false;
    }

    private Slot<T> SlotOf<T>(string name) where T : unmanaged
    {
        ArgumentNullException.ThrowIfNull(name);
        if (_slots.TryGetValue(name, out ISlot? existing))
            return existing as Slot<T> ?? throw new InvalidOperationException($"Slot '{name}' holds {existing.ElementType.Name}, not {typeof(T).Name}.");
        var s = new Slot<T>();
        _slots[name] = s;
        return s;
    }

    /// <summary>Wait for any upload, then free every device buffer, staging array and the event.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        try { if (_uncommitted.Count > 0) SynchronizeUncommitted(); } catch (Exception) { /* freeing regardless */ }   // #1317
        try { WaitReady(); } catch (Exception) { /* freeing regardless */ }
        foreach (ISlot s in _slots.Values) s.Dispose();
        _slots.Clear();
        _ready?.Dispose();
        _disposed = true;
    }

    private interface ISlot : IDisposable
    {
        Type ElementType { get; }
        long DeviceBytes { get; }
        bool PageLocked { get; }
    }

    private sealed class Slot<T> : ISlot where T : unmanaged
    {
        public PinnedArray<T>? Host;
        public MemoryBuffer1D<T, Stride1D.Dense>? Device;
        public int Length;

        public Type ElementType => typeof(T);
        public long DeviceBytes => Device?.LengthInBytes ?? 0;
        public bool PageLocked => Host?.Registered ?? false;

        public void Dispose()
        {
            Device?.Dispose();
            Host?.Dispose();
            Device = null;
            Host = null;
        }
    }
}
