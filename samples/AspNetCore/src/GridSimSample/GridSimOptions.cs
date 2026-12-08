namespace GridSimSample;

/// <summary>The sample's settings, bound from the <c>GridSim</c> configuration section (environment: <c>GridSim__*</c>).</summary>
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

    /// <summary>The out-of-process path (chapter 15): the gridsim program to start as <c>gridsim rpc --listen</c>.
    /// Empty: the broker is not started.</summary>
    public string? RpcCli { get; set; }

    /// <summary>The working folder the rpc host is started in; uploaded cases are written here before <c>load</c>.</summary>
    public string? RpcWorkFolder { get; set; }

    /// <summary>Tenants and their API keys (<c>GridSim:Tenants:&lt;tenant&gt;</c> = key, from a secret store). Empty: the
    /// API is open and every caller is the tenant <c>public</c>. Set: every /api call must send <c>X-Api-Key</c>.</summary>
    public Dictionary<string, string> Tenants { get; } = new(StringComparer.Ordinal);
}
