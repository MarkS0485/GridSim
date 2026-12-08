using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace GridSim.Gpu;

/// <summary>
/// The N-2 / N-1-1 pair-screen kernel for AMD devices, as HIP C++ source compiled at first use by hipRTC (librocrtc /
/// libhiprtc, which ships with ROCm), so neither hipcc nor OpenCL is needed: the DigitalOcean ROCm image has no working
/// OpenCL platform, which is the only route ILGPU has to an AMD card. The code object is loaded with the HIP module API
/// (<c>hipModuleLoadData</c> / <c>hipModuleGetFunction</c>) and launched by <see cref="RocmPairScreenBackend"/>.
/// <para>
/// <b>Arithmetic.</b> The kernel is <see cref="GridSim.Core.Analysis.Contingency.PairScreenMath.EvaluatePair"/> line for
/// line: the same operations in the same order and association, <c>fabs</c> where the CPU calls <c>Math.Abs</c>,
/// <c>isfinite</c> where it calls <c>double.IsFinite</c>, and IEEE binary64 throughout. It is compiled with
/// <c>-ffp-contract=off</c> (and <c>#pragma clang fp contract(off)</c> in the body, so a toolchain that ignored the flag
/// still cannot fuse a multiply and an add) and without any fast-math option, so no FMA, reassociation or reciprocal
/// division is allowed; AMDGPU's double division and FP64 denormals are IEEE by default. Each of those operations is correctly rounded
/// on both sides, so the device verdicts (status, violation count, worst branch) and loadings are expected to be the CPU's
/// bit for bit. That is the design claim; it is UNVERIFIED until the device tests run (<c>RocmPairScreenDeviceTests</c>
/// assert it). Outside that claim the contract is the one every pair-screen backend has: agreement within the
/// machine-epsilon bound of <c>PairScreenMath</c>.
/// </para>
/// <para>
/// <b>Layout.</b> Branch-major LODF (<c>Lt[l * K + i]</c>, the layout <see cref="GpuPairScreenBackend.LodfLayout.BranchMajor"/>
/// uses), one thread per pair, the second outage j the fastest index so a wavefront reads consecutive addresses. The grid
/// is one-dimensional: <c>blocksPerRow</c> blocks of <see cref="BlockSize"/> threads per row of the chunk, so a chunk of
/// any row count fits one launch (no 65,535 limit on a second grid dimension).
/// </para>
/// </summary>
internal static class RocmPairScreenKernel
{
    /// <summary>The kernel's unmangled name (extern "C").</summary>
    public const string EntryPoint = "gridsim_pair_screen";

    /// <summary>Threads per block (four 64-wide wavefronts on CDNA).</summary>
    public const int BlockSize = 256;

    /// <summary>Kernel argument count: 6 input pointers, 6 ints, 3 doubles, 4 output pointers.</summary>
    public const int ArgumentCount = 19;

    /// <summary>Environment variable that names the offload architecture explicitly (e.g. <c>gfx942</c>), overriding the
    /// one read from the KFD topology.</summary>
    public const string ArchEnvironmentVariable = "GRIDSIM_HIPRTC_ARCH";

    /// <summary>The options every compile uses: optimise, and never contract a multiply and an add. No fast-math option is
    /// given (hipRTC sets none by default), so no reassociation or approximate division is allowed either.</summary>
    public static IReadOnlyList<string> BaseOptions { get; } = ["-O3", "-ffp-contract=off"];

