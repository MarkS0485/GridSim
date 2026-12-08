# 25. The GPU assembly

`GridSim.Gpu` puts GridSim's linear algebra on a graphics card: dense and sparse LU and batched solves on CUDA, OpenCL
and ROCm devices, behind the same `ILinearSolver` seam the CPU solvers use. This chapter says what it adds, how a host
references it, and how its results relate to the CPU determinism contract.

## What it adds

| Type | What it is |
|---|---|
| `GpuDenseLinearSolver` | Dense LU on a CUDA or OpenCL device (ILGPU) |
| `GpuSparseLinearSolver` | Sparse solve on a CUDA or OpenCL device |
| `GpuBatchedDenseSolver` | Many small dense systems at once, for contingency batches |
| `RocmDenseLinearSolver`, `RocmSparseLinearSolver` | The same on AMD ROCm |

Pass one to an engine to move its factorisation to the device: `new SteadyStateSolver(new GpuDenseLinearSolver(AcceleratorType.Cuda))`
puts the Newton step's dense LU on CUDA; the Newton iteration, the mismatch and every other step stay on the CPU.

## Referencing it

`GridSim.Gpu` targets `net10.0`, references `GridSim.Core`, and brings two packages with it: `ILGPU` and
`ILGPU.Algorithms` (1.5.3). Reference it only when the host will run a GPU solve; GridSim.Core alone carries no GPU code
and no package. It is not published as a package: reference `src/GridSim.Gpu/GridSim.Gpu.csproj`.

## Results and the CPU contract

A GPU solve is **deterministic** (the same build on the same device repeats its bits) but **not bit-identical** to the
CPU: it uses natural-order dense elimination, a Jacobi-preconditioned BiCGSTAB at `1e-10` for the sparse solve, its own
reduction order, and a device that fuses multiply-add. The measured envelope on an RTX A4000 over 27 MATPOWER cases is
1.45e-12 pu in voltage magnitude and 5.2e-11 degrees in angle at most
([technical ch. 4](<../technical/0004 Sparse and GPU numerics.md>), "GPU accuracy"). A backend that gives up falls back to
the exact CPU LU, bit for bit.

For a host this means:

- **Keep GPU answers apart.** A result hash from a GPU solve will not match the CPU's. Record in the evidence block that
  the solve ran on a device, and which.
- **The CPU is the reference.** Pin golden hashes on the CPU path; check a GPU path against the CPU within the envelope,
  not by hash.
- **Measure first.** On large servers the first GPU call is dominated by kernel compilation, not the solve; per-solve
  timings are in [user manual ch. 28](<../manual/0028 Benchmarking and GPU.md>).

## See also

- [Technical ch. 4, Sparse and GPU numerics](<../technical/0004 Sparse and GPU numerics.md>)
- [User manual ch. 28, Benchmarking and GPU](<../manual/0028 Benchmarking and GPU.md>)
