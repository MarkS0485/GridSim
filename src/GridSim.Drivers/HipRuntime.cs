using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace GridSim.Drivers;

/// <summary>One AMD device as the stock HIP runtime reports it.</summary>
public sealed record HipDeviceInfo(int Ordinal, string Name, string PciBusId, int CcMajor, int CcMinor, ulong TotalMemoryBytes);

/// <summary>What the stock AMD HIP runtime on this machine offers. Never throws; absent pieces are in <see cref="Notes"/>.</summary>
public sealed record HipReport(
    bool HipPresent, int DriverVersion, int RuntimeVersion, int? LeastStreamPriority, int? GreatestStreamPriority,
    IReadOnlyList<HipDeviceInfo> Devices, IReadOnlyList<string> Notes)
{
    /// <summary>A plain-text report for gpucheck, AccelBench and the run metadata.</summary>
    public string Format()
    {
        var ci = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        sb.AppendLine(HipPresent
            ? string.Create(ci, $"HIP runtime {RuntimeVersion}, driver {DriverVersion}; stream priorities {(LeastStreamPriority is int l ? $"{l} lowest .. {GreatestStreamPriority} highest" : "unknown")}")
            : "HIP runtime: not present");
        foreach (HipDeviceInfo d in Devices)
            sb.AppendLine(ci, $"[{d.Ordinal}] {d.Name}  gfx {d.CcMajor}.{d.CcMinor}  {d.PciBusId}  {d.TotalMemoryBytes / 1073741824.0:F1} GiB");
        foreach (string n in Notes) sb.AppendLine(ci, $"note: {n}");
        return sb.ToString();
    }
}

/// <summary>
/// experiment/accel-tier: the AMD side of GridSim.Drivers, through the stock HIP runtime (amdhip64; the file names and
/// the <c>$ROCM_PATH</c> search are in <see cref="NativeDriverLibraries"/>).
/// <para>
/// <b>Deliberately by-name calls only.</b> <c>hipDeviceAttribute_t</c> was renumbered in ROCm 6, so a wrong attribute id
/// would silently report the wrong property. The probe therefore uses only the calls whose signatures have not moved
/// (name, memory, compute capability, PCI id, versions, stream priority range). The attribute-based fields (CU count,
/// FP64 rate, host-register support) wait until the ids are checked against hip_runtime_api.h on a ROCm box, as the
/// CUDA ids 92+ are (ACCEL-TIER-PLAN, runbook step 6).
/// </para>
/// </summary>
public static class HipProbe
{
    /// <summary>Probe the stock HIP runtime, bounded by <paramref name="timeout"/> (default 15 s) on a background worker
    /// (a wedged driver can block init for ever).</summary>
    public static HipReport Probe(TimeSpan? timeout = null)
    {
        TimeSpan limit = timeout ?? AcceleratorProbe.DefaultTimeout;
        HipReport? result = null;
        Exception? failure = null;
        // #535: an exception escaping a raw worker thread ends the process; ProbeNow converts only a missing library or
        // entry point, so a present but unloadable one (BadImageFormatException, say) took a CLI launch down. Caught here,
        // as AcceleratorProbe's worker does, and reported as HIP absent with the reason.
        var worker = new Thread(() =>
        {
            try { result = ProbeNow(); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { failure = ex; }
        })
        { IsBackground = true, Name = "GridSim HIP probe" };
        worker.Start();
        if (!worker.Join(limit))
            return new HipReport(false, 0, 0, null, null, Array.Empty<HipDeviceInfo>(),
                new[] { string.Create(CultureInfo.InvariantCulture, $"the HIP probe did not return within {limit.TotalSeconds:0.#} s; the driver may be wedged") });
        if (failure is not null)
            return new HipReport(false, 0, 0, null, null, Array.Empty<HipDeviceInfo>(),
                new[] { $"HIP probe failed: {failure.GetType().Name}: {failure.Message}" });
        return result!;
    }

    private static HipReport ProbeNow()
    {
        DriverLibraries.EnsureRegistered();
        var notes = new List<string>();
        try
        {
            int rc = Hip.hipInit(0);
            if (rc != 0) return Absent($"hipInit returned {rc}");
            // #1031: a failed query leaves its value 0; it is said in the notes rather than passed off as a version.
            int vrc = Hip.hipDriverGetVersion(out int drv);
            if (vrc != 0) notes.Add(string.Create(CultureInfo.InvariantCulture, $"hipDriverGetVersion returned {vrc}; the driver version is unknown (shown as 0)"));
            vrc = Hip.hipRuntimeGetVersion(out int rt);
            if (vrc != 0) notes.Add(string.Create(CultureInfo.InvariantCulture, $"hipRuntimeGetVersion returned {vrc}; the runtime version is unknown (shown as 0)"));
            rc = Hip.hipGetDeviceCount(out int count);
            if (rc != 0) return Absent($"hipGetDeviceCount returned {rc}");
            var devices = new List<HipDeviceInfo>(count);
            for (int i = 0; i < count; i++)
            {
                if (Hip.hipDeviceGet(out int dev, i) != 0) { notes.Add(string.Create(CultureInfo.InvariantCulture, $"hipDeviceGet({i}) failed")); continue; }
                var name = new byte[256];
                string n = Hip.hipDeviceGetName(name, name.Length, dev) == 0 ? NativeCudaDriverApi.CString(name) : "?";
                var bus = new byte[64];
                string b = Hip.hipDeviceGetPCIBusId(bus, bus.Length, dev) == 0 ? NativeCudaDriverApi.CString(bus) : "";
                // #1031: as the versions: a failed query is noted, not reported as gfx 0.0 or 0 bytes as if measured.
                int qrc = Hip.hipDeviceComputeCapability(out int major, out int minor, dev);
                if (qrc != 0) notes.Add(string.Create(CultureInfo.InvariantCulture, $"[{i}] hipDeviceComputeCapability returned {qrc}; its gfx version is unknown (shown as 0.0)"));
                qrc = Hip.hipDeviceTotalMem(out nuint mem, dev);
                if (qrc != 0) notes.Add(string.Create(CultureInfo.InvariantCulture, $"[{i}] hipDeviceTotalMem returned {qrc}; its memory size is unknown (shown as 0)"));
                devices.Add(new HipDeviceInfo(i, n, b, major, minor, mem));
            }
            int? least = null, greatest = null;
            if (count > 0 && Hip.hipSetDevice(0) == 0 && Hip.hipDeviceGetStreamPriorityRange(out int l, out int g) == 0) { least = l; greatest = g; }
            return new HipReport(true, drv, rt, least, greatest, devices, notes);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return Absent($"HIP runtime not found ({ex.GetType().Name})");
        }

        static HipReport Absent(string why) => new(false, 0, 0, null, null, Array.Empty<HipDeviceInfo>(), new[] { why });
    }
}

/// <summary>
/// experiment/accel-tier: HIP streams with a scheduling priority, the AMD twin of <see cref="CudaStreams"/>: non-blocking,
/// at the LOWEST priority of the current device, so the bulk tier yields to other GridSim work on the card.
/// </summary>
public static class HipStreams
{
    private const uint NonBlocking = 0x01;   // hipStreamNonBlocking

