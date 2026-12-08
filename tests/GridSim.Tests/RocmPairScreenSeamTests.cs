using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using GridSim.Core.Analysis;
using GridSim.Core.Analysis.Contingency;
using GridSim.Gpu;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// The ROCm pair-screen backend (<see cref="RocmPairScreenBackend"/>: a HIP C++ kernel compiled at first use by hipRTC,
/// launched through the HIP module API), hardware-free. What can be pinned without a device is pinned here: the kernel
/// source's determinism guards (FP contraction off by flag and by pragma, no fast-math option), its status codes against
/// <see cref="PairStatus"/>, the argument block's order and byte layout against the kernel signature, the launch shape, the
/// offload-architecture discovery, and the P/Invoke shapes. Whether the device gives the CPU's verdicts is
/// <see cref="RocmPairScreenDeviceTests"/>' job.
/// </summary>
public class RocmPairScreenSeamTests
{
    private static string KernelSignature()
    {
        Match m = Regex.Match(RocmPairScreenKernel.Source, @"gridsim_pair_screen\s*\((?<args>[^)]*)\)", RegexOptions.Singleline);
        Assert.True(m.Success, "the kernel signature was not found in the source");
        return m.Groups["args"].Value;
    }

    [Fact]
    public void The_kernel_is_compiled_with_fp_contraction_off_and_no_fast_math()
    {
        Assert.Contains("-ffp-contract=off", RocmPairScreenKernel.BaseOptions);
        Assert.DoesNotContain(RocmPairScreenKernel.BaseOptions, o => o.Contains("fast-math", StringComparison.Ordinal) && !o.StartsWith("-fno-", StringComparison.Ordinal));
        Assert.DoesNotContain(RocmPairScreenKernel.BaseOptions, o => o.Contains("unsafe-math", StringComparison.Ordinal) || o.Contains("fp-contract=fast", StringComparison.Ordinal));
        Assert.Contains("#pragma clang fp contract(off)", RocmPairScreenKernel.Source);
        Assert.DoesNotContain("fma(", RocmPairScreenKernel.Source);
        Assert.DoesNotContain("__fma", RocmPairScreenKernel.Source);
        Assert.Contains("extern \"C\" __global__ void " + RocmPairScreenKernel.EntryPoint, RocmPairScreenKernel.Source);
    }

    [Fact]
    public void The_kernel_mirrors_the_cpu_tests_fabs_and_isfinite()
    {
        // Math.Abs -> fabs (so -0.0 reads as +0.0, as on the CPU), double.IsFinite -> isfinite.
        Assert.Contains("!isfinite(limit)", RocmPairScreenKernel.Source);
        Assert.Contains("!(fabs(d) >= islandTol)", RocmPairScreenKernel.Source);
        Assert.Contains("const double loading = a / limit * 100.0;", RocmPairScreenKernel.Source);
        Assert.Contains("if (a + bound > limit * limScale) count++;", RocmPairScreenKernel.Source);
    }

    [Fact]
    public void The_kernel_status_codes_are_the_pair_status_values()
    {
        Assert.Equal(0, (int)PairStatus.Secure);
        Assert.Equal(1, (int)PairStatus.Flagged);
        Assert.Equal(2, (int)PairStatus.Islanded);
        Assert.Equal(3, (int)PairStatus.NotApplicable);
        Assert.Equal(4, (int)PairStatus.MemberIslands);
        Assert.Matches(@"status\[slot\] = 3; return; \}\s*// NotApplicable", RocmPairScreenKernel.Source);
        Assert.Matches(@"status\[slot\] = 4; return; \}\s*// MemberIslands", RocmPairScreenKernel.Source);
        Assert.Matches(@"status\[slot\] = 2; return; \}\s*// Islanded", RocmPairScreenKernel.Source);
        Assert.Contains("status[slot] = count > 0 ? 1 : 0;", RocmPairScreenKernel.Source);
    }