    /// <summary>The HIP C++ source. Status codes are <see cref="GridSim.Core.Analysis.Contingency.PairStatus"/>'s values.</summary>
    public const string Source = """
// GridSim N-2 / N-1-1 DC pair screen (hipRTC). Mirrors PairScreenMath.EvaluatePair operation for operation.
// Compiled with -ffp-contract=off and no fast-math: no FMA, no reassociation, IEEE division.
extern "C" __global__ void gridsim_pair_screen(
    const int* __restrict__ cand, const double* __restrict__ lodfT, const unsigned char* __restrict__ islands,
    const double* __restrict__ f, const double* __restrict__ g, const double* __restrict__ lim,
    int B, int K, int rowStart, int rowCount, int blocksPerRow, int mode,
    double gamma, double limitTol, double islandTol,
    unsigned char* __restrict__ status, int* __restrict__ viol, int* __restrict__ worstOut, double* __restrict__ loadOut)
{
#pragma clang fp contract(off)
    const int r = (int)(blockIdx.x / (unsigned int)blocksPerRow);
    const int j = (int)((blockIdx.x % (unsigned int)blocksPerRow) * blockDim.x + threadIdx.x);
    if (r >= rowCount || j >= K) return;
    const int i = rowStart + r;
    const long long slot = (long long)r * K + j;
    const long long kc = (long long)K;
    viol[slot] = 0;
    worstOut[slot] = -1;
    loadOut[slot] = 0.0;
    const bool applicable = i != j && (mode == 1 || j > i);
    if (!applicable) { status[slot] = 3; return; }            // NotApplicable

    const int k = cand[i];
    const int m = cand[j];
    const long long ci = (long long)i * B;                     // first-state rows (g) stay candidate-major
    const double lkm = lodfT[(long long)k * kc + j];           // L[k, m]
    const double lmk = lodfT[(long long)m * kc + i];           // L[m, k]
    const double d = 1.0 - lkm * lmk;
    if (islands[i] != 0 || islands[j] != 0) { status[slot] = 4; return; }   // MemberIslands
    if (!(fabs(d) >= islandTol)) { status[slot] = 2; return; }              // Islanded
    const double ad = fabs(d);
    const double amp = 1.0 + fabs(lkm * lmk) / ad;
    const double limScale = 1.0 + limitTol;

    int count = 0;
    int worst = -1;
    double worstLoading = 0.0;
    if (mode == 0)
    {
        const double fk = f[k];
        const double fm = f[m];
        const double xk = (fk + lkm * fm) / d;
        const double xm = (fm + lmk * fk) / d;
        const double xkAbs = (fabs(fk) + fabs(lkm) * fabs(fm)) / ad;
        const double xmAbs = (fabs(fm) + fabs(lmk) * fabs(fk)) / ad;
        for (int l = 0; l < B; l++)
        {
            const double limit = lim[l];
            if (l == k || l == m || !isfinite(limit)) continue;
            const long long row = (long long)l * kc;
            const double lk = lodfT[row + i];
            const double lm = lodfT[row + j];
            const double fl = f[l];
            const double post = fl + lk * xk + lm * xm;
            const double mag = fabs(fl) + fabs(lk) * xkAbs + fabs(lm) * xmAbs;
            const double bound = gamma * mag * amp;
            const double a = fabs(post);
            const double loading = a / limit * 100.0;
            if (worst < 0 || loading > worstLoading) { worst = l; worstLoading = loading; }
            if (a + bound > limit * limScale) count++;
        }
    }
    else
    {
        const double gm = g[ci + m];
        const double gmAbs = fabs(gm);
        for (int l = 0; l < B; l++)
        {
            const double limit = lim[l];
            if (l == k || l == m || !isfinite(limit)) continue;
            const long long row = (long long)l * kc;
            const double lk = lodfT[row + i];
            const double lm = lodfT[row + j];
            const double gl = g[ci + l];
            const double lPrime = (lm + lk * lkm) / d;
            const double post = gl + lPrime * gm;
            const double bound = gamma * (fabs(gl) + (fabs(lm) + fabs(lk) * fabs(lkm)) / ad * gmAbs) * amp;
            const double a = fabs(post);
            const double loading = a / limit * 100.0;
            if (worst < 0 || loading > worstLoading) { worst = l; worstLoading = loading; }
            if (a + bound > limit * limScale) count++;
        }
    }
    status[slot] = count > 0 ? 1 : 0;                          // Flagged : Secure
    viol[slot] = count;
    worstOut[slot] = worst;
    loadOut[slot] = worstLoading;
}
""";

    /// <summary>
    /// The offload architecture name for a KFD <c>gfx_target_version</c> (major * 10000 + minor * 100 + stepping, the
    /// minor and stepping printed as hex digits): 90402 is <c>gfx942</c> (MI300X), 90010 is <c>gfx90a</c> (MI250X),
    /// 110000 is <c>gfx1100</c>. Null for 0 (a CPU node) or a value that is not a version.
    /// </summary>
    public static string? ArchFromGfxTargetVersion(int version)
    {
        if (version <= 0) return null;
        int major = version / 10000, minor = version / 100 % 100, stepping = version % 100;
        if (major == 0 || minor > 15 || stepping > 15) return null;
        return string.Create(CultureInfo.InvariantCulture, $"gfx{major}{minor:x}{stepping:x}");
    }

    /// <summary>
    /// The offload architecture of the first GPU node in the Linux KFD topology
    /// (<c>/sys/class/kfd/kfd/topology/nodes/N/properties</c>, line <c>gfx_target_version</c>), or null when there is none
    /// (Windows, no permission, a CPU-only node list). Never throws.
    /// </summary>
    public static string? ReadKfdArch(string root = "/sys/class/kfd/kfd/topology/nodes")
    {
        try
        {
            if (!Directory.Exists(root)) return null;
            var nodes = Directory.GetDirectories(root)
                .Select(d => (Dir: d, Ok: int.TryParse(Path.GetFileName(d), NumberStyles.None, CultureInfo.InvariantCulture, out int n), N: n))
                .Where(t => t.Ok).OrderBy(t => t.N);
            foreach ((string dir, _, _) in nodes)
            {
                string props = Path.Combine(dir, "properties");
                if (!File.Exists(props)) continue;
                foreach (string line in File.ReadLines(props))
                {
                    if (!line.StartsWith("gfx_target_version ", StringComparison.Ordinal)) continue;
                    if (int.TryParse(line.AsSpan("gfx_target_version ".Length).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int v)
                        && ArchFromGfxTargetVersion(v) is string arch)
                        return arch;
                }
            }
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return null;
        }
    }

