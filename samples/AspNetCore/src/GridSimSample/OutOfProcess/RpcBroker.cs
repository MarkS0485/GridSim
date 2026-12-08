using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;

namespace GridSimSample.OutOfProcess;

/// <summary>A solved state read back from <c>gridsim rpc solve</c>, with the same result hash the in-process path computes.</summary>
public sealed record RpcSolveResult(
    string Case,
    string CaseSha256,
    bool Converged,
    int Iterations,
    int ExitCode,
    double MaxMismatchPu,
    double LossMw,
    double LossMvar,
    IReadOnlyList<int> BusIds,
    IReadOnlyList<double> VmPu,
    IReadOnlyList<double> VaDeg,
    IReadOnlyList<double> PInjMw,
    IReadOnlyList<double> QInjMvar,
    string Tool,
    string BuildStatus,
    string ResultSha256);

/// <summary>
/// The out-of-process path as an ASP.NET Core service: a hosted service that owns one <c>gridsim rpc --listen</c> host
/// for the life of the web app, loads each case into it once (the host keeps it by handle) and solves on request.
/// Configured by <see cref="GridSimOptions.RpcCli"/>; with none set it stays stopped and <see cref="Available"/> is false.
/// </summary>
public sealed class RpcBroker(IOptions<GridSimOptions> options, ILogger<RpcBroker> log) : IHostedService, IAsyncDisposable
{
    private readonly ConcurrentDictionary<string, string> _handles = new(StringComparer.Ordinal);
    private RpcConnection? _rpc;
    private string _workFolder = "";
    private string _tool = "";
    private string _buildStatus = "";

    /// <summary>True when the host is running.</summary>
    public bool Available => _rpc is not null;

    /// <inheritdoc />
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        string? cli = options.Value.RpcCli;
        if (string.IsNullOrWhiteSpace(cli)) return;
        _workFolder = options.Value.RpcWorkFolder ?? Path.Combine(Path.GetTempPath(), "gridsim-sample-rpc");
        _rpc = await RpcConnection.StartAsync(cli, _workFolder, cancellationToken).ConfigureAwait(false);
        (JsonElement hello, _) = await _rpc.CallAsync("hello", null, cancellationToken).ConfigureAwait(false);
        _tool = hello.GetProperty("tool").GetString()!;
        _buildStatus = hello.GetProperty("build_status").GetString()!;
        Log.RpcHostStarted(log, _rpc.Endpoint.ToString(), _tool, _buildStatus);
    }

    /// <summary>Solve <paramref name="loaded"/> in the rpc host: <c>load</c> once per case, then <c>solve</c> by handle.</summary>
    public async Task<RpcSolveResult> SolveAsync(LoadedCase loaded, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(loaded);
        RpcConnection rpc = _rpc ?? throw new InvalidOperationException("The rpc broker is not running (GridSim:RpcCli is not set).");
        string handle = await HandleForAsync(rpc, loaded, ct).ConfigureAwait(false);
        (JsonElement r, JsonElement envelope) = await rpc.CallAsync("solve", new JsonObject { ["handle"] = handle }, ct).ConfigureAwait(false);

        int[] bus = r.GetProperty("bus").EnumerateArray().Select(e => e.GetInt32()).ToArray();
        double[] Column(string name) => r.GetProperty(name).EnumerateArray().Select(RpcConnection.Number).ToArray();
        double[] vm = Column("vm_pu"), va = Column("va_deg"), p = Column("p_inj_mw"), q = Column("q_inj_mvar");
        bool converged = r.GetProperty("converged").GetBoolean();
        int iterations = r.GetProperty("iterations").GetInt32();
        double mismatch = RpcConnection.Number(r.GetProperty("max_mismatch_pu"));
        double lossMw = RpcConnection.Number(r.GetProperty("loss_mw"));
        double lossMvar = RpcConnection.Number(r.GetProperty("loss_mvar"));
        return new RpcSolveResult(loaded.Id, envelope.GetProperty("case_sha256").GetString()!, converged, iterations,
            envelope.GetProperty("exitCode").GetInt32(), mismatch, lossMw, lossMvar, bus, vm, va, p, q, _tool, _buildStatus,
            StateHash.Of(converged, iterations, mismatch, lossMw, lossMvar, bus, vm, va, p, q));
    }

    private async Task<string> HandleForAsync(RpcConnection rpc, LoadedCase loaded, CancellationToken ct)
    {
        if (_handles.TryGetValue(loaded.Id, out string? held)) return held;
        string argument = loaded.Id;
        if (loaded.Source is { } file)
        {
            // Over --listen a case file must lie inside the host's working folder: write it there under its hash.
            if (file.Extension is not (".m" or ".raw"))
                throw new InvalidDataException($"The rpc host loads .m and .raw files; '{file.Extension}' is solved in process only.");
            argument = loaded.CaseSha256 + file.Extension;
            await File.WriteAllBytesAsync(Path.Combine(_workFolder, argument), file.Bytes, ct).ConfigureAwait(false);
        }
        (JsonElement r, _) = await rpc.CallAsync("load", new JsonObject { ["case"] = argument }, ct).ConfigureAwait(false);
        return _handles.GetOrAdd(loaded.Id, r.GetProperty("handle").GetString()!);
    }

    /// <inheritdoc />
    public async Task StopAsync(CancellationToken cancellationToken) => await DisposeAsync().ConfigureAwait(false);

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        RpcConnection? rpc = Interlocked.Exchange(ref _rpc, null);
        if (rpc is not null) await rpc.DisposeAsync().ConfigureAwait(false);
    }
}
