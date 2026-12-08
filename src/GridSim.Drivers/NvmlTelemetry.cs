using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace GridSim.Drivers;

/// <summary>One NVML reading of a device. Every field is null when NVML did not give it (an older driver, a GeForce card
/// that hides power, no permission).</summary>
public sealed record DeviceTelemetry(
    string PciBusId,
    DateTimeOffset At,
    uint? GpuUtilPct,
    uint? MemoryUtilPct,
    uint? SmClockMHz,
    uint? MemoryClockMHz,
    double? PowerW,
    uint? TemperatureC,
    ulong? MemoryUsedBytes,
    ulong? MemoryTotalBytes)
{
    /// <summary>One line for the CLI, AccelBench and the evidence record.</summary>
    public string Format()
    {
        var ci = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        sb.Append(ci, $"{PciBusId} @ {At:HH:mm:ss.fff}: ");
        sb.Append(GpuUtilPct is uint g ? string.Create(ci, $"util {g}%") : "util -");
        if (MemoryUtilPct is uint mu) sb.Append(ci, $" (mem {mu}%)");
        if (SmClockMHz is uint sm) sb.Append(ci, $"; SM {sm} MHz");
        if (MemoryClockMHz is uint mc) sb.Append(ci, $"; mem {mc} MHz");
        if (PowerW is double w) sb.Append(ci, $"; {w:F0} W");
        if (TemperatureC is uint t) sb.Append(ci, $"; {t} C");
        if (MemoryUsedBytes is ulong u && MemoryTotalBytes is ulong tot)
            sb.Append(ci, $"; VRAM {u / 1048576.0:F0}/{tot / 1048576.0:F0} MiB");
        return sb.ToString();
    }
}

/// <summary>The NVML calls the telemetry sampler needs. Separate from <see cref="INvmlApi"/> (the probe's) so the probe's
/// test fake is untouched.</summary>
internal interface INvmlTelemetryApi
{
    int Init();
    int Shutdown();
    int DeviceGetHandleByPciBusId(string busId, out IntPtr device);
    int DeviceGetUtilizationRates(IntPtr device, out uint gpu, out uint memory);
    int DeviceGetClockInfo(IntPtr device, NvmlClock clock, out uint mhz);
    int DeviceGetPowerUsage(IntPtr device, out uint milliwatts);
    int DeviceGetTemperature(IntPtr device, out uint celsius);
    int DeviceGetMemoryInfo(IntPtr device, out ulong total, out ulong used);
}

/// <summary>
/// experiment/accel-tier: samples device load, clocks, power and temperature from the stock NVIDIA driver (NVML) while
/// accelerator work runs, so a timing can be read against what the card was actually doing (clocked down, power capped,
/// shared with another tenant on a rented box). Holds NVML initialised for its lifetime; one per process is enough.
/// Never throws for a driver condition: <see cref="TryOpen"/> returns null when NVML is absent.
/// </summary>
public sealed class NvmlTelemetry : IDisposable
{
    private readonly INvmlTelemetryApi _api;
    private readonly Dictionary<string, IntPtr> _handles = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _gate = new();
    private bool _open = true;

    private NvmlTelemetry(INvmlTelemetryApi api) => _api = api;

    /// <summary>Initialise NVML, or null with the reason in <paramref name="note"/>.</summary>
    public static NvmlTelemetry? TryOpen(out string note) => TryOpen(new NativeNvmlTelemetryApi(), out note);

    internal static NvmlTelemetry? TryOpen(INvmlTelemetryApi api, out string note)
    {
        try
        {
            int rc = api.Init();
            if (rc != 0) { note = string.Create(CultureInfo.InvariantCulture, $"nvmlInit returned {rc}"); return null; }
            note = "NVML open";
            return new NvmlTelemetry(api);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            note = $"NVML unavailable ({ex.GetType().Name})";
            return null;
        }
    }

