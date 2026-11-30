using GridSim.Core.Licensing;
using GridSim.Core.PowerFlow;

namespace GridSimSample;

/// <summary>What a power-flow request may set. Every field is optional; null keeps GridSim's own default.</summary>
/// <param name="Case">The case id: a built-in name (case9, case14, ...) or the id an upload returned.</param>
/// <param name="FlatStart">Start every PQ bus from 1.0 pu instead of the model's values.</param>
/// <param name="EnforceQLimits">Switch PV buses to PQ at their reactive limits.</param>
/// <param name="MaxIterations">Newton steps per pass.</param>
/// <param name="Tolerance">Largest power mismatch accepted, pu (above 0, at most 1e-2).</param>
public sealed record PowerFlowRequest(
    string? Case,
    bool? FlatStart = null,
    bool? EnforceQLimits = null,
    int? MaxIterations = null,
    double? Tolerance = null);

/// <summary>
/// The power flow this sample serves: the solve the CLI <c>pf</c> verb and <c>gridsim rpc solve</c> run (the engine the
/// shared rule picks for the model, at most 100 Newton steps, reactive limits enforced), so the in-process answer and
/// the out-of-process answer are the same bits. Stateless; a new engine is made for every solve.
/// </summary>
public sealed class PowerFlowService(LicenceGate licence)
{
    /// <summary>The iteration cap <c>gridsim pf</c> uses.</summary>
    public const int CliMaxIterations = 100;

    /// <summary>The options for a request: the CLI pf defaults, then the request's own settings, then the token.</summary>
    public static PowerFlowOptions OptionsFor(PowerFlowRequest request, CancellationToken cancellation)
    {
        var options = new PowerFlowOptions
        {
            MaxIterations = request.MaxIterations ?? CliMaxIterations,
            EnforceQLimits = request.EnforceQLimits ?? true,
            FlatStart = request.FlatStart ?? false,
            Cancellation = cancellation,
        };
        // Tolerance validates itself when set (ArgumentOutOfRangeException outside (0, 1e-2]): set it only when asked.
        return request.Tolerance is double tol ? options with { Tolerance = tol } : options;
    }

    /// <summary>Solve <paramref name="loaded"/>. Throws <see cref="LicenceException"/> when the licence does not cover
    /// the case; a solve that does not converge is returned, never thrown (check <see cref="PowerFlowResult.Converged"/>).</summary>
    public PowerFlowResult Solve(LoadedCase loaded, PowerFlowOptions options)
    {
        licence.Enforce(loaded.Model.BusCount, loaded.Bundled);
        // One engine per solve: the engines and SteadyStateSolver keep per-solve state and are not thread-safe.
        (GridSim.Core.Abstractions.IPowerFlowSolver engine, _, _) = SolverSelector.Create(SolverKind.Auto, loaded.Model);
        return engine.Solve(loaded.Model, options);
    }
}
