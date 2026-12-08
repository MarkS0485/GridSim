using System.Threading.RateLimiting;
using GridSim.Core.Licensing;
using GridSimSample.Jobs;
using GridSimSample.OutOfProcess;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace GridSimSample;

/// <summary>The one call that wires GridSim into a host: <c>builder.Services.AddGridSim(builder.Configuration)</c>.</summary>
public static class GridSimServiceCollectionExtensions
{
    /// <summary>The rate-limiter policy every /api route uses.</summary>
    public const string RatePolicy = "gridsim";

    /// <summary>
    /// Register GridSim's services. Lifetimes: everything here is a singleton, because everything here is either
    /// immutable (the case library, the licence gate) or a thread-safe coordinator (the solve gate, the job queue, the
    /// evidence log). Nothing that holds per-solve state is registered: solvers are made per solve.
    /// </summary>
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

        // One fixed window per client address: 120 study requests a minute. A host behind a proxy partitions by the
        // forwarded address (UseForwardedHeaders with its trusted proxies) or by the authenticated tenant.
        services.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            o.AddPolicy(RatePolicy, http => RateLimitPartition.GetFixedWindowLimiter(
                TenantMiddleware.Of(http) + "|" + (http.Connection.RemoteIpAddress?.ToString() ?? "unknown"),
                _ => new FixedWindowRateLimiterOptions { PermitLimit = 120, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
        });
        return services;
    }
}

/// <summary>
/// Healthy when GridSim solves: a cached case9 power flow must converge and give the pinned result hash. Degraded when
/// every solve slot is busy. A host whose CPU tier or build moved the bits reports Unhealthy, so a load balancer takes
/// it out before it answers a client.
/// </summary>
public sealed class GridSimHealthCheck(CaseLibrary cases, PowerFlowService solver, SolveGate gate) : IHealthCheck
{
    /// <summary>The case9 result hash of this build, measured once at start-up and compared on every check.</summary>
    private readonly Lazy<string> _expected = new(() => Run(cases, solver));

    /// <inheritdoc />
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        if (gate.FreeSlots == 0) return Task.FromResult(HealthCheckResult.Degraded("every solve slot is busy"));
        string now = Run(cases, solver);
        return Task.FromResult(now == _expected.Value
            ? HealthCheckResult.Healthy($"case9 {now[..12]} on {BuildEvidence.Current.SimdTier}")
            : HealthCheckResult.Unhealthy($"case9 hash moved: {_expected.Value} -> {now}"));
    }

    private static string Run(CaseLibrary cases, PowerFlowService solver)
    {
        LoadedCase case9 = cases.Find(TenantMiddleware.Public, "case9")!;
        return StateHash.Of(solver.Solve(case9, PowerFlowService.OptionsFor(new PowerFlowRequest("case9"), CancellationToken.None)));
    }
}