    [Fact]
    public void The_argument_block_matches_the_kernel_signature()
    {
        string[] parameters = KernelSignature().Split(',').Select(p => p.Trim()).ToArray();
        Assert.Equal(RocmPairScreenKernel.ArgumentCount, parameters.Length);

        IntPtr P(int v) => new(0x1000 + v);
        using HipKernelArgs a = RocmPairScreenBackend.Arguments(P(0), P(1), P(2), P(3), P(4), P(5),
            b: 411, k: 40, rowStart: 7, rowCount: 3, blocksPerRow: 1, PairScreenMode.NMinus1Minus1, P(15), P(16), P(17), P(18));
        Assert.Equal(RocmPairScreenKernel.ArgumentCount, a.Pointers.Length);
        for (int i = 1; i < a.Pointers.Length; i++) Assert.Equal(8, (long)a.Pointers[i] - (long)a.Pointers[i - 1]);

        for (int i = 0; i < parameters.Length; i++)
        {
            string p = parameters[i];
            if (p.Contains('*'))
                Assert.Equal(0x1000L + i, a.Raw(i));   // a pointer argument, in signature order
            else if (p.StartsWith("int ", StringComparison.Ordinal))
                Assert.Equal(0L, a.Raw(i) >> 32);      // an int: the high half of the slot stays zero
            else
                Assert.StartsWith("double ", p);
        }
        Assert.Equal(411L, a.Raw(6));
        Assert.Equal(40L, a.Raw(7));
        Assert.Equal(7L, a.Raw(8));
        Assert.Equal(3L, a.Raw(9));
        Assert.Equal(1L, a.Raw(10));
        Assert.Equal(1L, a.Raw(11));   // N-1-1
        Assert.Equal(BitConverter.DoubleToInt64Bits(PairScreenMath.Gamma), a.Raw(12));
        Assert.Equal(BitConverter.DoubleToInt64Bits(PairScreenMath.LimitTolerance), a.Raw(13));
        Assert.Equal(BitConverter.DoubleToInt64Bits(DistributionFactors.IslandingSensitivityTolerance), a.Raw(14));

        using HipKernelArgs n2 = RocmPairScreenBackend.Arguments(P(0), P(1), P(2), P(3), P(4), P(5), 1, 2, 0, 1, 1,
            PairScreenMode.NMinus2, P(15), P(16), P(17), P(18));
        Assert.Equal(0L, n2.Raw(11));
    }