    /// <summary>Create the stream on the current device, or <see cref="IntPtr.Zero"/> with the reason. Never throws for a driver condition.</summary>
    public static IntPtr TryCreateLowestPriority(out string note)
    {
        DriverLibraries.EnsureRegistered();
        try
        {
            int rc = Hip.hipDeviceGetStreamPriorityRange(out int least, out int greatest);
            if (rc != 0) { note = string.Create(CultureInfo.InvariantCulture, $"hipDeviceGetStreamPriorityRange returned {rc}"); return IntPtr.Zero; }
            rc = Hip.hipStreamCreateWithPriority(out IntPtr stream, NonBlocking, least);
            if (rc != 0) { note = string.Create(CultureInfo.InvariantCulture, $"hipStreamCreateWithPriority returned {rc}"); return IntPtr.Zero; }
            note = string.Create(CultureInfo.InvariantCulture, $"non-blocking HIP stream at priority {least} (range {least} lowest .. {greatest} highest)");
            return stream;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            note = $"HIP stream priorities unavailable ({ex.GetType().Name})";
            return IntPtr.Zero;
        }
    }

    /// <summary>Destroy a stream this class made. Returns the hipError_t.</summary>
    public static int Destroy(IntPtr stream) => Hip.hipStreamDestroy(stream);
}

/// <summary>experiment/accel-tier: a HIP event (timing disabled), the AMD twin of <see cref="CudaEvent"/>.</summary>
public sealed class HipEvent : IDisposable
{
    private const uint DisableTiming = 0x02;   // hipEventDisableTiming
    private IntPtr _event;

    private HipEvent(IntPtr e) => _event = e;

    /// <summary>Create an event on the current device, or null with the reason.</summary>
    public static HipEvent? TryCreate(out string note)
    {
        DriverLibraries.EnsureRegistered();
        try
        {
            int rc = Hip.hipEventCreateWithFlags(out IntPtr e, DisableTiming);
            if (rc != 0) { note = string.Create(CultureInfo.InvariantCulture, $"hipEventCreateWithFlags returned {rc}"); return null; }
            note = "HIP event (timing disabled)";
            return new HipEvent(e);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            note = $"no HIP runtime ({ex.GetType().Name})";
            return null;
        }
    }

