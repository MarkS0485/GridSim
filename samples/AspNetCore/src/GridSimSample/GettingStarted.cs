using GridSim.Core.IO;
using GridSim.Core.Model;
using GridSim.Core.PowerFlow;

namespace GridSimSample;

/// <summary>Chapter 2: the smallest useful integration. One route, one case, one solve, JSON out.</summary>
public static class GettingStarted
{
    // A GridModel is immutable: parse the case once and share it between requests.
    private static readonly GridModel Case9 = IeeeCases.Case9();

    /// <summary>GET /start/case9: solve the WSCC 9-bus case and return its bus voltages.</summary>
    public static void MapGettingStarted(this IEndpointRouteBuilder app)
    {
        app.MapGet("/start/case9", () =>
        {
            // Engines keep per-solve state: make one per solve.
            var solver = new SteadyStateSolver();
            PowerFlowResult r = solver.Solve(Case9);
            return Results.Ok(new
            {
                converged = r.Converged,
                iterations = r.Iterations,
                buses = r.BusIds.Select((id, i) => new { id, vm = r.Vm[i], vaDeg = r.VaDeg[i] }),
                lossMw = r.TotalLossMw,
            });
        });
    }
}
