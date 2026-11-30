# 24. Extending the core

GridSim is built to be extended: new engines, linear solvers, importers, protections and dynamic models plug into seams
the core defines ([user manual ch. 29](<../manual/0029 Extending GridSim.md>)). An extension keeps GridSim's main
property, the same bits on every machine, only if its own numerics follow the same rules. This chapter states them for an
integrator who adds numerics, and covers the two ways to add a dynamic model without touching the core: a declarative
user model and a .NET plug-in, each pinned by hash.

## The rules for deterministic numerics

1. **Elementary functions from `DetMath`.** `GridSim.Core.Numerics.DetMath` provides `Sin`, `Cos`, `Exp`, `Log`, `Pow`,
   `Atan2` and the rest as a port of FDLIBM 5.3, accurate to under one ulp and identical on every platform. `System.Math`'s
   transcendental functions call the platform's C library and differ between operating systems; do not use them on a
   numerical path. `Math.Sqrt`, `Math.Abs` and the basic operators are IEEE-exact and safe.
2. **No fused multiply-add.** Never call `Math.FusedMultiplyAdd` or a vector `FusedMultiplyAdd`: a fused result is rounded
   once and a separate multiply and add twice, so a CPU tier that fuses gives other bits.
3. **One reduction order.** Sum in a fixed order (index order, or a stable sort key). Never sum with a horizontal vector
   reduction or in completion order of parallel work.
4. **Fixed slots for parallel results.** One engine per worker, results written by index (chapter 8), ranked lists sorted
   with a stable sort on a pure score.
5. **Invariant culture.** Parse and format numbers with `CultureInfo.InvariantCulture`; write doubles with `"R"` when
   they must be text.
6. **Prove it with bits.** Compare with `BitConverter.DoubleToInt64Bits`, not a tolerance, and run the tests in the three
   tier modes (chapter 14).

GridSim enforces rules 1 to 3 on its own code with `DeterministicMathGuardTests`, which reads the compiled IL of the
numerical methods and fails the test run on any call to a fused multiply-add, a horizontal vector reduction or a
platform `Math` transcendental. An integrator who adds numerical code can run the same kind of IL scan over their own
assembly; the test's source (`tests/GridSim.Tests/DeterministicMathGuardTests.cs`) shows how.

## Declarative user models

A dynamic model can be a JSON document (`gridsim-model/1`) instead of code: its equations, parameters and limits as data,
run by GridSim's own integrator. The shipped library (TGOV1 and the other standard models) is built this way. A study
names a document by path and pins it by SHA-256 in its model assignments; a document whose hash does not match is refused,
naming the pin. The result's provenance records the document's hash, so a re-run uses the very model that produced the
answer ([user manual ch. 19, dynamics-study](<../manual/0019 CLI reference.md#dynamics-study>)).

## .NET plug-ins

A model that needs code is a .NET assembly against GridSim's plug-in contract, named in a `gridsim-plugins/1`
configuration with its SHA-256. GridSim refuses an assembly whose hash differs, reports a model bound to a plug-in as
`SUPPORTED (PLUGIN, sha256:<assembly hash>, OUTSIDE THE VERIFIED CONTRACT)`, and records the configuration's hash, the
contract version and each model's assembly and hash in the result's provenance. Plug-ins are never loaded over
`gridsim rpc --listen`, and a breaking-change re-run never loads code.

Two consequences for a host: a plug-in's numbers are only as deterministic as the plug-in's own code (the rules above
apply to it), and the label `OUTSIDE THE VERIFIED CONTRACT` travels with every result that used one, so a client can see
it.

## Limits

- GridSim's IL guard runs on GridSim's assemblies. An extension's own determinism is the extension's to prove.

## See also

- [User manual ch. 29, Extending GridSim](<../manual/0029 Extending GridSim.md>)
- [Technical ch. 38, Deterministic mathematics](<../technical/0038 Deterministic mathematics.md>)
- [Technical ch. 24, Standard dynamic-model library](<../technical/0024 Standard dynamic-model library.md>)
- [Deterministic maths overview](../developer/deterministic-maths.md)
