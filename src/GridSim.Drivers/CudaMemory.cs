using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace GridSim.Drivers;

/// <summary>
/// experiment/accel-tier: a host array the GPU can DMA to and from directly. The array is allocated on the .NET pinned
/// object heap (it never moves), then registered with the stock CUDA driver (<c>cuMemHostRegister</c>, PORTABLE so every
/// context sees it). A copy between a registered array and the device is a true async DMA on its stream; an unregistered
/// one goes through the driver's bounce buffer and blocks the host.
/// <para>
/// <b>Degrades, never fails.</b> With no CUDA, an old driver, or a refused registration the array is still a valid pinned
/// managed array; <see cref="Registered"/> is false and <see cref="Note"/> says why. Callers use <see cref="Array"/> or
/// <see cref="Span"/> either way, so ILGPU's <c>CopyToCPU(stream, span)</c> / <c>CopyFromCPU(stream, span)</c> work on it
/// unchanged.
/// </para>
/// <para>
/// <b>Context.</b> Registration is done in the CURRENT context: bind the accelerator on this thread first (ILGPU
/// <c>CudaAccelerator.Bind()</c>). PORTABLE makes the registration valid in every context afterwards.
/// </para>
/// </summary>
public sealed class PinnedArray<T> : IDisposable where T : unmanaged
{
    private const uint Portable = 0x01;   // CU_MEMHOSTREGISTER_PORTABLE
    private bool _registered;

    private PinnedArray(T[] array, bool registered, string note)
    {
        Array = array;
        _registered = registered;
        Note = note;
    }

    /// <summary>Allocate <paramref name="length"/> elements (uninitialised) and try to register them with the driver.
    /// Public as <see cref="PinnedArray.Allocate{T}(int, bool)"/> (CA1000: no public static on a generic type).</summary>
    internal static PinnedArray<T> Create(int length, bool register)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        T[] a = GC.AllocateUninitializedArray<T>(length, pinned: true);
        if (!register || length == 0) return new PinnedArray<T>(a, false, register ? "empty" : "not registered (by request)");
        bool ok = TryRegister(a, out string note);
        return new PinnedArray<T>(a, ok, note);
    }

    /// <summary>The pinned array. Its address is fixed for its lifetime.</summary>
    public T[] Array { get; }

    /// <summary>Element count.</summary>
    public int Length => Array.Length;

    /// <summary>The array as a span.</summary>
    public Span<T> Span => Array;

    /// <summary>True when the driver page-locked it (async DMA); false = pinned managed memory only.</summary>
    public bool Registered => _registered;

    /// <summary>How the registration went.</summary>
    public string Note { get; }

    /// <summary>The fixed host address of element 0.</summary>
    public IntPtr Address => Array.Length == 0 ? IntPtr.Zero : AddressOf(Array);

    // The array is on the pinned object heap, so its element address is fixed for its lifetime (no unsafe code needed).
    private static IntPtr AddressOf(T[] a) => Marshal.UnsafeAddrOfPinnedArrayElement(a, 0);

    private static bool TryRegister(T[] a, out string note)
    {
        DriverLibraries.EnsureRegistered();
        ulong bytes = (ulong)a.LongLength * (ulong)Unsafe.SizeOf<T>();
        try
        {
            int rc = PinnedNative.cuMemHostRegister_v2(AddressOf(a), (nuint)bytes, Portable);
            note = rc == 0
                ? string.Create(CultureInfo.InvariantCulture, $"page-locked {bytes:N0} bytes")
                : string.Create(CultureInfo.InvariantCulture, $"cuMemHostRegister returned {rc}; pinned managed memory only");
            return rc == 0;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            note = $"no CUDA driver ({ex.GetType().Name}); pinned managed memory only";
            return false;
        }
    }

    /// <summary>Unregister (the array itself is then ordinary pinned managed memory, freed by the GC).</summary>
    public void Dispose()
    {
        if (!_registered) return;
        // #1376: the registration is forgotten only when the driver released it. A failed unregister used to be dropped
        // after Registered had already been cleared, so the page lock was leaked with no trace and no retry; now
        // Registered stays true, UnregisterResult holds the CUresult, and a later Dispose tries again.
        int rc;
        try { rc = PinnedNative.cuMemHostUnregister(Address); }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { rc = 0; /* registered => present */ }
        UnregisterResult = rc;
        if (rc == 0) _registered = false;
    }

    /// <summary>#1376: the CUresult of the last unregister attempt by <see cref="Dispose"/> (0 = released, or none tried yet).
    /// Non-zero means the driver kept the page lock; <see cref="Registered"/> then stays true and Dispose may be retried.</summary>
    public int UnregisterResult { get; private set; }
}

