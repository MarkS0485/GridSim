using System.ComponentModel.DataAnnotations;
using GridSim.Core.Licensing;
using GridSim.Core.Protection.ShortCircuit;
using Microsoft.AspNetCore.Mvc;

namespace GridSimSample;

/// <summary>An IEC 60909 three-phase fault request. The attributes are checked by [ApiController] before the action runs.</summary>
public sealed class FaultRequest
{
    /// <summary>The case id.</summary>
    [Required]
    public string Case { get; set; } = "";

    /// <summary>The faulted bus id.</summary>
    [Range(1, int.MaxValue)]
    public int Bus { get; set; }

    /// <summary>Maximum (breaker duty, the default) or Minimum (protection sensitivity).</summary>
    public ShortCircuitObjective Objective { get; set; } = ShortCircuitObjective.Maximum;
}

/// <summary>The duty at the faulted bus, in kA, with the evidence block.</summary>
public sealed record FaultResponse(string Case, int Bus, ShortCircuitObjective Objective, double IkppKa, double PeakIpKa,
    double BreakingIbKa, double ThermalIthKa, double Kappa, double RoverX, BuildEvidence Build, string CaseSha256);

/// <summary>
/// The controller style, for hosts that use MVC: the same services, injected by the constructor. The study runs inside
/// the same <see cref="SolveGate"/> as the minimal-API routes, so both styles share one concurrency limit.
/// </summary>
[ApiController]
[Route("api/fault")]
public sealed class FaultController(CaseLibrary cases, LicenceGate licence, SolveGate gate) : ControllerBase
{
    /// <summary>POST /api/fault: the IEC 60909 three-phase short-circuit duty at one bus.</summary>
    [HttpPost]
    [ProducesResponseType<FaultResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<FaultResponse>> Post(FaultRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        LoadedCase? loaded = cases.Find(TenantMiddleware.Of(HttpContext), request.Case);
        if (loaded is null) return Problem(statusCode: 404, title: "Unknown case.", type: GridSimExceptionHandler.Types.UnknownCase);
        if (!loaded.Model.Buses.Any(b => b.Id == request.Bus))
            return ValidationProblem(new ValidationProblemDetails(new Dictionary<string, string[]>
            {
                [nameof(FaultRequest.Bus)] = [$"Case '{loaded.Id}' has no bus {request.Bus}."],
            }));

        Iec60909.Duty duty = await gate.RunAsync(_ =>
        {
            licence.Enforce(loaded.Model.BusCount, loaded.Bundled);
            // The model's own nominal frequency (60 Hz for case9): the peak and DC factors depend on it.
            return Iec60909.ThreePhase(loaded.Model, request.Bus, request.Objective, f0Hz: loaded.Model.FrequencyHz);
        }, HttpContext.RequestAborted).ConfigureAwait(false);

        return new FaultResponse(loaded.Id, request.Bus, request.Objective, duty.IkppKa, duty.PeakIpKa, duty.BreakingIbKa,
            duty.ThermalIthKa, duty.Kappa, duty.RoverX, BuildEvidence.Current, loaded.CaseSha256);
    }
}
