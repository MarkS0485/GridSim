# 3. Runtimes, packages and licences

This chapter answers the three questions an integrator asks before writing code: which runtimes GridSim.Core runs on and
what is bit-identical on each, how to get the library into a build, and which licence covers embedding it.

## Runtimes

GridSim.Core targets one framework, `net10.0`, and the repository pins one SDK, 10.0.405, in `global.json` with
`rollForward: disable`. The sample, its tests and its benchmark target `net10.0` for the same reason: they reference Core,
and Core is built and tested on .NET 10 alone.

| Runtime | Status |
|---|---|
| .NET 10 (`net10.0`) | Supported. Every test leg and every release build runs on it. |
| .NET 11 | Not supported. Its runtime changes the x64 instruction-set baseline, and GridSim's determinism pins are re-proved before any new major runtime is trusted. |
| .NET 9 | Not a supported target. |
| .NET 8 | Not supported. .NET 9 changed the algorithm of `Complex.Magnitude` and `Complex.Sqrt`, so a .NET 8 build gives different bits on the branch loadings that use them. |
| .NET Framework 4.x, .NET Standard 2.0 and 2.1 | Not supported. Core uses .NET 10 language and library features throughout. Chapter 20 shows how a .NET Framework application drives GridSim out of process instead. |

### What is bit-identical, and where

For one build of GridSim on .NET 10, the same input and options give bit-identical results, compared with exact
equality ([technical ch. 46](<../technical/0046 Determinism - specification and evidence.md>)). The axes:

| Axis | Bit-identical | How it is checked |
|---|---|---|
| Run to run, thread schedule, worker count | Yes | `SolverPropertyTests`, `ContingencyParallelBitIdentityTests` at 1, 2 and 4 workers |
| CPU instruction-set tier (AVX-512, AVX2, SSE, scalar) | Yes | The CI legs `normal`, `avx2-off`, `hwintrinsic-off`, `avx512`, `avx256` against the same recorded pins |
| Operating system (Windows, Linux, macOS) | Yes | The CI matrix; elementary functions come from `DetMath`, not the C library |
| Architecture (x64, Arm64) | Yes | macOS on Apple silicon, Linux Arm64 and Windows Arm64 run the `normal` and `hwintrinsic-off` legs against the same pins |
| Dense vs sparse Newton-Raphson | Yes | `DenseSparseParityTests` |
| Machine culture | Yes | Every format site passes the invariant culture; `Regression1101WebTests.B193_*` run the web host under `de-DE` |
| Containers | Yes | A container is the operating system and CPU underneath it; the tier is chosen from the CPU the container sees (chapter 10) |
| 32-bit processes | Not supported | GridSim runs on 64-bit operating systems only |
| GPU solvers | Deterministic per device, not bit-identical to the CPU | Chapter 25 |

The sample adds its own check of these axes: its 32 tests pass with the same pinned result hashes in the normal mode, with
`DOTNET_EnableAVX2=0` and with `DOTNET_EnableHWIntrinsic=0` (chapter 14).

## Getting the library

| Route | Today | How |
|---|---|---|
| Project reference to the source | Available | What the sample does. Clone the repository at a release tag and reference `src/GridSim.Core/GridSim.Core.csproj`. |
| A NuGet package you pack | Available | `dotnet pack src/GridSim.Core/GridSim.Core.csproj -c Release -o <folder>`, then add `<folder>` as a package source. The package carries the assembly, its XML documentation, `LICENSE.md` and `THIRD-PARTY-NOTICES.md`, and asks for licence acceptance. |
| A published NuGet package | Not published | The release workflow packs, signs and attests `GridSim.Core.<version>.nupkg` on every release and keeps it as the workflow artefact `package-core`; pushing it to a feed is switched off. |
| A binary reference to `GridSim.Core.dll` | Available | Build Core from a tagged source and reference the DLL with a `<Reference Include="GridSim.Core"><HintPath>...</HintPath></Reference>`. Keep the `.xml` beside it for IntelliSense. |
| The release archives | Programs, not a library | The archives on the Releases page carry the `gridsim` CLI and the apps. Use them for the out-of-process path (Part V). |

A project reference is the route to prefer: the assembly is built with the repository's own rules (warnings as errors,
locked restore, the pinned SDK) and carries the commit it was built from in its `InformationalVersion`, which every
evidence block reports.

### Verifying a download

