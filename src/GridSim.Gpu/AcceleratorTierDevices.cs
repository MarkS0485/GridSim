using GridSim.Core.Abstractions;
using GridSim.Core.Analysis.Contingency;
using GridSim.Core.Model;
using GridSim.Core.PowerFlow;
using GridSim.Core.Scheduling;
using ILGPU.Runtime;

namespace GridSim.Gpu;

/// <summary>
/// experiment/accel-tier: turns a host's "--accel cuda" (or a config value) into Core's <see cref="AcceleratorTierOptions"/>
/// with the matching device backend, so the hosts (CLI, a future web opt-in) never touch ILGPU types themselves.
/// </summary>
public static class AcceleratorTierDevices
{
    /// <summary>
    /// Plan phase 5: the largest Newton system (rows) the lane sends to the device's batched DENSE LU. The bound is taken
    /// as 2 x buses (the Jacobian is at most that), so 1,024 means networks up to 512 buses. A dense system costs n^2 x 8
    /// bytes per lane (8 MiB at 1,024; 512 MiB for 64 lanes), and dense LU's n^3 work beats sparse LU only while n is
    /// small. Larger networks are verified by the Low-tier CPU job until a batched SPARSE device solver exists.
    /// </summary>
    public const int MaxDenseVerifyRows = 1024;

    /// <summary>The device verifier for a model, or null when the model is too large for the dense batched LU.</summary>
    public static Func<GridModel, IBatchedSparseLinearSolver?> DenseVerifier(AcceleratorType type) =>
        m => 2L * m.BusCount <= MaxDenseVerifyRows ? new DenseBatchSparseAdapter(new GpuBatchedDenseSolver(type)) : null;

    /// <summary>The ROCm device verifier for a model: rocSOLVER's batched dense LU (<see cref="RocmBatchedDenseSolver"/>)
    /// behind the sparse seam, or null when the model is too large for the dense batched LU (as <see cref="DenseVerifier"/>).</summary>
    public static Func<GridModel, IBatchedSparseLinearSolver?> RocmDenseVerifier() =>
        m => 2L * m.BusCount <= MaxDenseVerifyRows ? new DenseBatchSparseAdapter(new RocmBatchedDenseSolver()) : null;

    /// <summary>The kinds a host may ask for.</summary>
    public static IReadOnlyList<string> Kinds { get; } = ["auto", "cuda", "rocm", "opencl", "cpu"];

    /// <summary>
    /// Options for <paramref name="kind"/> ("cuda", "rocm", "opencl", "cpu", or "auto" = CUDA, else ROCm, else OpenCL, else
    /// the CPU reference) on top of <paramref name="template"/> (mode, chunk rows...). Null with the reason in
    /// <paramref name="note"/> when an explicitly named device is not present or the kind is unknown; "auto" never fails.
    /// ROCm is the native AMD route (the hipRTC kernel of <see cref="RocmPairScreenBackend"/>, no OpenCL), so on an AMD box
    /// that has both it is taken before OpenCL.
    /// </summary>
    public static AcceleratorTierOptions? TryFor(string kind, AcceleratorTierOptions template, out string note)
    {
        ArgumentNullException.ThrowIfNull(kind);
        ArgumentNullException.ThrowIfNull(template);
        switch (kind.Trim().ToLowerInvariant())
        {
            case "cpu":
                note = "CPU reference on the lane thread";
                return template with { BackendFactory = null, BackendLabel = "cpu" };
            case "cuda":
                return Device(AcceleratorType.Cuda, "cuda", template, out note);
            case "rocm":
                return Rocm(template, out note);
            case "opencl":
                return Device(AcceleratorType.OpenCL, "opencl", template, out note);
            case "auto":
                if (Device(AcceleratorType.Cuda, "cuda", template, out note) is { } c) return c;
                if (Rocm(template, out note) is { } r) return r;
                if (Device(AcceleratorType.OpenCL, "opencl", template, out note) is { } o) return o;
                note = "no CUDA, ROCm or OpenCL device; CPU reference on the lane thread";
                return template with { BackendFactory = null, BackendLabel = "cpu" };
            default:
                note = $"unknown accelerator '{kind}' (expected one of {string.Join(", ", Kinds)})";
                return null;
        }
    }

    private static AcceleratorTierOptions? Rocm(AcceleratorTierOptions template, out string note)
    {
        // Compiles the hipRTC kernel now (once per process), so a kernel that will not build is reported here, at opt-in,
        // not on the lane later.
        using RocmPairScreenBackend? probe = RocmPairScreenBackend.TryCreate(out string why);
        if (probe is null)
        {
            note = $"no usable rocm device ({why})";
            return null;
        }
        note = why;
        IPairScreenBackend Make() => RocmPairScreenBackend.TryCreate()
            ?? throw new InvalidOperationException("The rocm accelerator is no longer available.");
        return template with
        {
            BackendFactory = Make,
            BackendLabel = "rocm",
            VerifyBatchFactory = template.VerifyBatchFactory ?? RocmDenseVerifier(),
        };
    }

    private static AcceleratorTierOptions? Device(AcceleratorType type, string label, AcceleratorTierOptions template, out string note)
    {
        if (!GpuContext.IsAvailableFor(type))
        {
            note = $"no {label} device ({GpuContext.DescriptionFor(type)})";
            return null;
        }
        note = GpuContext.DescriptionFor(type);
        // Each run makes its own backend (its own low-priority stream and frame) on the shared accelerator, and disposes it.
        IPairScreenBackend Make() => GpuPairScreenBackend.TryCreate(type)
            ?? throw new InvalidOperationException($"The {label} accelerator is no longer available.");
        // The verifier is offered only when the host did not choose one itself.
        return template with
        {
            BackendFactory = Make,
            BackendLabel = label,
            VerifyBatchFactory = template.VerifyBatchFactory ?? DenseVerifier(type),
        };
    }
}
