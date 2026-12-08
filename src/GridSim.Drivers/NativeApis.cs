using System.Runtime.InteropServices;
using System.Text;

namespace GridSim.Drivers;

/// <summary>
/// The CUDA driver API calls the probe needs (stock driver: nvcuda.dll on Windows, libcuda.so.1 on Linux). An interface so
/// a test supplies a fake device; <see cref="NativeCudaDriverApi"/> is the real one. Every method returns the CUresult (0 =
/// success).
/// </summary>
internal interface ICudaDriverApi
{
    int Init();
    int DriverGetVersion(out int version);
    int DeviceGetCount(out int count);
    int DeviceGet(out int device, int ordinal);
    int DeviceGetName(out string name, int device);
    int DeviceTotalMem(out ulong bytes, int device);
    int DeviceGetAttribute(out int value, CudaAttribute attribute, int device);
    int DeviceGetPciBusId(out string busId, int device);
}

/// <summary>
/// The NVML calls the probe needs (stock driver: nvml.dll on Windows, libnvidia-ml.so.1 on Linux). Devices are addressed by
/// PCI bus id so they line up with the CUDA ordinals whatever CUDA_VISIBLE_DEVICES says.
/// </summary>
internal interface INvmlApi
{
    int Init();
    int Shutdown();
    int SystemGetDriverVersion(out string version);
    int DeviceGetHandleByPciBusId(string busId, out IntPtr device);
    int DeviceGetBar1MemoryInfo(IntPtr device, out ulong total, out ulong free);
    int DeviceGetCurrPcieLinkGeneration(IntPtr device, out uint gen);
    int DeviceGetCurrPcieLinkWidth(IntPtr device, out uint width);
    int DeviceGetMaxPcieLinkGeneration(IntPtr device, out uint gen);
    int DeviceGetMaxClockInfo(IntPtr device, NvmlClock clock, out uint mhz);
    int DeviceGetPowerManagementLimit(IntPtr device, out uint milliwatts);
}

/// <summary>NVML clock domains (nvmlClockType_t).</summary>
internal enum NvmlClock : uint
{
    Graphics = 0,
    Sm = 1,
    Memory = 2,
}

/// <summary>
/// CUdevice_attribute values used by the probe. 1-91 are cross-checked against ILGPU 1.5.3's DeviceAttributeKind; 103 and
/// 115 against CUDA test programs in the GS-NVD tree; the rest follow cuda.h (CUDA 12) and are re-checked by the first
/// probe on a rented box against the header there (docs: ACCEL-TIER-PLAN, open items).
/// </summary>
internal enum CudaAttribute
{
    MaxThreadsPerBlock = 1,
    ClockRate = 13,
    MultiprocessorCount = 16,
    Integrated = 18,
    CanMapHostMemory = 19,
    ComputeMode = 20,
    ConcurrentKernels = 31,
    EccEnabled = 32,
    TccDriver = 35,
    MemoryClockRate = 36,
    GlobalMemoryBusWidth = 37,
    L2CacheSize = 38,
    MaxThreadsPerMultiprocessor = 39,
    AsyncEngineCount = 40,
    UnifiedAddressing = 41,
    ComputeCapabilityMajor = 75,
    ComputeCapabilityMinor = 76,
    StreamPrioritiesSupported = 78,
    ManagedMemory = 83,
    SingleToDoublePrecisionPerfRatio = 87,
    PageableMemoryAccess = 88,
    ConcurrentManagedAccess = 89,
    CanUseHostPointerForRegisteredMem = 91,
    CooperativeLaunch = 95,
    HostRegisterSupported = 99,
    VirtualMemoryManagementSupported = 102,
    MemoryPoolsSupported = 115,
    GpuDirectRdmaSupported = 116,
}

/// <summary>This assembly's DllImport resolver. The file names live in <see cref="NativeDriverLibraries"/> (shared with
/// GridSim.Gpu's ROCm resolver); this only registers it for GridSim.Drivers.</summary>
internal static class DriverLibraries
{
    public const string Cuda = NativeDriverLibraries.Cuda;
    public const string Nvml = NativeDriverLibraries.Nvml;

    static DriverLibraries()
    {
        try { NativeLibrary.SetDllImportResolver(typeof(DriverLibraries).Assembly, Resolve); }
        catch (InvalidOperationException) { /* already set for this assembly */ }
    }

    /// <summary>Touch to register the resolver before the first P/Invoke.</summary>
    public static void EnsureRegistered() { }

    internal static string[] Candidates(string name) => NativeDriverLibraries.Candidates(name).ToArray();

    private static IntPtr Resolve(string name, System.Reflection.Assembly asm, DllImportSearchPath? path) =>
        NativeDriverLibraries.Resolve(name, asm);
}

/// <summary>The real CUDA driver API.</summary>
internal sealed class NativeCudaDriverApi : ICudaDriverApi
{
    public NativeCudaDriverApi() => DriverLibraries.EnsureRegistered();

    public int Init() => Native.cuInit(0);
    public int DriverGetVersion(out int version) => Native.cuDriverGetVersion(out version);
    public int DeviceGetCount(out int count) => Native.cuDeviceGetCount(out count);
    public int DeviceGet(out int device, int ordinal) => Native.cuDeviceGet(out device, ordinal);
    public int DeviceTotalMem(out ulong bytes, int device) => Native.cuDeviceTotalMem_v2(out bytes, device);
    public int DeviceGetAttribute(out int value, CudaAttribute attribute, int device) => Native.cuDeviceGetAttribute(out value, (int)attribute, device);