    /// <summary>Read device <paramref name="pciBusId"/> now (the bus id is the one <see cref="CudaDeviceCapabilities.PciBusId"/>
    /// reports). Null when the device is not found.</summary>
    public DeviceTelemetry? Sample(string pciBusId)
    {
        ArgumentNullException.ThrowIfNull(pciBusId);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(!_open, this);
            if (!_handles.TryGetValue(pciBusId, out IntPtr dev))
            {
                if (_api.DeviceGetHandleByPciBusId(pciBusId, out dev) != 0) return null;
                _handles[pciBusId] = dev;
            }
            uint? gpu = null, mem = null;
            if (_api.DeviceGetUtilizationRates(dev, out uint g, out uint m) == 0) { gpu = g; mem = m; }
            uint? sm = _api.DeviceGetClockInfo(dev, NvmlClock.Sm, out uint smc) == 0 ? smc : null;
            uint? mclk = _api.DeviceGetClockInfo(dev, NvmlClock.Memory, out uint mc) == 0 ? mc : null;
            double? watts = _api.DeviceGetPowerUsage(dev, out uint mw) == 0 ? mw / 1000.0 : null;
            uint? temp = _api.DeviceGetTemperature(dev, out uint t) == 0 ? t : null;
            ulong? used = null, total = null;
            if (_api.DeviceGetMemoryInfo(dev, out ulong tot, out ulong u) == 0) { used = u; total = tot; }
            return new DeviceTelemetry(pciBusId, DateTimeOffset.UtcNow, gpu, mem, sm, mclk, watts, temp, used, total);
        }
    }

    /// <summary>Shut NVML down.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (!_open) return;
            _open = false;
            _handles.Clear();
            try { _ = _api.Shutdown(); }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { /* opened => present */ }
        }
    }
}

/// <summary>The real NVML telemetry calls.</summary>
internal sealed class NativeNvmlTelemetryApi : INvmlTelemetryApi
{
    private const uint TemperatureGpu = 0;   // NVML_TEMPERATURE_GPU

    public NativeNvmlTelemetryApi() => DriverLibraries.EnsureRegistered();

    public int Init() => Native.nvmlInit_v2();
    public int Shutdown() => Native.nvmlShutdown();

    public int DeviceGetHandleByPciBusId(string busId, out IntPtr device) =>
        Native.nvmlDeviceGetHandleByPciBusId_v2(Encoding.ASCII.GetBytes(busId + "\0"), out device);

    public int DeviceGetUtilizationRates(IntPtr device, out uint gpu, out uint memory)
    {
        int rc = Native.nvmlDeviceGetUtilizationRates(device, out Utilization u);
        gpu = u.Gpu;
        memory = u.Memory;
        return rc;
    }

    public int DeviceGetClockInfo(IntPtr device, NvmlClock clock, out uint mhz) => Native.nvmlDeviceGetClockInfo(device, (uint)clock, out mhz);
    public int DeviceGetPowerUsage(IntPtr device, out uint milliwatts) => Native.nvmlDeviceGetPowerUsage(device, out milliwatts);
    public int DeviceGetTemperature(IntPtr device, out uint celsius) => Native.nvmlDeviceGetTemperature(device, TemperatureGpu, out celsius);

    public int DeviceGetMemoryInfo(IntPtr device, out ulong total, out ulong used)
    {
        int rc = Native.nvmlDeviceGetMemoryInfo(device, out Memory m);
        total = m.Total;
        used = m.Used;
        return rc;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Utilization
    {
        public uint Gpu;
        public uint Memory;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Memory   // nvmlMemory_t (v1): total, free, used
    {
        public ulong Total;
        public ulong Free;
        public ulong Used;
    }

    private static class Native
    {
        [DllImport(DriverLibraries.Nvml)] internal static extern int nvmlInit_v2();
        [DllImport(DriverLibraries.Nvml)] internal static extern int nvmlShutdown();
        [DllImport(DriverLibraries.Nvml)] internal static extern int nvmlDeviceGetHandleByPciBusId_v2(byte[] busId, out IntPtr device);
        [DllImport(DriverLibraries.Nvml)] internal static extern int nvmlDeviceGetUtilizationRates(IntPtr device, out Utilization u);
        [DllImport(DriverLibraries.Nvml)] internal static extern int nvmlDeviceGetClockInfo(IntPtr device, uint clockType, out uint mhz);
        [DllImport(DriverLibraries.Nvml)] internal static extern int nvmlDeviceGetPowerUsage(IntPtr device, out uint milliwatts);
        [DllImport(DriverLibraries.Nvml)] internal static extern int nvmlDeviceGetTemperature(IntPtr device, uint sensor, out uint celsius);
        [DllImport(DriverLibraries.Nvml)] internal static extern int nvmlDeviceGetMemoryInfo(IntPtr device, out Memory m);
    }
}