    /// <summary>
    /// The option sets to try, in order: the base options with <c>--gpu-architecture=</c> the named architecture
    /// (<paramref name="arch"/>, from <see cref="ArchEnvironmentVariable"/> or the KFD topology), then the base options
    /// alone (hipRTC's own default target, the current device). One set when no architecture is known.
    /// </summary>
    public static IReadOnlyList<IReadOnlyList<string>> OptionSets(string? arch)
    {
        var sets = new List<IReadOnlyList<string>>();
        if (!string.IsNullOrWhiteSpace(arch)) sets.Add([.. BaseOptions, "--gpu-architecture=" + arch.Trim()]);
        sets.Add(BaseOptions);
        return sets;
    }

    private static readonly object CompileLock = new();
    private static IntPtr _module, _function;
    private static string? _note;
    private static bool _tried;

    /// <summary>
    /// The loaded kernel, compiling and loading it on the first call (once per process; the module stays loaded for the
    /// process's lifetime). <see cref="IntPtr.Zero"/> with the reason (including the hipRTC log) in <paramref name="note"/>
    /// when hipRTC is missing, the compile fails or the code object does not load. Never throws for a driver condition.
    /// Call only when <see cref="RocmContext.IsAvailable"/>.
    /// </summary>
    public static IntPtr Function(out string note)
    {
        lock (CompileLock)
        {
            if (!_tried)
            {
                _tried = true;
                lock (RocmContext.Lock) (_module, _function, _note) = CompileAndLoad();
            }
            note = _note!;
            return _function;
        }
    }

    private static (IntPtr Module, IntPtr Function, string Note) CompileAndLoad()
    {
        string? arch = Environment.GetEnvironmentVariable(ArchEnvironmentVariable);
        string archSource = string.IsNullOrWhiteSpace(arch) ? "KFD topology" : ArchEnvironmentVariable;
        if (string.IsNullOrWhiteSpace(arch)) arch = ReadKfdArch();
        var failures = new List<string>();
        try
        {
            if (!RocmInterop.TryLoadLikePInvoke(RocmInterop.HipRtcLib))
                return (IntPtr.Zero, IntPtr.Zero, $"hipRTC library ('{RocmInterop.HipRtcLib}') not found");
            _ = RocmInterop.hiprtcVersion(out int major, out int minor);
            foreach (IReadOnlyList<string> options in OptionSets(arch))
            {
                string opts = string.Join(' ', options);
                byte[]? code = Compile(options, out string log, out string? error);
                if (code is null) { failures.Add($"[{opts}] {error}{Log(log)}"); continue; }
                int rc = RocmInterop.hipModuleLoadData(out IntPtr module, code);
                if (rc != RocmInterop.HipSuccess) { failures.Add($"[{opts}] hipModuleLoadData: {RocmInterop.HipErrorText(rc)}"); continue; }
                rc = RocmInterop.hipModuleGetFunction(out IntPtr fn, module, Ascii(EntryPoint));
                if (rc != RocmInterop.HipSuccess)
                {
                    _ = RocmInterop.hipModuleUnload(module);
                    failures.Add($"[{opts}] hipModuleGetFunction: {RocmInterop.HipErrorText(rc)}");
                    continue;
                }
                string archNote = options.Count > BaseOptions.Count ? $"{arch} (from the {archSource})" : "hipRTC's default target";
                return (module, fn, string.Create(CultureInfo.InvariantCulture,
                    $"hipRTC {major}.{minor}: {code.Length:N0}-byte code object for {archNote}, options {opts}"));
            }
            return (IntPtr.Zero, IntPtr.Zero, "hipRTC could not build the pair-screen kernel: " + string.Join("; ", failures));
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return (IntPtr.Zero, IntPtr.Zero, $"hipRTC unavailable ({ex.GetType().Name}: {ex.Message})");
        }

        static string Log(string log) => string.IsNullOrWhiteSpace(log) ? "" : " log: " + log.Trim();
    }