/// <summary>Factory for <see cref="PinnedArray{T}"/>.</summary>
public static class PinnedArray
{
    /// <summary>Allocate <paramref name="length"/> elements (uninitialised) on the pinned heap and try to register them with
    /// the CUDA driver.</summary>
    /// <param name="length">Element count (0 allowed: an empty, unregistered array).</param>
    /// <param name="register">False = pinned managed memory only (no driver call), e.g. for a non-CUDA accelerator.</param>
    public static PinnedArray<T> Allocate<T>(int length, bool register = true) where T : unmanaged =>
        PinnedArray<T>.Create(length, register);
}

/// <summary>The registration calls of <see cref="PinnedArray{T}"/>. Outside the generic type: a P/Invoke may not be
/// declared in a generic type (CS7042).</summary>
internal static class PinnedNative
{
    [DllImport(DriverLibraries.Cuda)] internal static extern int cuMemHostRegister_v2(IntPtr p, nuint bytesize, uint flags);
    [DllImport(DriverLibraries.Cuda)] internal static extern int cuMemHostUnregister(IntPtr p);
}

/// <summary>
/// experiment/accel-tier: a CUDA event from the stock driver (timing disabled: the cheapest kind). Record it on a stream
/// after some work; the host can then poll (<see cref="IsComplete"/>) or wait (<see cref="Synchronize"/>) for exactly that
/// work, and another stream can wait for it on the device (<see cref="MakeStreamWait"/>) without the host in the loop.
/// Created in the CURRENT context (bind the accelerator on this thread first). Never throws for a driver condition.
/// </summary>
public sealed class CudaEvent : IDisposable
{
    private const uint DisableTiming = 0x02;   // CU_EVENT_DISABLE_TIMING
    private const int NotReady = 600;           // CUDA_ERROR_NOT_READY
    private IntPtr _event;

    private CudaEvent(IntPtr handle) => _event = handle;

    /// <summary>Create an event, or null with the reason in <paramref name="note"/> (no driver, or refused).</summary>
    public static CudaEvent? TryCreate(out string note)
    {
        DriverLibraries.EnsureRegistered();
        try
        {
            int rc = Native.cuEventCreate(out IntPtr e, DisableTiming);
            if (rc != 0) { note = string.Create(CultureInfo.InvariantCulture, $"cuEventCreate returned {rc}"); return null; }
            note = "event (timing disabled)";
            return new CudaEvent(e);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            note = $"no CUDA driver ({ex.GetType().Name})";
            return null;
        }
    }

    /// <summary>The native CUevent.</summary>
    public IntPtr Handle => _event;

    /// <summary>Record on <paramref name="stream"/> (a native CUstream; ILGPU's <c>CudaStream.StreamPtr</c>). Returns the CUresult.</summary>
    public int Record(IntPtr stream) => Native.cuEventRecord(Live(), stream);

    /// <summary>True once everything recorded before it has finished (false while pending; an error also reads false).</summary>
    public bool IsComplete => Native.cuEventQuery(Live()) == 0;

    /// <summary>The raw query result: 0 = complete, 600 = still pending, anything else an error.</summary>
    public int Query() => Native.cuEventQuery(Live());

    /// <summary>Block the host until the recorded work finishes. Returns the CUresult.</summary>
    public int Synchronize() => Native.cuEventSynchronize(Live());

    /// <summary>Make <paramref name="stream"/> wait (on the device) for this event before running anything queued after.</summary>
    public int MakeStreamWait(IntPtr stream) => Native.cuStreamWaitEvent(stream, Live(), 0);

    /// <summary>The CUDA_ERROR_NOT_READY code <see cref="Query"/> returns while pending.</summary>
    public static int PendingCode => NotReady;

    private IntPtr Live()
    {
        ObjectDisposedException.ThrowIf(_event == IntPtr.Zero, this);
        return _event;
    }

    /// <summary>Destroy the event.</summary>
    public void Dispose()
    {
        IntPtr e = Interlocked.Exchange(ref _event, IntPtr.Zero);
        if (e != IntPtr.Zero) _ = Native.cuEventDestroy_v2(e);
    }

