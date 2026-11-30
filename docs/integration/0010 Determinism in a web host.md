# 10. Determinism in a web host

A GridSim service gives the same answer from every server it runs on: the same bits from a laptop, a cloud VM with
AVX-512, an Arm64 container and an old server with no AVX at all. This chapter says what that rests on, what a host must
keep true, how CPU tiers behave in containers and clouds, and how to verify it with result hashes.

## What the contract covers

For one build of GridSim on .NET 10, the same case and options give bit-identical results across runs, threads, worker
counts, CPU instruction-set tiers, operating systems, x64 and Arm64, and the dense and sparse Newton engines (chapter 3,
and [technical ch. 46](<../technical/0046 Determinism - specification and evidence.md>) for the mechanisms and the tests
that pin each axis). Bit-identical means equal IEEE 754 doubles compared with `==` on their bits, not within a tolerance.

What holds it:

- **One defined reduction order.** Every sum is taken in one order that every tier reproduces: four partial sums then the
  tail in the SIMD dot product, insertion order in sparse rows.
- **No fused multiply-add.** A fused multiply-add rounds once where a separate multiply and add round twice, so a CPU
  that fuses would give other bits. No numerical path fuses; `DeterministicMathGuardTests` reads the compiled IL of the
  numerical methods and fails the test run if one calls a fused multiply-add, a horizontal vector reduction or a
  platform `Math` transcendental.
- **Its own elementary functions.** `DetMath` (a port of FDLIBM 5.3) supplies sine, cosine, exponential, logarithm and the
  rest, so the result does not depend on the C library of the operating system.
- **Fixed slots for parallel results.** One solver per worker, each result written into its slot by index, ranked lists
  sorted by a stable sort on a pure score.

## What the host must keep true

- **Pass the same options.** Determinism is per input and options. The sample builds options in one function
  (`PowerFlowService.OptionsFor`) for every route and for the out-of-process path, and records them in the evidence block.
- **Keep the numbers whole.** Serialise in round-trip form (chapter 7). A result rounded to six places has no hash
  that anyone can reproduce.
- **Pin the build.** Two servers give the same bits when they run the same GridSim build on .NET 10. The evidence block
  records `Version`, `Commit` and `BuildHash`; a fleet that mixes builds mixes answers. The SDK is pinned exactly in
  `global.json` and the lock files fix every package, so two builds of one commit with the one SDK are the same build.
- **Do not fuse in your own numerics.** Code the host adds around GridSim's numbers (a post-processing sum, a derived
  index) follows the same rules if its output is part of the answer: chapter 24.
- **Leave the wall clock out.** A field that records elapsed time differs between two identical runs. Keep timings out
  of anything you hash.

## CPU tiers in containers and clouds

`SimdCapabilities.Tier` selects `Avx512`, `Avx256`, `Sse128` or `Scalar` kernels once per process, from the instruction
sets the runtime reports. Every tier gives the same bits; the tier changes speed only. In a container the tier is the
host CPU's, because a container does not hide instruction sets. A fleet spread over instance types with and without
AVX-512 therefore runs different tiers and returns the same answers.

The runtime settings that change the tier are environment variables of the process:

| Variable | Effect | Bits |
|---|---|---|
| none | The highest tier the CPU supports (`Avx256` on the benchmark machine) | Reference |
| `DOTNET_EnableAVX2=0` | AVX2 off; on .NET 10 this also turns FMA off: `Sse128` | Same |
| `DOTNET_EnableHWIntrinsic=0` | Every hardware intrinsic off: `Scalar` | Same |
| `DOTNET_PreferredVectorBitWidth=512` | AVX-512 kernels where the CPU has them | Same |

The GridSim CI runs the whole test suite in each of these modes against the same recorded values, and the sample's 32
tests pass with the same pinned hashes in the first three (chapter 14). The evidence block records the tier, so an
answer says which kernels produced it, and its hash says the kernels did not matter.

## Verifying with result hashes

A result hash is a SHA-256 over the IEEE 754 bits of the solved state in a fixed order. The sample's `StateHash` hashes
exactly the fields `gridsim rpc solve` returns, so the in-process path, the socket path and the Python client hash alike:

```csharp
public static string Of(bool converged, int iterations, double maxMismatchPu, double lossMw, double lossMvar,
    IReadOnlyList<int> busIds, IReadOnlyList<double> vmPu, IReadOnlyList<double> vaDeg,
    IReadOnlyList<double> pInjMw, IReadOnlyList<double> qInjMvar)
{
    using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    byte[] eight = new byte[8];
    void Long(long v) { BinaryPrimitives.WriteInt64LittleEndian(eight, v); sha.AppendData(eight); }
    void Double(double d) => Long(BitConverter.DoubleToInt64Bits(d));

    Long(converged ? 1 : 0);
    Long(iterations);
    Double(maxMismatchPu);
    Double(lossMw);
    Double(lossMvar);
    Long(busIds.Count);
    foreach (int id in busIds) Long(id);
    foreach (IReadOnlyList<double> column in new[] { vmPu, vaDeg, pInjMw, qInjMvar })
        foreach (double d in column) Double(d);
    return Convert.ToHexStringLower(sha.GetHashAndReset());
```

Three uses:

- **Pin it in a test** (chapter 14): the four pinned hashes fail the build if any bit of those solved states moves.
- **Check a server before it serves.** The sample's health check solves case9 and compares the hash with the one it
  measured at start-up; a mismatch reports Unhealthy, so a load balancer takes the server out. Compare against a pinned
  constant instead and a server whose build or runtime differs from the fleet's is caught on its first probe.
- **Record it per request** (chapter 11), and a stored answer can be checked against a re-run at any time.

## Exceptions

The contract's stated exceptions are in [technical ch. 46](<../technical/0046 Determinism - specification and evidence.md>),
"Exceptions", and on the validation page: the GPU solvers (chapter 25), the `cycle` verb's time-budgeted job set, parallel
loss allocation (agrees to 1e-6 MW), and other .NET major versions.

## See also

- [Chapter 11, Provenance and reproducing a result](<0011 Provenance and reproducing a result.md>)
- [User manual ch. 36, Determinism and reproducibility](<../manual/0036 Determinism and reproducibility.md>)
- [Technical ch. 38, Deterministic mathematics](<../technical/0038 Deterministic mathematics.md>)
- [Understanding GridSim determinism](<../Understanding GridSim determinism.md>)
