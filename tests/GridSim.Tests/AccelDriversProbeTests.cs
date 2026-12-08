using GridSim.Drivers;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// experiment/accel-tier: GridSim.Drivers' capability probe through fake driver APIs (this machine has no NVIDIA driver,
/// and the CI boxes have none either). The real P/Invoke path is exercised by the probe test at the end, which must hold on
/// any machine: it never throws and says what it found.
/// </summary>
public class AccelDriversProbeTests
{
    /// <summary>An A100-80GB-PCIe-like device (published figures).</summary>
    private sealed class FakeCuda : ICudaDriverApi
    {
        public int InitResult { get; init; }
        public int Devices { get; init; } = 1;
        public bool Hang { get; init; }
        public int Init()
        {
            if (Hang) Thread.Sleep(Timeout.Infinite);
            return InitResult;
        }
        public int DriverGetVersion(out int version) { version = 12080; return 0; }
        public int DeviceGetCount(out int count) { count = Devices; return 0; }
        public int DeviceGet(out int device, int ordinal) { device = ordinal; return 0; }
        public int DeviceGetName(out string name, int device) { name = "NVIDIA A100 80GB PCIe"; return 0; }
        public int DeviceTotalMem(out ulong bytes, int device) { bytes = 85_899_345_920UL; return 0; }
        public int DeviceGetPciBusId(out string busId, int device) { busId = $"0000:{device + 0x17:x2}:00.0"; return 0; }
        public int DeviceGetAttribute(out int value, CudaAttribute attribute, int device)
        {
            value = attribute switch
            {
                CudaAttribute.ComputeCapabilityMajor => 8,
                CudaAttribute.ComputeCapabilityMinor => 0,
                CudaAttribute.MultiprocessorCount => 108,
                CudaAttribute.MaxThreadsPerMultiprocessor => 2048,
                CudaAttribute.MemoryClockRate => 1_512_000,
                CudaAttribute.GlobalMemoryBusWidth => 5120,
                CudaAttribute.L2CacheSize => 41_943_040,
                CudaAttribute.SingleToDoublePrecisionPerfRatio => 2,
                CudaAttribute.AsyncEngineCount => 3,
                CudaAttribute.EccEnabled or CudaAttribute.StreamPrioritiesSupported or CudaAttribute.CanMapHostMemory
                    or CudaAttribute.HostRegisterSupported or CudaAttribute.MemoryPoolsSupported => 1,
                _ => 0,
            };
            return 0;
        }
    }

    private sealed class FakeNvml : INvmlApi
    {
        public ulong Bar1 { get; init; } = 128UL << 30;
        public int Init() => 0;
        public int Shutdown() => 0;
        public int SystemGetDriverVersion(out string version) { version = "570.86.15"; return 0; }
        public int DeviceGetHandleByPciBusId(string busId, out IntPtr device) { device = new IntPtr(1); return 0; }
        public int DeviceGetBar1MemoryInfo(IntPtr device, out ulong total, out ulong free) { total = Bar1; free = Bar1 - (64UL << 20); return 0; }
        public int DeviceGetCurrPcieLinkGeneration(IntPtr device, out uint gen) { gen = 4; return 0; }
        public int DeviceGetCurrPcieLinkWidth(IntPtr device, out uint width) { width = 16; return 0; }
        public int DeviceGetMaxPcieLinkGeneration(IntPtr device, out uint gen) { gen = 4; return 0; }
        public int DeviceGetMaxClockInfo(IntPtr device, NvmlClock clock, out uint mhz) { mhz = 1410; return 0; }
        public int DeviceGetPowerManagementLimit(IntPtr device, out uint milliwatts) { milliwatts = 300_000; return 0; }
    }

    private sealed class MissingNvml : INvmlApi
    {
        public int Init() => throw new DllNotFoundException("nvml");
        public int Shutdown() => 0;
        public int SystemGetDriverVersion(out string version) { version = ""; return 1; }
        public int DeviceGetHandleByPciBusId(string busId, out IntPtr device) { device = IntPtr.Zero; return 1; }
        public int DeviceGetBar1MemoryInfo(IntPtr device, out ulong total, out ulong free) { total = free = 0; return 1; }
        public int DeviceGetCurrPcieLinkGeneration(IntPtr device, out uint gen) { gen = 0; return 1; }
        public int DeviceGetCurrPcieLinkWidth(IntPtr device, out uint width) { width = 0; return 1; }
        public int DeviceGetMaxPcieLinkGeneration(IntPtr device, out uint gen) { gen = 0; return 1; }
        public int DeviceGetMaxClockInfo(IntPtr device, NvmlClock clock, out uint mhz) { mhz = 0; return 1; }
        public int DeviceGetPowerManagementLimit(IntPtr device, out uint milliwatts) { milliwatts = 0; return 1; }
    }

