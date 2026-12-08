using System.Globalization;
using System.Text;

namespace GridSim.Drivers;

/// <summary>
/// One CUDA device as the stock driver reports it: measured attributes, not a guess from the name. Null means the driver
/// did not answer that query (an old driver, or NVML absent).
/// </summary>
public sealed record CudaDeviceCapabilities
{
    /// <summary>CUDA ordinal.</summary>
    public required int Ordinal { get; init; }
    /// <summary>Device name.</summary>
    public required string Name { get; init; }
    /// <summary>PCI bus id (domain:bus:device.function).</summary>
    public string PciBusId { get; init; } = "";
    /// <summary>Compute capability major.minor.</summary>
    public int CcMajor { get; init; }
    /// <summary>Compute capability minor.</summary>
    public int CcMinor { get; init; }
    /// <summary>Streaming multiprocessors.</summary>
    public int SmCount { get; init; }
    /// <summary>Resident threads per SM.</summary>
    public int MaxThreadsPerSm { get; init; }
    /// <summary>Device memory, bytes.</summary>
    public ulong TotalMemoryBytes { get; init; }
    /// <summary>Peak memory clock, kHz.</summary>
    public int MemoryClockKHz { get; init; }
    /// <summary>Memory bus width, bits.</summary>
    public int MemoryBusWidthBits { get; init; }
    /// <summary>L2 cache, bytes.</summary>
    public int L2CacheBytes { get; init; }
    /// <summary>FP32 : FP64 throughput ratio as the driver reports it (2 = half-rate FP64, 32 or 64 = throttled).</summary>
    public int Fp32ToFp64Ratio { get; init; }
    /// <summary>Copy engines (2 or more = upload and download overlap with compute).</summary>
    public int AsyncEngines { get; init; }
    /// <summary>ECC on.</summary>
    public bool EccEnabled { get; init; }
    /// <summary>Windows TCC (compute) driver model rather than WDDM.</summary>
    public bool TccDriver { get; init; }
    /// <summary>0 default, 1 exclusive-thread (deprecated), 2 prohibited, 3 exclusive-process.</summary>
    public int ComputeMode { get; init; }
    /// <summary>Stream priorities (the accelerator tier runs at the lowest).</summary>
    public bool StreamPriorities { get; init; }
    /// <summary>Host memory can be mapped into the device address space.</summary>
    public bool CanMapHostMemory { get; init; }
    /// <summary>cuMemHostRegister works (pin an existing host buffer in place).</summary>
    public bool HostRegister { get; init; }
    /// <summary>Stream-ordered allocator / memory pools (allocation without a device-wide synchronisation).</summary>
    public bool MemoryPools { get; init; }
    /// <summary>Cooperative (grid-wide synchronised) launches.</summary>
    public bool CooperativeLaunch { get; init; }
    /// <summary>Managed memory with concurrent host and device access.</summary>
    public bool ConcurrentManagedAccess { get; init; }
    /// <summary>The device can read pageable host memory directly (HMM / ATS).</summary>
    public bool PageableMemoryAccess { get; init; }
    /// <summary>GPUDirect RDMA.</summary>
    public bool GpuDirectRdma { get; init; }
    /// <summary>BAR1 aperture, bytes (NVML): how much device memory the host can map at once.</summary>
    public ulong? Bar1TotalBytes { get; init; }
    /// <summary>BAR1 free, bytes (NVML).</summary>
    public ulong? Bar1FreeBytes { get; init; }
    /// <summary>Current PCIe generation (NVML; may read low at idle as the link power-manages).</summary>
    public uint? PcieGenCurrent { get; init; }
    /// <summary>Maximum PCIe generation (NVML).</summary>
    public uint? PcieGenMax { get; init; }
    /// <summary>Current PCIe lane width (NVML).</summary>
    public uint? PcieWidth { get; init; }
    /// <summary>Maximum SM clock, MHz (NVML).</summary>
    public uint? MaxSmClockMHz { get; init; }
    /// <summary>Board power limit, W (NVML).</summary>
    public double? PowerLimitW { get; init; }

    /// <summary>Theoretical memory bandwidth, GB/s: double data rate x clock x bus width. An upper bound, not a measurement.</summary>
    public double TheoreticalBandwidthGBs => 2.0 * MemoryClockKHz * 1e3 * (MemoryBusWidthBits / 8.0) / 1e9;

    /// <summary>Resident threads the device can hold at once (SMs x threads per SM): the width the bulk tier fills.</summary>
    public long ResidentThreads => (long)SmCount * MaxThreadsPerSm;

