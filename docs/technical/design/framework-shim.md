# The shim for older stacks: an x64 host for 32-bit callers (design)

Status: design only, nothing built. Written against GridSim 2.1.174 (dev `main` at 271c71f9). File and line references
are to that commit unless marked as the integration guide branch.

The shim lets 32-bit callers and .NET Framework applications use GridSim without loading GridSim.Core. The caller
links a small client library; every number is computed in an out-of-process x64 host, the GridSim CLI's `rpc` mode, so
results are the same bits as on any other supported route. Hashes prove it.

## Problem

GridSim.Core targets `net10.0` only. A .NET Framework 4.x application cannot reference it, and a 32-bit process can
never compute GridSim's bits:

- Retargeting Core to `netstandard2.0` or `net48` meets about 4,850 build errors and a public API change (default
  interface members on the solver seam), which is weeks of work.
- Even then, .NET Framework parses numbers without correct rounding and formats `"R"` differently, and a 32-bit .NET
  Framework process uses x87 arithmetic, which gives different bits for subnormal results, `ScaleB` and `G17`
  formatting. These were measured on each runtime (a compatibility investigation of 29 November 2026); no managed
  shim can fix the 32-bit case.

The integration guide already gives such callers four out-of-process routes: `gridsim rpc` over a pipe,
`gridsim rpc --listen`, the web host and the command line ([integration guide ch. 20](<../../integration/0020 Clients in other languages and older stacks.md>)).
Each leaves the caller to write its own process and JSON handling, and one trap is silent: the host writes numbers in
round-trip form ([ch. 17, Numbers](<../../integration/0017 The rpc protocol reference.md>)), and a .NET Framework
client that parses them with `double.Parse` or an older JSON reader can get different bits for long mantissas. The
answer is right in the host and wrong by an ulp in the caller, and nothing says so.

## Goals

- **32-bit callers** and .NET Framework callers (4.6.2 and later, x86, x64 and AnyCPU with Prefer32Bit) get GridSim
  results with the same bits as a .NET 10 caller.
- All numerics stay in the **x64 host**. The client does no arithmetic on results; it moves bytes.
- Numbers cross the boundary as their IEEE 754 bits, so no decimal parsing happens in the caller.
- Every answer carries its hash, computed in the host; the client recomputes it over the bytes it received.
- Proved, not claimed: a round-trip test and a conformance run through a .NET Framework test host, on Windows CI.

## Non-goals

- Loading GridSim.Core into .NET Framework or a 32-bit process.
- 32-bit Windows itself (no x64 host can run there). Such a machine uses a remote x64 host through the web host or
  `rpc --listen` with `--allow-non-loopback`, which is out of this design's scope.
- Making the caller's own arithmetic on the results bit-identical. Once a 32-bit caller adds two of the doubles it
  received, the sum is its own.
- Mono, Unity, Linux or macOS callers: they use the existing routes or the Python client.

## Design

### Shape

```text
 .NET Framework / 32-bit process                       x64 host (separate process)
 +-------------------------------+   JSON lines       +----------------------------------+
 | your application              |   over a pipe      | gridsim rpc --protocol 3         |
 |   GridSim.Client.Framework    | <----------------> | (the shipped win-x64 CLI binary) |
 |   (no GridSim.Core, no maths) |   or loopback TCP  | GridSim.Core, net10.0, x64       |
 +-------------------------------+                    +----------------------------------+
```

The host is the `gridsim` CLI that ships for win-x64 today, unchanged except for one new protocol level. No new
executable ships.

### Transport

The existing rpc transports, unchanged (`src/GridSim.Cli/RpcCommand.cs`; framing in integration guide ch. 17):

- **Pipe** (default): the client starts `gridsim rpc --protocol 3` as a child process and talks over its standard input
  and output. No network, no token.
- **Loopback TCP**: `gridsim rpc --listen 127.0.0.1:0 --protocol 3`, for a caller that cannot own a child process (a
  service). The client reads the port and the token file from the host's first line, as the Python client does.

A 32-bit process on 64-bit Windows starts an x64 child process without any special step; the host's architecture is
the binary's, not the caller's.

### The contract: protocol level 3