    [Fact]
    public void A_data_centre_device_reports_measured_capabilities_and_derived_figures()
    {
        AcceleratorReport r = AcceleratorProbe.Probe(() => new FakeCuda(), () => new FakeNvml(), TimeSpan.FromSeconds(10));
        Assert.True(r.CudaPresent);
        Assert.Equal("12.8", r.CudaVersionText);
        Assert.Equal("570.86.15", r.NvmlDriverVersion);
        CudaDeviceCapabilities d = Assert.Single(r.Devices);
        Assert.Equal(108L * 2048, d.ResidentThreads);
        Assert.True(d.FastFp64);
        Assert.True(d.LargeBar1);
        Assert.True(d.MemoryPools && d.StreamPriorities && d.HostRegister);
        // 2 x 1.512 GHz x 640 bytes = 1935.4 GB/s, the published A100-80GB-PCIe figure.
        Assert.Equal(1935.36, d.TheoreticalBandwidthGBs, 2);
        Assert.Equal(300.0, d.PowerLimitW);
        Assert.Empty(r.Notes);
        string text = r.Format();
        Assert.Contains("221,184 resident", text);
        Assert.Contains("FP32:FP64 = 2:1 (fast FP64)", text);
        Assert.Contains("covers all device memory", text);
    }

    [Fact]
    public void A_small_bar1_and_throttled_fp64_are_called_out()
    {
        var slowCuda = new SlowFp64Cuda();
        AcceleratorReport r = AcceleratorProbe.Probe(() => slowCuda, () => new FakeNvml { Bar1 = 256UL << 20 }, TimeSpan.FromSeconds(10));
        CudaDeviceCapabilities d = Assert.Single(r.Devices);
        Assert.False(d.FastFp64);
        Assert.False(d.LargeBar1);
        Assert.Contains(r.Notes, n => n.Contains("1/32 of FP32", StringComparison.Ordinal));
        Assert.Contains(r.Notes, n => n.Contains("resizable BAR is off", StringComparison.Ordinal));
    }

    private sealed class SlowFp64Cuda : ICudaDriverApi
    {
        private readonly FakeCuda _inner = new();
        public int Init() => 0;
        public int DriverGetVersion(out int version) => _inner.DriverGetVersion(out version);
        public int DeviceGetCount(out int count) => _inner.DeviceGetCount(out count);
        public int DeviceGet(out int device, int ordinal) => _inner.DeviceGet(out device, ordinal);
        public int DeviceGetName(out string name, int device) { name = "NVIDIA RTX A4000"; return 0; }
        public int DeviceTotalMem(out ulong bytes, int device) { bytes = 17_171_480_576UL; return 0; }
        public int DeviceGetPciBusId(out string busId, int device) => _inner.DeviceGetPciBusId(out busId, device);
        public int DeviceGetAttribute(out int value, CudaAttribute attribute, int device)
        {
            if (attribute == CudaAttribute.SingleToDoublePrecisionPerfRatio) { value = 32; return 0; }
            return _inner.DeviceGetAttribute(out value, attribute, device);
        }
    }

    [Fact]
    public void Without_nvml_the_cuda_figures_stand_and_the_gap_is_named()
    {
        AcceleratorReport r = AcceleratorProbe.Probe(() => new FakeCuda(), () => new MissingNvml(), TimeSpan.FromSeconds(10));
        CudaDeviceCapabilities d = Assert.Single(r.Devices);
        Assert.Null(d.Bar1TotalBytes);
        Assert.Null(r.NvmlDriverVersion);
        Assert.Contains(r.Notes, n => n.Contains("NVML library not found", StringComparison.Ordinal));
        Assert.Contains("BAR1 unknown", r.Format());
    }

    [Fact]
    public void No_device_and_a_wedged_driver_are_reported_not_thrown()
    {
        AcceleratorReport none = AcceleratorProbe.Probe(() => new FakeCuda { InitResult = 100 }, () => new FakeNvml(), TimeSpan.FromSeconds(10));
        Assert.False(none.CudaPresent);
        Assert.Contains("cuInit returned 100", Assert.Single(none.Notes));

        AcceleratorReport wedged = AcceleratorProbe.Probe(() => new FakeCuda { Hang = true }, () => new FakeNvml(), TimeSpan.FromMilliseconds(200));
        Assert.False(wedged.CudaPresent);
        Assert.Contains("did not return", Assert.Single(wedged.Notes));
    }

    [Fact]
    public void The_low_priority_stream_factory_never_throws_and_explains_a_refusal()
    {
        // With no CUDA context current on this thread (and on a machine with no driver at all), the driver refuses or the
        // library is absent; either way the answer is a zero handle and a reason, and the caller falls back.
        IntPtr s = CudaStreams.TryCreateLowestPriority(out string note);
        if (s == IntPtr.Zero) Assert.False(string.IsNullOrWhiteSpace(note));
        else Assert.Contains("priority", note, StringComparison.Ordinal);
    }

    [Fact]
    public void The_real_probe_never_throws_on_this_machine()
    {
        AcceleratorReport r = AcceleratorProbe.Probe(TimeSpan.FromSeconds(20));
        Assert.True(r.CudaPresent ? r.Devices.Count >= 0 : r.Notes.Count > 0);
        Assert.False(string.IsNullOrWhiteSpace(r.Format()));
    }
}