    /// <summary>True when FP64 runs at half or better of FP32 (data-centre parts and the GP100/GV100).</summary>
    public bool FastFp64 => Fp32ToFp64Ratio is > 0 and <= 3;

    /// <summary>True when the BAR1 aperture covers all of device memory (resizable or large BAR): the host can map any buffer.</summary>
    public bool LargeBar1 => Bar1TotalBytes is ulong b && b >= TotalMemoryBytes;
}

/// <summary>What the stock driver stack on this machine offers. Never throws; absent pieces are described in <see cref="Notes"/>.</summary>
public sealed record AcceleratorReport(
    bool CudaPresent, int CudaDriverVersion, string? NvmlDriverVersion, IReadOnlyList<CudaDeviceCapabilities> Devices,
    IReadOnlyList<string> Notes)
{
    /// <summary>CUDA driver version as major.minor (12080 = 12.8).</summary>
    public string CudaVersionText => CudaDriverVersion <= 0 ? "-" :
        string.Create(CultureInfo.InvariantCulture, $"{CudaDriverVersion / 1000}.{CudaDriverVersion % 1000 / 10}");

    /// <summary>A plain-text report for the CLI and the evidence record.</summary>
    public string Format()
    {
        var sb = new StringBuilder();
        var ci = CultureInfo.InvariantCulture;
        sb.Append(ci, $"CUDA driver: {(CudaPresent ? CudaVersionText : "not present")}");
        if (NvmlDriverVersion is not null) sb.Append(ci, $"  (NVIDIA driver {NvmlDriverVersion})");
        sb.AppendLine();
        foreach (CudaDeviceCapabilities d in Devices)
        {
            sb.AppendLine(ci, $"[{d.Ordinal}] {d.Name}  sm_{d.CcMajor}{d.CcMinor}  {d.PciBusId}");
            sb.AppendLine(ci, $"    compute : {d.SmCount} SMs x {d.MaxThreadsPerSm} threads = {d.ResidentThreads:N0} resident; FP32:FP64 = {d.Fp32ToFp64Ratio}:1 ({(d.FastFp64 ? "fast FP64" : "throttled FP64")}){(d.MaxSmClockMHz is uint c ? $"; SM max {c} MHz" : "")}");
            sb.AppendLine(ci, $"    memory  : {d.TotalMemoryBytes / 1048576.0 / 1024.0:F1} GiB, {d.MemoryBusWidthBits}-bit @ {d.MemoryClockKHz / 1000} MHz = {d.TheoreticalBandwidthGBs:F0} GB/s theoretical; L2 {d.L2CacheBytes / 1048576.0:F1} MiB; ECC {(d.EccEnabled ? "on" : "off")}");
            string bar = d.Bar1TotalBytes is ulong bt
                ? $"BAR1 {bt / 1048576.0:F0} MiB ({(d.LargeBar1 ? "covers all device memory" : "smaller than device memory")})"
                : "BAR1 unknown (no NVML)";
            string pcie = d.PcieGenMax is uint g ? $"PCIe gen {d.PcieGenCurrent}/{g} x{d.PcieWidth}" : "PCIe unknown";
            sb.AppendLine(ci, $"    host    : {bar}; {pcie}; copy engines {d.AsyncEngines}; map host {Yn(d.CanMapHostMemory)}; host register {Yn(d.HostRegister)}; pageable access {Yn(d.PageableMemoryAccess)}");
            sb.AppendLine(ci, $"    runtime : stream priorities {Yn(d.StreamPriorities)}; memory pools {Yn(d.MemoryPools)}; cooperative launch {Yn(d.CooperativeLaunch)}; managed concurrent {Yn(d.ConcurrentManagedAccess)}; GPUDirect RDMA {Yn(d.GpuDirectRdma)}; compute mode {d.ComputeMode}{(OperatingSystem.IsWindows() ? $"; {(d.TccDriver ? "TCC" : "WDDM")}" : "")}{(d.PowerLimitW is double w ? $"; power limit {w:F0} W" : "")}");
        }
        foreach (string n in Notes) sb.AppendLine(ci, $"note: {n}");
        return sb.ToString();
    }

    private static string Yn(bool b) => b ? "yes" : "no";
}

/// <summary>
/// Asks the stock driver stack what this machine offers, without touching ILGPU and without allocating device memory.
/// The CUDA probe runs on a background worker bounded by a timeout, as GR-471 does for GridSim.Gpu (a wedged driver can
/// block cuInit for ever).
/// </summary>
public static class AcceleratorProbe
{
    /// <summary>Default bound on the whole probe.</summary>
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(15);

    /// <summary>Probe the real driver libraries.</summary>
    public static AcceleratorReport Probe(TimeSpan? timeout = null) =>
        Probe(() => new NativeCudaDriverApi(), () => new NativeNvmlApi(), timeout ?? DefaultTimeout);