Level 1 is frozen and level 2 adds the object model (ch. 17, Versions). Level 3 is level 2 plus two things, so neither
earlier level changes by a byte:

1. **Numbers as bits on request.** A request may carry `"numbers": "bits"`. Each array of doubles in the answer is then
   also given as `<name>_bits`: the little-endian IEEE 754 bytes, base64. Each single double gets a 16-hex-digit member
   `<name>_bits`. The decimal members stay, so a log stays readable; the client uses the bits.
2. **Hashes computed in the host.** A `solve` answer carries `result_sha256`, the result hash over the IEEE bits in the
   order `StateHash` uses (`samples/AspNetCore/src/GridSimSample/StateHash.cs` on the integration guide branch). A
   `run-verb` answer carries the result document as the exact bytes the host wrote, base64, and `document_sha256` over
   those bytes. `hello` adds `"process": "x64"`, read from the host's own process.

### The client library: `GridSim.Client.Framework`

- Targets `net462` and `netstandard2.0`; AnyCPU; no dependency on GridSim.Core. JSON handling is the
  `System.Text.Json` package, and it never reads a result number as a double: the doubles come from the bits.
- Decoding is `BitConverter.ToInt64` then `BitConverter.Int64BitsToDouble`: reinterpretation, no arithmetic, so the
  value is exact on x87 as well. The raw bytes are kept beside each array, and every hash the client computes is over
  those bytes, never over doubles that passed through x87 registers. (Loading and storing a double through x87 keeps
  its value, but quiets a signalling NaN; hashing the bytes keeps that out of the proof.)
- Surface (sketch):

```csharp
using (var host = GridSimHost.Start(@"C:\Program Files\GridSim\gridsim.exe"))  // pipe, protocol 3
{
    HostInfo hello = host.Hello();               // tool, build_status, protocol, process ("x64")
    CaseHandle h = host.Load("case9");           // or a path; returns case_sha256 from the host
    SolveResult r = host.Solve(h);               // double[] VmPu, VaDeg, ...; byte[] raw columns
    bool same = r.ResultSha256 == r.ComputeHashOverReceivedBytes();
    ResultDocument d = host.RunVerb("nminus1", "case14");   // byte[] Utf8 exactly as written; DocumentSha256
}
```

- Errors become `GridSimException` with the rpc `kind`, `message` and `exitCode`; a failed study is a result with
  `ExitCode == 3`, not an exception (ch. 17: an error means there is no answer).
- The client checks `protocol` and `process` in `hello` and refuses a host that is not level 3 or not x64. It reports
  the host's `build_status` and stamps it into its own evidence object, so a caller cannot lose the build tag.
- A host path the client did not start (TCP) is the caller's to trust; with a pipe the client can check the host
  binary's SHA-256 against a `SHA256SUMS.txt` it is given.

### Packaging

| Piece | How it ships |
|---|---|
| x64 host | The existing `gridsim-<version>-win-x64.zip` release file. Nothing new on the Release page. |
| Client library | A NuGet package `GridSim.Client.Framework`, packed, signed and attested like `GridSim.Core` in `.github/workflows/publish.yml:235-240`, and pushed only when package publishing is switched on (it is off). Until then, the source in the repository and a zip on request. |
| Licence | The host is GridSim and runs under the free default tier with no licence file; the client is a protocol library. |

### Bit identity, and how it is proved

The claim is narrow: every number the caller receives has the bits the x64 host computed, and the host computes
exactly what a .NET 10 caller in process computes. The second half is GridSim's existing guarantee, proved by the
release CI matrix. The first half is proved by the tests below.

**Test projects (Windows only):**

| Project | Target | Built as | What it checks |
|---|---|---|---|
| `tests/GridSim.Client.Framework.Tests` | `net48` (and `net462`) | x86, x64, AnyCPU Prefer32Bit: three test runs | Codec, round trip and conformance, below |
| `tests/GridSim.Tests` (existing) | `net10.0` | x64 | Level 3 in the host: the bits members equal the decimal members to the bit; levels 1 and 2 unchanged byte for byte (new tests, none changed) |

**The round-trip test.**

