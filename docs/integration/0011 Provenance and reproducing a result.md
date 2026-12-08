# 11. Provenance and reproducing a result

Every GridSim answer can say which code produced it, from which input, and prove later that it is still the answer. This
chapter shows how a host captures that per request (the build, the case hash, the result hash, the evidence block and a
hash-chained log entry), stores it, and re-runs a request to check it to the bit.

## The pieces

| Piece | Source | What it pins |
|---|---|---|
| Build tag | `BuildInfo.Version`, `BuildInfo.Commit` | The release and the source commit |
| Build hash | `BuildProvenance.Current.BuildHash` | Version, commit, SDK and SBOM hash together: the same for the same build on any machine |
| Build status | `BuildStatus.Current` | `RELEASE` or `UNSUPPORTED BUILD` |
| CPU tier | `SimdCapabilities.Tier` | Which kernels ran (the bits do not depend on it) |
| Case hash | The host: SHA-256 of the file's bytes, or of `built-in:<name>:<InformationalVersion>` for a built-in case | Which network, exactly; the rule `gridsim rpc` uses for `case_sha256` |
| Request | The host | The options as solved |
| Result hash | The host's `StateHash` | Every bit of the solved state |

The sample puts them in one record:

```csharp
public sealed record BuildEvidence(string Version, string Commit, string BuildHash, string BuildStatus, string SimdTier)
{
    /// <summary>This process's build, read once.</summary>
    public static BuildEvidence Current { get; } = new(
        BuildInfo.Version,
        BuildInfo.Commit,
        BuildProvenance.Current.BuildHash,
        GridSim.Core.Diagnostics.SupplyChain.BuildStatus.Current,
        SimdCapabilities.Tier.ToString());
```

```csharp
public sealed record EvidenceBlock(BuildEvidence Build, string CaseSha256, PowerFlowRequest Request, string ResultSha256);
```

and attaches it to every power-flow answer (`"evidence"` in chapter 2's output). The case hash of a built-in case is
computed by the rule the CLI uses, so the sample and `gridsim rpc` report the same identity
(`08ff2c3a...` for case9 on this build, in both chapter 2's answer and chapter 17's rpc session):

```csharp
public static string BuiltInHash(string name) =>
    Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("built-in:" + name + ":" + BuildInfo.InformationalVersion)));
```

## A record per request

`EvidenceLog` appends one entry per answered request, chained like the GridSim MCP study record: each entry carries the
hash of the one before and its own hash over its JSON, so changing, removing or reordering an entry breaks the chain from
that entry on. It holds no clock time, so the same requests on the same build give the same chain:

```csharp
public EvidenceEntry Append(string tenant, EvidenceBlock evidence)
{
    lock (_gate)
    {
        string previous = _entries.Count == 0 ? new string('0', 64) : _entries[^1].Hash;
        var draft = new EvidenceEntry(_entries.Count + 1, tenant, evidence, previous, "");
        EvidenceEntry entry = draft with { Hash = HashOf(draft) };
        _entries.Add(entry);
        return entry;
```

`GET /api/evidence` lists the caller's entries; `VerifyChain` checks the whole log. The sample keeps the log in memory; a
production host writes the same entries to an append-only table or file and keeps the request bodies and case bytes the
entries name.

## Reproducing a request later

`POST /api/pf/reproduce` takes a stored evidence block, checks that the case it names is loaded with the recorded
identity (a different case answers 409, so it can never "match"), runs the recorded request again and compares hashes:

```csharp
public static async Task<IResult> Reproduce(EvidenceBlock recorded, HttpContext http, CaseLibrary cases,
    PowerFlowService solver, SolveGate gate)
{
    ArgumentNullException.ThrowIfNull(recorded);
    LoadedCase? loaded = recorded.Request.Case is { } id ? cases.Find(TenantMiddleware.Of(http), id) : null;
    if (loaded is null)
        return Problem(StatusCodes.Status404NotFound, GridSimExceptionHandler.Types.UnknownCase, "Unknown case.",
            "Upload the recorded case again first.");
    if (loaded.CaseSha256 != recorded.CaseSha256)
        return Problem(StatusCodes.Status409Conflict, GridSimExceptionHandler.Types.InvalidCase, "Not the recorded case.",
            $"The recorded case identity is {recorded.CaseSha256}; this host holds {loaded.CaseSha256}.");
    PowerFlowResponse now = await gate.RunAsync(
        ct => PowerFlowResponse.From(loaded, recorded.Request, solver.Solve(loaded, PowerFlowService.OptionsFor(recorded.Request, ct))),
        http.RequestAborted).ConfigureAwait(false);
    return TypedResults.Ok(new ReproduceResponse(now.Evidence.ResultSha256 == recorded.ResultSha256,
        now.Evidence.Build.BuildHash == recorded.Build.BuildHash, recorded.ResultSha256, now.Evidence.ResultSha256,
        recorded.Build, now.Evidence.Build));
```

The answer says two things: `match` (the bits are the same) and `sameBuild` (the build hash is the same). Same build and
no match is a defect to report. A different build and no match is expected only where a recorded breaking change explains
it (chapter 23). The sample's round trip through storage and back is
`A_recorded_request_reproduces_to_the_bit_and_the_evidence_chain_verifies`.

## What to store per request

1. The evidence block (it is small: a few hundred bytes).
2. The request body as received.
3. The case bytes, under their hash, once per case.
4. The answer, or enough of it for your users; the result hash lets you check any copy of it.

With those four, any answer can be re-derived and checked years later on the same build, and explained on a new one.

## See also

- [Chapter 10, Determinism in a web host](<0010 Determinism in a web host.md>)
- [Chapter 23, Versioning and breaking changes](<0023 Versioning and breaking changes.md>)
- [Technical ch. 7, The evidence engine](<../technical/0007 The evidence engine.md>)
- [Technical ch. 8, Provenance and invariants](<../technical/0008 Provenance and invariants.md>)
