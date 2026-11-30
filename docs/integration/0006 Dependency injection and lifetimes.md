# 6. Dependency injection and lifetimes

GridSim.Core splits cleanly into what can live for the whole process and what lives for one solve. Get that split right in
the container and the rest of the host is ordinary ASP.NET Core. This chapter gives the rule, the registrations the
sample makes, the case cache and the configuration.

## The rule

| Object | Lifetime | Why |
|---|---|---|
| `GridModel` and its records | Process (cache it) | Immutable. Every request and thread can read one instance. |
| `LicenceGate` | Singleton | Resolved once, offline; `Check` and `Enforce` read only. |
| Options records (`PowerFlowOptions`, ...) | Per request | Cheap records; the cancellation token in them belongs to one request. |
| Engines (`SteadyStateSolver`, `NewtonRaphsonPowerFlow`, `SparseNewtonRaphsonPowerFlow`, ...) | Per solve | They keep per-solve state; one instance must never serve two solves at once. |
| Results (`PowerFlowResult`, ...) | Per request | They hold plain arrays; project them, do not share them. |
| Coordinators you write (a concurrency gate, a job board, an evidence log) | Singleton | Thread-safe by construction. |

Nothing in GridSim needs a scoped lifetime. A per-solve engine is not registered at all: it is a `new` inside the solve,
which is exactly where its lifetime ends. Registering an engine as a singleton is the one wiring mistake GridSim punishes,
and it does so loudly: the second concurrent request gets `InvalidOperationException` from the engine's re-entrancy
guard.

## The registrations

`AddGridSim` registers everything in one call and documents each lifetime:

```csharp
public static IServiceCollection AddGridSim(this IServiceCollection services, IConfiguration configuration)
{
    services.AddOptions<GridSimOptions>()
        .Bind(configuration.GetSection(GridSimOptions.Section))
        .Validate(o => o.MaxConcurrentSolves >= 1, "GridSim:MaxConcurrentSolves must be 1 or more.")
        .Validate(o => o.SolveTimeout > TimeSpan.Zero, "GridSim:SolveTimeout must be above zero.")
        .Validate(o => o.MaxUploadBytes >= 1, "GridSim:MaxUploadBytes must be 1 or more.")
        .ValidateOnStart();

    // The licence is resolved once, offline: the configured key, else GRIDSIM_LICENCE, else the licence file, else
    // the free tier. The gate is immutable and answers Check/Enforce from any thread.
    services.AddSingleton(sp => LicenceGate.Resolve(sp.GetRequiredService<IOptions<GridSimOptions>>().Value.LicenceKey));

    services.AddSingleton<CaseLibrary>();
    services.AddSingleton<CaseImporter>();
    services.AddSingleton<PowerFlowService>();
    services.AddSingleton<SolveGate>();
    services.AddSingleton<EvidenceLog>();
    services.AddSingleton<JobBoard>();
    services.AddHostedService<ContingencyWorker>();
    services.AddSingleton<RpcBroker>();
    services.AddHostedService(sp => sp.GetRequiredService<RpcBroker>());

    services.AddHealthChecks().AddCheck<GridSimHealthCheck>("gridsim");
```

## Caching loaded cases

Parsing case300 takes 9.3 ms and a 1,354-bus PEGASE case 16.2 ms on the benchmark machine (chapter 12); solving
case9 takes 0.21 ms. Parse once. The sample's `CaseLibrary` parses each built-in case on first use, under a `Lazy` with
`ExecutionAndPublication`, so two first requests never parse it twice:

```csharp
public LoadedCase? Find(string tenant, string id)
{
    if (BuiltIn.TryGetValue(id, out Func<GridModel>? factory))
        return _builtIn.GetOrAdd(id, key => new Lazy<LoadedCase>(
            () => new LoadedCase(key.ToLowerInvariant(), factory(), BuiltInHash(key.ToLowerInvariant()), Bundled: true),
            LazyThreadSafetyMode.ExecutionAndPublication)).Value;
    return _uploads.TryGetValue(UploadKey(tenant, id), out LoadedCase? upload) ? upload : null;
```

The cached value is a `LoadedCase`: the model, the id, the case identity hash and whether the network is bundled (which
the licence gate needs):

```csharp
public sealed record LoadedCase(string Id, GridModel Model, string CaseSha256, bool Bundled, UploadedFile? Source = null);

/// <summary>An uploaded case file as received.</summary>
public sealed record UploadedFile(string Extension, byte[] Bytes);
```

Uploads are cached by content hash, per tenant, with a bound (`MaxCachedUploads`); the same file uploaded twice is one
case. A host with many large cases sizes the cache by memory: a model costs what its buses, branches and generators cost
as records, once.

## Immutability and copying

Because a `GridModel` is immutable, a what-if never needs a lock: build the variant with `CopyWith` (chapter 4), solve
it, drop it. The contingency screens do exactly this for every outage, in parallel, on one shared model. The only state
a solve creates is its own engine and its own result.

## Configuration with IOptions

The sample binds one section, `GridSim`, to `GridSimOptions` and validates it at start-up, so a bad value stops the host
before it answers anything:

```csharp
public sealed class GridSimOptions
{
    /// <summary>The configuration section name.</summary>
    public const string Section = "GridSim";

    /// <summary>The most solves worked at once. Default: the processor count, one solve per core.</summary>
    public int MaxConcurrentSolves { get; set; } = Environment.ProcessorCount;

    /// <summary>How long one request may solve before it is cancelled and answered 504.</summary>
    public TimeSpan SolveTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>The largest case file an upload may carry, in bytes. Default 16 MiB.</summary>
    public long MaxUploadBytes { get; set; } = 16L * 1024 * 1024;

    /// <summary>How long parsing one uploaded file may take before it is abandoned.</summary>
    public TimeSpan ParseTimeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>The most uploaded cases kept in memory (the built-in cases are always kept).</summary>
    public int MaxCachedUploads { get; set; } = 64;

    /// <summary>A GridSim licence key; null or empty resolves the standard way (GRIDSIM_LICENCE, the licence file,
    /// then the free tier).</summary>
    public string? LicenceKey { get; set; }
```

Every setting has an environment form (`GridSim__MaxConcurrentSolves=4`), so a container sets them without a file. The
full list is in chapter 26.

## See also

- [Chapter 8, Long-running studies](<0008 Long-running studies.md>)
- [Chapter 26, Reference](<0026 Reference.md>)
