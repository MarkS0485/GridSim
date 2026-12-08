using System.Runtime.InteropServices;

namespace GridSim.Drivers;

/// <summary>
/// experiment/accel-tier: the ONE place that knows the real per-OS file names of the stock vendor driver libraries. Each
/// assembly can register only one DllImport resolver, so GridSim.Drivers and GridSim.Gpu each keep their own resolver but
/// both ask this table, and a new name (or a new versioned .so) is added here once.
/// <para>
/// Two search routes, kept as they were before the move:
/// <list type="bullet">
/// <item><b>NVIDIA</b> (CUDA driver API, NVML): System32 and the safe directories only. The driver installs these
/// system-wide; nothing beside the app may stand in for them.</item>
/// <item><b>AMD</b> (HIP runtime, hipSOLVER, rocSPARSE, rocBLAS): the default search, then <c>$ROCM_PATH/lib</c>
/// (default <c>/opt/rocm</c>). A runtime-only ROCm install often has only the versioned .so (GR-466 for the Windows
/// HIP SDK's versioned DLL).</item>
/// </list>
/// </para>
/// </summary>
public static class NativeDriverLibraries
{
    /// <summary>The CUDA driver API (nvcuda.dll / libcuda.so.1).</summary>
    public const string Cuda = "gridsim-cuda";

    /// <summary>NVML (nvml.dll / libnvidia-ml.so.1).</summary>
    public const string Nvml = "gridsim-nvml";

    /// <summary>The HIP runtime. The value is the base name GridSim.Gpu's ROCm P/Invokes have always used.</summary>
    public const string HipRuntime = "amdhip64";

    /// <summary>hipSOLVER.</summary>
    public const string HipSolver = "hipsolver";

    /// <summary>rocSPARSE.</summary>
    public const string RocSparse = "rocsparse";

    /// <summary>rocBLAS.</summary>
    public const string RocBlas = "rocblas";

    /// <summary>rocSOLVER (the strided-batched dense LU behind GridSim.Gpu's ROCm batched solver).</summary>
    public const string RocSolver = "rocsolver";

    /// <summary>hipRTC, the runtime compiler that ships with ROCm (GridSim.Gpu's ROCm pair-screen kernel is compiled with it
    /// at first use, so no hipcc is needed at build time). Older ROCm releases export the hiprtc* entry points from the HIP
    /// runtime itself, so the HIP runtime's file names are the last candidates.</summary>
    public const string HipRtc = "hiprtc";

    /// <summary>The legacy logical name GridSim.Gpu's CUDA diagnostic probe imports ("cuda"); same files as <see cref="Cuda"/>,
    /// searched the way GridSim.Gpu always searched it (the default route).</summary>
    public const string LegacyCuda = "cuda";

    /// <summary>The candidate file names for <paramref name="logicalName"/>, in the order tried. Empty for a name that is not
    /// a driver library (the caller then falls back to the runtime's default resolution).</summary>
    public static IReadOnlyList<string> Candidates(string logicalName) => logicalName switch
    {
        Cuda or LegacyCuda => OperatingSystem.IsWindows() ? ["nvcuda.dll"] : ["libcuda.so.1", "libcuda.so"],
        Nvml => OperatingSystem.IsWindows() ? ["nvml.dll"] : ["libnvidia-ml.so.1", "libnvidia-ml.so"],
        HipRuntime => ["libamdhip64.so", "libamdhip64.so.6", "libamdhip64.so.5", "amdhip64.dll", "amdhip64_6.dll"],
        HipSolver => ["libhipsolver.so", "libhipsolver.so.0", "libhipsolver.so.1", "hipsolver.dll"],
        RocSparse => ["librocsparse.so", "librocsparse.so.0", "librocsparse.so.1", "rocsparse.dll"],
        RocBlas => ["librocblas.so", "librocblas.so.0", "librocblas.so.4", "rocblas.dll"],
        RocSolver => ["librocsolver.so", "librocsolver.so.0", "librocsolver.so.1", "rocsolver.dll"],
        HipRtc => ["libhiprtc.so", "libhiprtc.so.7", "libhiprtc.so.6", "libhiprtc.so.5", "hiprtc.dll",
            "libamdhip64.so", "libamdhip64.so.6", "libamdhip64.so.5"],
        _ => [],
    };

    /// <summary>True for the AMD names, which take the default search plus <c>$ROCM_PATH/lib</c>.</summary>
    public static bool IsRocm(string logicalName) => logicalName is HipRuntime or HipSolver or RocSparse or RocBlas or RocSolver or HipRtc;

    /// <summary>
    /// The versioned shared objects in <paramref name="directory"/> whose name starts with the first Linux candidate of
    /// <paramref name="logicalName"/> plus a dot (<c>libhiprtc.so.</c> finds <c>libhiprtc.so.10</c>), in ordinal order. The
    /// last resort of <see cref="Resolve"/> for an AMD name: a ROCm release newer than the candidate list ships a soname
    /// version the list does not name. Empty for a non-AMD name, a missing directory or no match. Never throws.
    /// </summary>
    public static IReadOnlyList<string> VersionedSiblings(string logicalName, string directory)
    {
        if (!IsRocm(logicalName)) return [];
        string? stem = Candidates(logicalName).FirstOrDefault(c => c.EndsWith(".so", StringComparison.Ordinal));
        if (stem is null) return [];
        try
        {
            if (!Directory.Exists(directory)) return [];
            var found = Directory.GetFiles(directory, stem + ".*")
                .Where(p => Path.GetFileName(p).Length > stem.Length + 1 && char.IsAsciiDigit(Path.GetFileName(p)[stem.Length + 1]))
                .ToList();
            found.Sort(StringComparer.Ordinal);
            return found;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return [];
        }
    }

    /// <summary>
    /// Load <paramref name="logicalName"/> for <paramref name="requestingAssembly"/> by its family's route. Returns the handle,
    /// or <see cref="IntPtr.Zero"/> when it is not a driver library or no candidate loads (the runtime then tries its default
    /// resolution, which for these names finds nothing a stock driver installs, so the P/Invoke throws DllNotFound as before).
    /// </summary>
    public static IntPtr Resolve(string logicalName, System.Reflection.Assembly requestingAssembly)
    {
        IReadOnlyList<string> candidates = Candidates(logicalName);
        if (candidates.Count == 0) return IntPtr.Zero;
        if (IsRocm(logicalName))
        {
            string rocmDir = Environment.GetEnvironmentVariable("ROCM_PATH") ?? "/opt/rocm";
            foreach (string c in candidates)
            {
                if (NativeLibrary.TryLoad(c, out IntPtr h)) return h;
                if (NativeLibrary.TryLoad(Path.Combine(rocmDir, "lib", c), out h)) return h;
            }
            // A newer ROCm than the list knows (a soname version not named above): any versioned sibling in $ROCM_PATH/lib.
            foreach (string p in VersionedSiblings(logicalName, Path.Combine(rocmDir, "lib")))
                if (NativeLibrary.TryLoad(p, out IntPtr h)) return h;
            return IntPtr.Zero;
        }
        if (logicalName == LegacyCuda)
        {
            foreach (string c in candidates)
                if (NativeLibrary.TryLoad(c, out IntPtr h)) return h;
            return IntPtr.Zero;
        }
        foreach (string c in candidates)
            if (NativeLibrary.TryLoad(c, requestingAssembly, DllImportSearchPath.System32 | DllImportSearchPath.SafeDirectories, out IntPtr h))
                return h;
        return IntPtr.Zero;
    }
}