1. Codec: 100,000 seeded doubles plus the awkward ones (both zeros, the smallest subnormal, the largest double, both
   infinities, quiet NaNs with payloads), encoded by the host's encoder (fixture written by the net10 tests), decoded and
   re-encoded by the client in each of the three process kinds: the bytes must be identical.
2. Through the host: `load` and `solve` on case9, case14, case118 and case300, with `"numbers": "bits"`. The client's
   hash over the received bytes must equal the host's `result_sha256` and the pinned result hashes the C# sample and the
   Python client already assert (`GoldenHashes`, `samples/AspNetCore/tests/GridSimSample.Tests/InProcessTests.cs:298`;
   `samples/AspNetCore/clients/python/test_gridsim_socket.py:18`, both on the integration guide branch). One hash,
   four routes: in process, Python over a socket, .NET Framework 64-bit, .NET Framework 32-bit.

**The conformance run.** Through the .NET Framework test host, run the release corpus (the same list the withdrawal
record uses, [withdrawal-record.md](withdrawal-record.md)) with `run-verb`, and run the same list directly with the
x64 CLI's `--json`. For every run, the `document_sha256` the client checked must equal the SHA-256 of the file the
direct run wrote, and `gridsim result-diff` on the pair must exit 0 with "byte-identical". (This is a conformance run of
the shim; the physical-law sweep `gridsim conformance` can be one of the runs in it, and is a different thing.)

**CI legs.** A new workflow, `framework-shim.yml`, on `windows-latest`: build the win-x64 CLI from the same commit,
build the client and its tests, then three legs (x86, x64, AnyCPU Prefer32Bit) each running the round-trip test and
the conformance run. `ci.yml`'s jobs are pinned by tests, so the legs live in their own workflow, as the sample's build
does. Whether the release waits for it is an owner decision (below).

## Alternatives considered

- **Retarget Core to `netstandard2.0` / `net48`.** Weeks of work, a different public API downlevel, a GridSim-owned
  parser and formatter, and still never bit-identical in a 32-bit process. Rejected.
- **A slim deterministic Core for .NET Framework** (model, power flow, FDLIBM only). Cheaper than all of Core, still
  64-bit only, and a second numerics code base to keep bit-identical. Rejected while no user asks for in-process use.
- **COM server or a COM surrogate.** Windows registration, admin rights for install, and a second wire contract to
  keep. Rejected.
- **A native x64 DLL (NativeAOT, C ABI).** A 32-bit process cannot load a 64-bit DLL. Rejected.
- **Decimal numbers plus a correctly rounded parser in the client.** Works, but ports a parser into the client and
  still crosses the boundary twice through text. Bits are simpler and need no proof beyond the codec test.
- **gRPC or named pipes.** A new protocol and dependencies for no gain over the rpc contract that already has a
  reference, tests and a Python client.
- **Leave it to ch. 20.** The routes work, but the number-parsing trap is silent, and nothing proves the bits.

## Open questions for the owner

1. Is there a real .NET Framework or 32-bit user? The shim is worth building only for one.
2. Lowest .NET Framework version: 4.6.2 (proposed) or 4.8 only?
3. Ship the client as a NuGet package (publishing is off and is your decision), or as source only?
4. Does the release wait for the `framework-shim` workflow, or does it run on the private probe only?
5. Level 3 as a new protocol level (proposed), or the two additions as optional members of level 2?

## Build plan

| Step | Size | Depends on |
|---|---|---|
| 1. Host: protocol level 3 (`numbers: bits`, `result_sha256`, `document_sha256`, `process`), tests in `GridSim.Tests`, ch. 17 section, CHANGELOG | 2-3 days | - |
| 2. Client library, codec, errors, evidence object | 3 days | 1 |
| 3. Round-trip tests, three process kinds, fixture from the net10 tests | 1-2 days | 2 |
| 4. Conformance runner over the release corpus | 1-2 days | 2, withdrawal record step 1 |
| 5. `framework-shim.yml` on `windows-latest`, three legs | 1 day | 3, 4 |
| 6. Docs: integration guide ch. 20 section "32-bit callers: the x64 host", packaging notes | 1 day | 2 |

In total about 10-12 days.