    [Fact]
    public void The_argument_block_refuses_use_after_dispose_and_out_of_range_slots()
    {
        var a = new HipKernelArgs(2);
        Assert.Throws<ArgumentOutOfRangeException>(() => a.Int(2, 1));
        a.Int(1, -1);
        Assert.Equal(0xFFFFFFFFL, a.Raw(1));   // -1 in the low 4 bytes only
        a.Dispose();
        Assert.Throws<ObjectDisposedException>(() => a.Int(0, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new HipKernelArgs(0));
    }

    [Fact]
    public void The_launch_shape_covers_every_pair_of_the_chunk_in_one_dimension()
    {
        Assert.Equal((1, 64u), RocmPairScreenBackend.LaunchShape(256, 64));
        Assert.Equal((2, 128u), RocmPairScreenBackend.LaunchShape(257, 64));
        Assert.Equal((24, 24u * 70000u), RocmPairScreenBackend.LaunchShape(5900, 70000));   // past a 65,535 grid-y limit
        Assert.Throws<ArgumentOutOfRangeException>(() => RocmPairScreenBackend.LaunchShape(0, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => RocmPairScreenBackend.LaunchShape(1, 0));
    }

    [Theory]
    [InlineData(90402, "gfx942")]    // MI300X / MI300A
    [InlineData(90010, "gfx90a")]    // MI250X
    [InlineData(90008, "gfx908")]    // MI100
    [InlineData(110000, "gfx1100")]
    [InlineData(0, null)]            // a CPU node
    [InlineData(-1, null)]
    public void Gfx_target_versions_map_to_offload_architectures(int version, string? arch) =>
        Assert.Equal(arch, RocmPairScreenKernel.ArchFromGfxTargetVersion(version));

    [Fact]
    public void The_kfd_topology_gives_the_first_gpu_node_architecture()
    {
        using var root = TestTemp.NewDir("kfd-");
        void Node(int id, string props)
        {
            string d = Path.Combine(root.Path, id.ToString(System.Globalization.CultureInfo.InvariantCulture));
            Directory.CreateDirectory(d);
            File.WriteAllText(Path.Combine(d, "properties"), props);
        }
        Node(0, "cpu_cores_count 96\ngfx_target_version 0\n");
        Node(2, "simd_count 1216\ngfx_target_version 90402\n");
        Node(10, "gfx_target_version 90010\n");
        Assert.Equal("gfx942", RocmPairScreenKernel.ReadKfdArch(root.Path));
        Assert.Null(RocmPairScreenKernel.ReadKfdArch(Path.Combine(root.Path, "missing")));
    }

    [Fact]
    public void A_known_architecture_is_tried_first_then_hiprtc_default()
    {
        var sets = RocmPairScreenKernel.OptionSets("gfx942");
        Assert.Equal(2, sets.Count);
        Assert.Equal("--gpu-architecture=gfx942", sets[0][^1]);
        Assert.Equal(RocmPairScreenKernel.BaseOptions, sets[1]);
        Assert.Single(RocmPairScreenKernel.OptionSets(null));
        Assert.Single(RocmPairScreenKernel.OptionSets("  "));
    }

    [Fact]
    public void Without_a_device_try_create_returns_null_with_the_reason()
    {
        if (RocmContext.IsAvailable) return;   // RocmPairScreenDeviceTests covers the device
        Assert.Null(RocmPairScreenBackend.TryCreate(out string note));
        Assert.False(string.IsNullOrWhiteSpace(note));
    }

    // ---- P/Invoke shapes (hip_runtime_api.h, hiprtc.h) ----

    private static readonly Type Interop =
        typeof(RocmDenseLinearSolver).Assembly.GetType("GridSim.Gpu.RocmInterop")
        ?? throw new InvalidOperationException("GridSim.Gpu.RocmInterop not found.");

    private static MethodInfo Method(string name) =>
        Interop.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static).SingleOrDefault(m => m.Name == name)
        ?? throw new InvalidOperationException($"{name} missing");

    [Fact]
    public void Hip_module_and_hiprtc_entry_points_have_the_header_shapes()
    {
        // hipModuleLaunchKernel(f, gx, gy, gz, bx, by, bz, shared, stream, kernelParams, extra)
        ParameterInfo[] launch = Method("hipModuleLaunchKernel").GetParameters();
        Assert.Equal(11, launch.Length);
        Assert.All(launch.Skip(1).Take(7), p => Assert.Equal(typeof(uint), p.ParameterType));
        Assert.Equal(typeof(IntPtr[]), launch[9].ParameterType);

        Assert.Equal(5, Method("hipMemcpyAsync").GetParameters().Length);
        Assert.Equal(2, Method("hipModuleLoadData").GetParameters().Length);
        Assert.Equal(3, Method("hipModuleGetFunction").GetParameters().Length);
        Assert.Equal(6, Method("hiprtcCreateProgram").GetParameters().Length);
        Assert.Equal(3, Method("hiprtcCompileProgram").GetParameters().Length);
        Assert.True(Method("hiprtcDestroyProgram").GetParameters()[0].ParameterType.IsByRef);   // hiprtcProgram*

        foreach (string name in new[] { "hiprtcVersion", "hiprtcCreateProgram", "hiprtcCompileProgram", "hiprtcGetProgramLogSize",
                     "hiprtcGetProgramLog", "hiprtcGetCodeSize", "hiprtcGetCode", "hiprtcDestroyProgram" })
            Assert.Equal("hiprtc", Method(name).GetCustomAttribute<System.Runtime.InteropServices.DllImportAttribute>()!.Value);
        Assert.Equal(0, (int)Interop.GetField("HipRtcSuccess", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!);
    }
}