    private static class Native
    {
        [DllImport(DriverLibraries.Cuda)] internal static extern int cuEventCreate(out IntPtr e, uint flags);
        [DllImport(DriverLibraries.Cuda)] internal static extern int cuEventRecord(IntPtr e, IntPtr stream);
        [DllImport(DriverLibraries.Cuda)] internal static extern int cuEventQuery(IntPtr e);
        [DllImport(DriverLibraries.Cuda)] internal static extern int cuEventSynchronize(IntPtr e);
        [DllImport(DriverLibraries.Cuda)] internal static extern int cuEventDestroy_v2(IntPtr e);
        [DllImport(DriverLibraries.Cuda)] internal static extern int cuStreamWaitEvent(IntPtr stream, IntPtr e, uint flags);
    }
}

/// <summary>
/// experiment/accel-tier: the device's stream-ordered memory pool (CUDA 11.2+, <c>cuMemAllocAsync</c>). Two uses:
/// <list type="number">
/// <item><see cref="TryKeepReserved"/>: raise the default pool's release threshold so freed memory stays reserved for the
/// next cycle instead of going back to the OS at every stream sync (allocation then costs no driver round trip).</item>
/// <item><see cref="AllocAsync"/> / <see cref="FreeAsync"/>: raw stream-ordered allocation for work that runs through the
/// driver API directly (PTX through <c>cuModuleLoadData</c>) rather than through ILGPU's allocator.</item>
/// </list>
/// Requires <see cref="CudaDeviceCapabilities.MemoryPools"/>. Calls run in the CURRENT context. Never throws for a driver condition.
/// </summary>
public static class CudaMemoryPool
{
    private const int ReleaseThreshold = 4;   // CU_MEMPOOL_ATTR_RELEASE_THRESHOLD

    /// <summary>
    /// Keep up to <paramref name="bytes"/> of freed memory reserved in device <paramref name="ordinal"/>'s default pool
    /// (<see cref="ulong.MaxValue"/> = keep everything). Returns false with the reason when pools are unsupported.
    /// </summary>
    public static bool TryKeepReserved(int ordinal, ulong bytes, out string note)
    {
        DriverLibraries.EnsureRegistered();
        try
        {
            int rc = Native.cuDeviceGet(out int dev, ordinal);
            if (rc != 0) { note = string.Create(CultureInfo.InvariantCulture, $"cuDeviceGet({ordinal}) returned {rc}"); return false; }
            rc = Native.cuDeviceGetDefaultMemPool(out IntPtr pool, dev);
            if (rc != 0) { note = string.Create(CultureInfo.InvariantCulture, $"cuDeviceGetDefaultMemPool returned {rc} (pools unsupported?)"); return false; }
            ulong value = bytes;
            rc = Native.cuMemPoolSetAttribute(pool, ReleaseThreshold, ref value);
            if (rc != 0) { note = string.Create(CultureInfo.InvariantCulture, $"cuMemPoolSetAttribute(release threshold) returned {rc}"); return false; }
            note = bytes == ulong.MaxValue ? "default pool keeps all freed memory reserved"
                : string.Create(CultureInfo.InvariantCulture, $"default pool keeps up to {bytes:N0} bytes reserved");
            return true;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            note = $"memory pools unavailable ({ex.GetType().Name})";
            return false;
        }
    }

    /// <summary>Stream-ordered allocation from the default pool. Returns the CUresult; <paramref name="devicePtr"/> is a CUdeviceptr.</summary>
    public static int AllocAsync(out ulong devicePtr, ulong bytes, IntPtr stream) => Native.cuMemAllocAsync(out devicePtr, (nuint)bytes, stream);

    /// <summary>Stream-ordered free (the memory returns to the pool when the stream reaches this point).</summary>
    public static int FreeAsync(ulong devicePtr, IntPtr stream) => Native.cuMemFreeAsync(devicePtr, stream);

    private static class Native
    {
        [DllImport(DriverLibraries.Cuda)] internal static extern int cuDeviceGet(out int device, int ordinal);
        [DllImport(DriverLibraries.Cuda)] internal static extern int cuDeviceGetDefaultMemPool(out IntPtr pool, int device);
        [DllImport(DriverLibraries.Cuda)] internal static extern int cuMemPoolSetAttribute(IntPtr pool, int attr, ref ulong value);
        [DllImport(DriverLibraries.Cuda)] internal static extern int cuMemAllocAsync(out ulong dptr, nuint bytesize, IntPtr stream);
        [DllImport(DriverLibraries.Cuda)] internal static extern int cuMemFreeAsync(ulong dptr, IntPtr stream);
    }
}
