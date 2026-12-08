namespace GridSim.Core.Dynamics.Models;

/// <summary>
/// #268: the RMS study refuses its input: the case and its dynamic data are well formed, but the study cannot run on them
/// (for example a machine's controller cannot start at the solved operating point). It derives from
/// <see cref="InvalidOperationException"/>, so every caller that catches the refusal today still catches it; a caller
/// that tells a refusal of the input from an internal fault (an <see cref="InvalidOperationException"/> of the engine's
/// own invariants: a mapping out of step, a step called without the quantities it needs) catches this type first, as
/// <c>gridsim stability --rms</c> does.
///
/// <para>Thrown by: a governor that cannot start at the solved operating point (<see cref="RmsTransientStability"/>'s
/// governor binding), an exciter whose initial field is outside its limits (<see cref="RmsExciter"/>), and an event stage
/// whose branch trips leave a bus with nothing connected (the event network build). Other refusals of the RMS engine
/// still throw <see cref="InvalidOperationException"/> or <see cref="ArgumentException"/>; the CLI reports every one of
/// those as a refusal too, and keeps the new exit code 5 for the exception types only a defect raises.</para>
/// </summary>
public sealed class RmsRefusedException : InvalidOperationException
{
    /// <summary>A refusal with its message (which names the machine, the model and the reason).</summary>
    public RmsRefusedException(string message) : base(message) { }

    /// <summary>A refusal with its message and the exception that found it.</summary>
    public RmsRefusedException(string message, Exception inner) : base(message, inner) { }
}
