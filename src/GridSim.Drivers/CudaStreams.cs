using System.Globalization;
using System.Runtime.InteropServices;

namespace GridSim.Drivers;

/// <summary>
/// experiment/accel-tier: CUDA streams with a scheduling priority, from the stock driver (cuStreamCreateWithPriority). The
/// bulk tier runs on the LOWEST priority, so when other GridSim work shares the device (the dense and sparse GPU solvers),
/// the device's scheduler serves that work first; and the stream is non-blocking, so it never synchronises with the
/// legacy default stream. A caller (GridSim.Gpu) hands the returned handle to ILGPU (CudaAccelerator.CreateStream(IntPtr,
/// bool)), which then owns and destroys it.
/// </summary>
public static class CudaStreams
{
    private const uint NonBlocking = 1;   // CU_STREAM_NON_BLOCKING

    /// <summary>
    /// Create a non-blocking stream at the lowest priority of the CURRENT context (bind the accelerator on this thread first).
    /// Returns the handle, or <see cref="IntPtr.Zero"/> with the reason in <paramref name="note"/> (a missing library or an
    /// old driver; the caller then uses its default stream). Never throws for a driver condition.
    /// </summary>
    public static IntPtr TryCreateLowestPriority(out string note)
    {
        DriverLibraries.EnsureRegistered();
        try
        {
            int rc = Native.cuCtxGetStreamPriorityRange(out int least, out int greatest);
            if (rc != 0) { note = string.Create(CultureInfo.InvariantCulture, $"cuCtxGetStreamPriorityRange returned {rc}"); return IntPtr.Zero; }
            rc = Native.cuStreamCreateWithPriority(out IntPtr stream, NonBlocking, least);
            if (rc != 0) { note = string.Create(CultureInfo.InvariantCulture, $"cuStreamCreateWithPriority returned {rc}"); return IntPtr.Zero; }
            note = string.Create(CultureInfo.InvariantCulture, $"non-blocking stream at priority {least} (device range {least} lowest .. {greatest} highest)");
            return stream;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            note = $"stream priorities unavailable: {ex.Message}";
            return IntPtr.Zero;
        }
    }

    private static class Native
    {
        [DllImport(DriverLibraries.Cuda)] internal static extern int cuCtxGetStreamPriorityRange(out int leastPriority, out int greatestPriority);
        [DllImport(DriverLibraries.Cuda)] internal static extern int cuStreamCreateWithPriority(out IntPtr stream, uint flags, int priority);
    }
}