Every file on a GitHub Release, and the `SHA256SUMS.txt` that lists them, carries a signed build-provenance attestation
(Sigstore) from the workflow run that built it:

```text
gh attestation verify gridsim-<version>-linux-x64.tar.gz -R MarkS0485/GridSim
sha256sum -c --ignore-missing SHA256SUMS.txt
```

A package from the `package-core` artefact is attested the same way (`gh attestation verify GridSim.Core.<version>.nupkg
-R MarkS0485/GridSim`) and is signed with the project's code-signing certificate when the release holds one
([technical ch. 35](<../technical/0035 Deployment and security.md>)).

### What the host sees: the build status

`GridSim.Core.Diagnostics.SupplyChain.BuildStatus.Current` is `RELEASE` only for an assembly the release workflow built
from a clean tree with its SBOM hash injected; every other build reads `UNSUPPORTED BUILD`. A project-reference build of
your own is therefore `UNSUPPORTED BUILD`: it is your build, and the label says so. `BuildProvenance.Current` gives the
details (`Version`, `Commit`, `Toolchain`, `SbomSha256`, `BuildHash`, `IsReleaseBuild`, `NotReleaseReason`). The sample
reports them in every evidence block and on `GET /api/about`:

```json
{
  "build": {
    "version": "2.1.174",
    "commit": "ffe9f8a2",
    "buildHash": "99EA5272E59B0AF9EF6F26F11D0E643F5C679D8218DA6177093E193D8824A245",
    "buildStatus": "UNSUPPORTED BUILD",
    "simdTier": "Avx256"
  },
  "licence": "Personal | unregistered | 1,500 buses | no expiry"
}
```

## Licences

GridSim is source-available, proprietary software under the GridSim and GDA Licence (`LICENSE.md`, licence version 1.0).
Licensing is measured on buses only, per network model:

| Tier | Embedding GridSim.Core in your application or service | Bus limit |
|---|---|---|
| Free, shown as Personal (the default, no key needed) | Permitted for personal, academic and commercial use, hosted use included, within the limit; results attributed to GridSim | 1,500 |
| Academic | Research and teaching; a larger limit granted here does not cover commercial consultancy | 1,500, larger on request |
| Commercial Code Licence | The tier that grants the right to "use, modify and incorporate the Software into your own products and services and to distribute it in compiled form as part of them" (section 5), for every release of the major version the licence names | None |
| Commercial Deployment Licence | A supported, turnkey deployment on approved hardware, by signed agreement | None |
| Network Operator | A site-wide licence for a TSO, ESO or DNO, at the licensor's discretion | None |

**Do I need a licence to embed GridSim.Core?** No licence file is needed to start. With none installed, GridSim runs at
the free tier, and `LICENSE.md` permits embedding GridSim.Core in your own applications and services at that tier,
commercial and hosted use included, on one condition: results, reports and other outputs produced with it must be attributed to GridSim. It covers every built-in and bundled network at any size, and your own networks up to 1,500
buses each. Nothing else is limited. No feature is switched off, nothing expires, nothing asks you to register, and no
program contacts a licence server. A licence file matters when you load your own network of more than 1,500 buses, which
the gate refuses with a message that says so, or when you want the Commercial Code, Deployment or Network Operator
terms. Licences are free at present; ask at the address in `LICENSE.md`
([user manual ch. 4](<../manual/0004 Licensing and activation.md>)). A product that incorporates GridSim under the
Commercial Code Licence states in its documentation that it does (section 8).

The bundled networks (the embedded IEEE and CIGRE cases among them) never count towards a bus limit. GridSim.Core does not
refuse a large case by itself: your host calls `LicenceGate.Enforce`, exactly as the CLI and the web host do (chapter 13).
The code does not stop a host that never calls it, but the 1,500-bus limit is still the term of the licence.

## Limits

- One target framework, `net10.0`, and one SDK. A host on another runtime uses the out-of-process path.
- No GridSim.Core package is published to a feed: pack it from source or use a project reference.

## See also

- [Chapter 10, Determinism in a web host](<0010 Determinism in a web host.md>)
- [Chapter 13, Security](<0013 Security.md>)
- [Technical ch. 22, Licensing - key format and trust model](<../technical/0022 Licensing - key format and trust model.md>)
- [Technical ch. 46, Determinism - specification and evidence](<../technical/0046 Determinism - specification and evidence.md>)