    /// <summary>Record on a native hipStream_t.</summary>
    public int Record(IntPtr stream) => Hip.hipEventRecord(Live(), stream);

    /// <summary>True once the recorded work has finished (hipErrorNotReady = 600 while pending).</summary>
    public bool IsComplete => Hip.hipEventQuery(Live()) == 0;

    /// <summary>Block the host until the recorded work finishes.</summary>
    public int Synchronize() => Hip.hipEventSynchronize(Live());

    /// <summary>Make <paramref name="stream"/> wait on the device for this event.</summary>
    public int MakeStreamWait(IntPtr stream) => Hip.hipStreamWaitEvent(stream, Live(), 0);

    private IntPtr Live()
    {
        ObjectDisposedException.ThrowIf(_event == IntPtr.Zero, this);
        return _event;
    }

    /// <summary>Destroy the event.</summary>
    public void Dispose()
    {
        IntPtr e = Interlocked.Exchange(ref _event, IntPtr.Zero);
        if (e != IntPtr.Zero) _ = Hip.hipEventDestroy(e);
    }
}

/// <summary>experiment/accel-tier: page-lock existing host memory for HIP DMA (the AMD twin of the registration inside
/// <see cref="PinnedArray{T}"/>). Register only memory that cannot move: a pinned-heap array or native memory.</summary>
public static class HipHostRegistration
{
    private const uint Portable = 0x01;   // hipHostRegisterPortable

    /// <summary>Register <paramref name="bytes"/> at <paramref name="address"/>; false with the reason when refused or absent.</summary>
    public static bool TryRegister(IntPtr address, ulong bytes, out string note)
    {
        DriverLibraries.EnsureRegistered();
        try
        {
            int rc = Hip.hipHostRegister(address, (nuint)bytes, Portable);
            note = rc == 0 ? string.Create(CultureInfo.InvariantCulture, $"page-locked {bytes:N0} bytes (HIP)")
                : string.Create(CultureInfo.InvariantCulture, $"hipHostRegister returned {rc}");
            return rc == 0;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            note = $"no HIP runtime ({ex.GetType().Name})";
            return false;
        }
    }

    /// <summary>Undo <see cref="TryRegister"/>.</summary>
    public static int Unregister(IntPtr address) => Hip.hipHostUnregister(address);
}

/// <summary>The HIP runtime entry points GridSim.Drivers uses (hip_runtime_api.h; hipError_t 0 = success).</summary>
internal static class Hip
{
    private const string Lib = NativeDriverLibraries.HipRuntime;

    [DllImport(Lib)] internal static extern int hipInit(uint flags);
    [DllImport(Lib)] internal static extern int hipDriverGetVersion(out int version);
    [DllImport(Lib)] internal static extern int hipRuntimeGetVersion(out int version);
    [DllImport(Lib)] internal static extern int hipGetDeviceCount(out int count);
    [DllImport(Lib)] internal static extern int hipSetDevice(int device);
    [DllImport(Lib)] internal static extern int hipDeviceGet(out int device, int ordinal);
    [DllImport(Lib)] internal static extern int hipDeviceGetName([Out] byte[] name, int len, int device);
    [DllImport(Lib)] internal static extern int hipDeviceGetPCIBusId([Out] byte[] busId, int len, int device);
    [DllImport(Lib)] internal static extern int hipDeviceComputeCapability(out int major, out int minor, int device);
    [DllImport(Lib)] internal static extern int hipDeviceTotalMem(out nuint bytes, int device);
    [DllImport(Lib)] internal static extern int hipDeviceGetStreamPriorityRange(out int leastPriority, out int greatestPriority);
    [DllImport(Lib)] internal static extern int hipStreamCreateWithPriority(out IntPtr stream, uint flags, int priority);
    [DllImport(Lib)] internal static extern int hipStreamDestroy(IntPtr stream);
    [DllImport(Lib)] internal static extern int hipStreamWaitEvent(IntPtr stream, IntPtr e, uint flags);
    [DllImport(Lib)] internal static extern int hipEventCreateWithFlags(out IntPtr e, uint flags);
    [DllImport(Lib)] internal static extern int hipEventRecord(IntPtr e, IntPtr stream);
    [DllImport(Lib)] internal static extern int hipEventQuery(IntPtr e);
    [DllImport(Lib)] internal static extern int hipEventSynchronize(IntPtr e);
    [DllImport(Lib)] internal static extern int hipEventDestroy(IntPtr e);
    [DllImport(Lib)] internal static extern int hipHostRegister(IntPtr hostPtr, nuint sizeBytes, uint flags);
    [DllImport(Lib)] internal static extern int hipHostUnregister(IntPtr hostPtr);
}