    /// <summary>Compile <see cref="Source"/> with <paramref name="options"/>; the code object, or null with the reason.</summary>
    private static byte[]? Compile(IReadOnlyList<string> options, out string log, out string? error)
    {
        log = "";
        error = null;
        IntPtr prog = IntPtr.Zero;
        var optPtrs = new IntPtr[options.Count];
        try
        {
            int rc = RocmInterop.hiprtcCreateProgram(out prog, Utf8(Source), Ascii("gridsim_pair_screen.hip"), 0, IntPtr.Zero, IntPtr.Zero);
            if (rc != RocmInterop.HipRtcSuccess) { error = $"hiprtcCreateProgram returned {rc}"; return null; }
            for (int o = 0; o < options.Count; o++) optPtrs[o] = Marshal.StringToCoTaskMemUTF8(options[o]);
            int compiled = RocmInterop.hiprtcCompileProgram(prog, optPtrs.Length, optPtrs);
            if (RocmInterop.hiprtcGetProgramLogSize(prog, out nuint logSize) == RocmInterop.HipRtcSuccess && logSize > 1)
            {
                var buf = new byte[(int)logSize];
                if (RocmInterop.hiprtcGetProgramLog(prog, buf) == RocmInterop.HipRtcSuccess)
                {
                    int len = Array.IndexOf(buf, (byte)0);
                    log = Encoding.UTF8.GetString(buf, 0, len < 0 ? buf.Length : len);
                }
            }
            if (compiled != RocmInterop.HipRtcSuccess) { error = $"hiprtcCompileProgram returned {compiled}"; return null; }
            rc = RocmInterop.hiprtcGetCodeSize(prog, out nuint size);
            if (rc != RocmInterop.HipRtcSuccess || size == 0) { error = $"hiprtcGetCodeSize returned {rc} (size {size})"; return null; }
            var code = new byte[(int)size];
            rc = RocmInterop.hiprtcGetCode(prog, code);
            if (rc != RocmInterop.HipRtcSuccess) { error = $"hiprtcGetCode returned {rc}"; return null; }
            return code;
        }
        finally
        {
            foreach (IntPtr p in optPtrs) if (p != IntPtr.Zero) Marshal.FreeCoTaskMem(p);
            if (prog != IntPtr.Zero) _ = RocmInterop.hiprtcDestroyProgram(ref prog);
        }
    }

    internal static byte[] Ascii(string s) => Encoding.ASCII.GetBytes(s + "\0");

    internal static byte[] Utf8(string s) => Encoding.UTF8.GetBytes(s + "\0");
}

/// <summary>
/// The <c>void** kernelParams</c> block of one <c>hipModuleLaunchKernel</c>: one 8-byte, 8-aligned native slot per
/// argument holding its value (an int in the low 4 bytes, little-endian, as the kernel reads it), and the array of the
/// slots' addresses. hipModuleLaunchKernel copies the values at launch, so the block may be freed right after the call.
/// </summary>
internal sealed class HipKernelArgs : IDisposable
{
    private IntPtr _block;

    /// <summary>A zeroed block for <paramref name="count"/> arguments.</summary>
    public HipKernelArgs(int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);
        _block = Marshal.AllocHGlobal(count * 8);
        Pointers = new IntPtr[count];
        for (int a = 0; a < count; a++)
        {
            Pointers[a] = _block + a * 8;
            Marshal.WriteInt64(Pointers[a], 0);
        }
    }

    /// <summary>The kernelParams array: element a is the address of argument a's value.</summary>
    public IntPtr[] Pointers { get; }

    /// <summary>Set argument <paramref name="a"/> to a device pointer.</summary>
    public HipKernelArgs Ptr(int a, IntPtr value) { Marshal.WriteIntPtr(Slot(a), value); return this; }

    /// <summary>Set argument <paramref name="a"/> to a 32-bit int.</summary>
    public HipKernelArgs Int(int a, int value) { Marshal.WriteInt32(Slot(a), value); return this; }

    /// <summary>Set argument <paramref name="a"/> to a double (its exact bits).</summary>
    public HipKernelArgs Double(int a, double value) { Marshal.WriteInt64(Slot(a), BitConverter.DoubleToInt64Bits(value)); return this; }

    /// <summary>The 8 bytes of argument <paramref name="a"/> as a little-endian 64-bit value (tests).</summary>
    public long Raw(int a) => Marshal.ReadInt64(Slot(a));

    private IntPtr Slot(int a)
    {
        ObjectDisposedException.ThrowIf(_block == IntPtr.Zero, this);
        if ((uint)a >= (uint)Pointers.Length) throw new ArgumentOutOfRangeException(nameof(a));
        return Pointers[a];
    }

    /// <summary>Free the native block.</summary>
    public void Dispose()
    {
        if (_block == IntPtr.Zero) return;
        Marshal.FreeHGlobal(_block);
        _block = IntPtr.Zero;
    }
}