    /// <summary>Probe through the given API factories (tests supply fakes).</summary>
    internal static AcceleratorReport Probe(Func<ICudaDriverApi> cuda, Func<INvmlApi> nvml, TimeSpan timeout)
    {
        AcceleratorReport? result = null;
        Exception? failure = null;
        var worker = new Thread(() =>
        {
            try { result = ProbeNow(cuda, nvml); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { failure = ex; }
        })
        { IsBackground = true, Name = "GridSim accelerator probe" };
        worker.Start();
        if (!worker.Join(timeout))
            return new AcceleratorReport(false, 0, null, Array.Empty<CudaDeviceCapabilities>(),
                new[] { string.Create(CultureInfo.InvariantCulture, $"the driver probe did not return within {timeout.TotalSeconds:0.#} s; the driver may be wedged") });
        if (failure is not null)
            return new AcceleratorReport(false, 0, null, Array.Empty<CudaDeviceCapabilities>(), new[] { $"probe failed: {failure.GetType().Name}: {failure.Message}" });
        return result!;
    }

    private static AcceleratorReport ProbeNow(Func<ICudaDriverApi> cudaFactory, Func<INvmlApi> nvmlFactory)
    {
        var notes = new List<string>();
        ICudaDriverApi cuda = cudaFactory();
        int rc;
        try { rc = cuda.Init(); }
        catch (DllNotFoundException) { return new AcceleratorReport(false, 0, null, Array.Empty<CudaDeviceCapabilities>(), new[] { "no NVIDIA driver library (nvcuda / libcuda.so.1) on this machine" }); }
        catch (EntryPointNotFoundException ex) { return new AcceleratorReport(false, 0, null, Array.Empty<CudaDeviceCapabilities>(), new[] { $"the CUDA driver library lacks an entry point: {ex.Message}" }); }
        if (rc != 0)
            return new AcceleratorReport(false, 0, null, Array.Empty<CudaDeviceCapabilities>(), new[] { string.Create(CultureInfo.InvariantCulture, $"cuInit returned {rc} (100 = no device)") });

        // #867: a failed query is said in the notes; it used to read as a measured 0 (no device, sm_00, 0 SMs).
        int qrc = cuda.DriverGetVersion(out int version);
        if (qrc != 0) notes.Add(string.Create(CultureInfo.InvariantCulture, $"cuDriverGetVersion returned {qrc}; the driver version is unknown (shown as 0)"));
        bool countFailed = false;
        qrc = cuda.DeviceGetCount(out int count);
        if (qrc != 0)
        {
            count = 0;
            countFailed = true;
            notes.Add(string.Create(CultureInfo.InvariantCulture, $"cuDeviceGetCount returned {qrc}; the devices could not be listed"));
        }

        INvmlApi? nvml = null;
        string? nvmlVersion = null;
        try
        {
            nvml = nvmlFactory();
            if (nvml.Init() == 0) { if (nvml.SystemGetDriverVersion(out string v) == 0) nvmlVersion = v; }
            else { notes.Add("NVML did not initialise; BAR1, PCIe and clock figures are absent"); nvml = null; }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            notes.Add("NVML library not found; BAR1, PCIe and clock figures are absent");
            nvml = null;
        }

        var devices = new List<CudaDeviceCapabilities>(Math.Max(0, count));
        try
        {
            for (int ord = 0; ord < count; ord++)
            {
                if (cuda.DeviceGet(out int dev, ord) != 0) { notes.Add(string.Create(CultureInfo.InvariantCulture, $"cuDeviceGet({ord}) failed")); continue; }
                var failedAttributes = new List<CudaAttribute>();
                int A(CudaAttribute a)
                {
                    if (cuda.DeviceGetAttribute(out int v, a, dev) == 0) return v;
                    if (!failedAttributes.Contains(a)) failedAttributes.Add(a);   // #867: unknown, not a measured 0
                    return 0;
                }
                bool B(CudaAttribute a) => A(a) != 0;
                cuda.DeviceGetName(out string name, dev);
                cuda.DeviceGetPciBusId(out string bus, dev);
                cuda.DeviceTotalMem(out ulong mem, dev);
                var d = new CudaDeviceCapabilities
                {
                    Ordinal = ord, Name = name, PciBusId = bus,
                    CcMajor = A(CudaAttribute.ComputeCapabilityMajor), CcMinor = A(CudaAttribute.ComputeCapabilityMinor),
                    SmCount = A(CudaAttribute.MultiprocessorCount), MaxThreadsPerSm = A(CudaAttribute.MaxThreadsPerMultiprocessor),
                    TotalMemoryBytes = mem, MemoryClockKHz = A(CudaAttribute.MemoryClockRate),
                    MemoryBusWidthBits = A(CudaAttribute.GlobalMemoryBusWidth), L2CacheBytes = A(CudaAttribute.L2CacheSize),
                    Fp32ToFp64Ratio = A(CudaAttribute.SingleToDoublePrecisionPerfRatio), AsyncEngines = A(CudaAttribute.AsyncEngineCount),
                    EccEnabled = B(CudaAttribute.EccEnabled), TccDriver = B(CudaAttribute.TccDriver), ComputeMode = A(CudaAttribute.ComputeMode),
                    StreamPriorities = B(CudaAttribute.StreamPrioritiesSupported), CanMapHostMemory = B(CudaAttribute.CanMapHostMemory),
                    HostRegister = B(CudaAttribute.HostRegisterSupported), MemoryPools = B(CudaAttribute.MemoryPoolsSupported),
                    CooperativeLaunch = B(CudaAttribute.CooperativeLaunch), ConcurrentManagedAccess = B(CudaAttribute.ConcurrentManagedAccess),
                    PageableMemoryAccess = B(CudaAttribute.PageableMemoryAccess), GpuDirectRdma = B(CudaAttribute.GpuDirectRdmaSupported),
                };
                if (nvml is not null && bus.Length > 0)
                {
                    // #1470: NVML is optional, and so is each of its exports. An older or partial NVML that lacks one used to
                    // throw out of this loop, and the whole probe reported no CUDA at all; now only that figure is absent.
                    INvmlApi nv = nvml;
                    bool gap = false;
                    TV? Nv<TV>(Func<TV?> query) where TV : struct
                    {
                        try { return query(); }
                        catch (EntryPointNotFoundException) { gap = true; return null; }
                    }
                    IntPtr h = IntPtr.Zero;
                    bool handle;
                    try { handle = nv.DeviceGetHandleByPciBusId(bus, out h) == 0; }
                    catch (EntryPointNotFoundException) { handle = false; gap = true; }
                    if (handle)
                    {
                        IntPtr hd = h;
                        d = d with
                        {
                            Bar1TotalBytes = Nv<ulong>(() => nv.DeviceGetBar1MemoryInfo(hd, out ulong bt, out _) == 0 ? bt : null),
                            Bar1FreeBytes = Nv<ulong>(() => nv.DeviceGetBar1MemoryInfo(hd, out _, out ulong bf) == 0 ? bf : null),
                            PcieGenCurrent = Nv<uint>(() => nv.DeviceGetCurrPcieLinkGeneration(hd, out uint gc) == 0 ? gc : null),
                            PcieGenMax = Nv<uint>(() => nv.DeviceGetMaxPcieLinkGeneration(hd, out uint gm) == 0 ? gm : null),
                            PcieWidth = Nv<uint>(() => nv.DeviceGetCurrPcieLinkWidth(hd, out uint w) == 0 ? w : null),
                            MaxSmClockMHz = Nv<uint>(() => nv.DeviceGetMaxClockInfo(hd, NvmlClock.Sm, out uint sm) == 0 ? sm : null),
                            PowerLimitW = Nv<double>(() => nv.DeviceGetPowerManagementLimit(hd, out uint mw) == 0 ? mw / 1000.0 : null),
                        };
                    }
                    if (gap)
                        notes.Add(string.Create(CultureInfo.InvariantCulture,
                            $"NVML lacks an entry point for device {ord}; the figures it could not read are absent"));
                }
                devices.Add(d);
                if (failedAttributes.Count > 0)
                    notes.Add(string.Create(CultureInfo.InvariantCulture, $"[{ord}] the driver did not answer {string.Join(", ", failedAttributes)}; those fields are unknown (shown as 0)"));
                if (!d.FastFp64) notes.Add(string.Create(CultureInfo.InvariantCulture, $"[{ord}] FP64 runs at 1/{d.Fp32ToFp64Ratio} of FP32: GridSim's double-precision kernels will be slow here"));
                if (d.Bar1TotalBytes is not null && !d.LargeBar1) notes.Add(string.Create(CultureInfo.InvariantCulture, $"[{ord}] BAR1 is smaller than device memory: the host cannot map all of it at once (resizable BAR is off)"));
            }
        }
        finally
        {
            try { nvml?.Shutdown(); } catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { /* already reported */ }
        }
        if (count == 0 && !countFailed) notes.Add("the CUDA driver is present but reports no device");
        return new AcceleratorReport(true, version, nvmlVersion, devices, notes);
    }
}