    public int DeviceGetName(out string name, int device)
    {
        var buf = new byte[256];
        int rc = Native.cuDeviceGetName(buf, buf.Length, device);
        name = rc == 0 ? CString(buf) : "";
        return rc;
    }

    public int DeviceGetPciBusId(out string busId, int device)
    {
        var buf = new byte[64];
        int rc = Native.cuDeviceGetPCIBusId(buf, buf.Length, device);
        busId = rc == 0 ? CString(buf) : "";
        return rc;
    }

    internal static string CString(byte[] buf)
    {
        int n = Array.IndexOf(buf, (byte)0);
        return Encoding.ASCII.GetString(buf, 0, n < 0 ? buf.Length : n);
    }

    private static class Native
    {
        [DllImport(DriverLibraries.Cuda)] internal static extern int cuInit(uint flags);
        [DllImport(DriverLibraries.Cuda)] internal static extern int cuDriverGetVersion(out int version);
        [DllImport(DriverLibraries.Cuda)] internal static extern int cuDeviceGetCount(out int count);
        [DllImport(DriverLibraries.Cuda)] internal static extern int cuDeviceGet(out int device, int ordinal);
        [DllImport(DriverLibraries.Cuda)] internal static extern int cuDeviceGetName([Out] byte[] name, int len, int device);
        [DllImport(DriverLibraries.Cuda)] internal static extern int cuDeviceTotalMem_v2(out ulong bytes, int device);
        [DllImport(DriverLibraries.Cuda)] internal static extern int cuDeviceGetAttribute(out int value, int attribute, int device);
        [DllImport(DriverLibraries.Cuda)] internal static extern int cuDeviceGetPCIBusId([Out] byte[] busId, int len, int device);
    }
}

/// <summary>The real NVML.</summary>
internal sealed class NativeNvmlApi : INvmlApi
{
    public NativeNvmlApi() => DriverLibraries.EnsureRegistered();

    public int Init() => Native.nvmlInit_v2();
    public int Shutdown() => Native.nvmlShutdown();

    public int SystemGetDriverVersion(out string version)
    {
        var buf = new byte[96];
        int rc = Native.nvmlSystemGetDriverVersion(buf, (uint)buf.Length);
        version = rc == 0 ? NativeCudaDriverApi.CString(buf) : "";
        return rc;
    }

    public int DeviceGetHandleByPciBusId(string busId, out IntPtr device)
    {
        byte[] id = Encoding.ASCII.GetBytes(busId + "\0");
        return Native.nvmlDeviceGetHandleByPciBusId_v2(id, out device);
    }

    public int DeviceGetBar1MemoryInfo(IntPtr device, out ulong total, out ulong free)
    {
        int rc = Native.nvmlDeviceGetBAR1MemoryInfo(device, out Bar1Memory m);
        total = m.Total;
        free = m.Free;
        return rc;
    }

    public int DeviceGetCurrPcieLinkGeneration(IntPtr device, out uint gen) => Native.nvmlDeviceGetCurrPcieLinkGeneration(device, out gen);
    public int DeviceGetCurrPcieLinkWidth(IntPtr device, out uint width) => Native.nvmlDeviceGetCurrPcieLinkWidth(device, out width);
    public int DeviceGetMaxPcieLinkGeneration(IntPtr device, out uint gen) => Native.nvmlDeviceGetMaxPcieLinkGeneration(device, out gen);
    public int DeviceGetMaxClockInfo(IntPtr device, NvmlClock clock, out uint mhz) => Native.nvmlDeviceGetMaxClockInfo(device, (uint)clock, out mhz);
    public int DeviceGetPowerManagementLimit(IntPtr device, out uint milliwatts) => Native.nvmlDeviceGetPowerManagementLimit(device, out milliwatts);

    [StructLayout(LayoutKind.Sequential)]
    private struct Bar1Memory
    {
        public ulong Total;
        public ulong Free;
        public ulong Used;
    }

    private static class Native
    {
        [DllImport(DriverLibraries.Nvml)] internal static extern int nvmlInit_v2();
        [DllImport(DriverLibraries.Nvml)] internal static extern int nvmlShutdown();
        [DllImport(DriverLibraries.Nvml)] internal static extern int nvmlSystemGetDriverVersion([Out] byte[] version, uint length);
        [DllImport(DriverLibraries.Nvml)] internal static extern int nvmlDeviceGetHandleByPciBusId_v2(byte[] busId, out IntPtr device);
        [DllImport(DriverLibraries.Nvml)] internal static extern int nvmlDeviceGetBAR1MemoryInfo(IntPtr device, out Bar1Memory bar1);
        [DllImport(DriverLibraries.Nvml)] internal static extern int nvmlDeviceGetCurrPcieLinkGeneration(IntPtr device, out uint gen);
        [DllImport(DriverLibraries.Nvml)] internal static extern int nvmlDeviceGetCurrPcieLinkWidth(IntPtr device, out uint width);
        [DllImport(DriverLibraries.Nvml)] internal static extern int nvmlDeviceGetMaxPcieLinkGeneration(IntPtr device, out uint gen);
        [DllImport(DriverLibraries.Nvml)] internal static extern int nvmlDeviceGetMaxClockInfo(IntPtr device, uint clockType, out uint mhz);
        [DllImport(DriverLibraries.Nvml)] internal static extern int nvmlDeviceGetPowerManagementLimit(IntPtr device, out uint milliwatts);
    }
}
