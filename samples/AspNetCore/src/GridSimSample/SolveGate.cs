using Microsoft.Extensions.Options;

namespace GridSimSample;

/// <summary>The server is busy: every solve slot is taken. Answered 503 with Retry-After.</summary>
public sealed class SolveCapacityException(int slots)
    : Exception($"All {slots} solve slots are in use (GridSim:MaxConcurrentSolves). Try again shortly.")
{
    /// <summary>The configured number of slots.</summary>
    public int Slots { get; } = slots;
}

/// <summary>A solve ran past <see cref="GridSimOptions.SolveTimeout"/> and was cancelled. Answered 504.</summary>
public sealed class SolveTimeoutException(TimeSpan timeout)
    : Exception($"The study did not finish within {timeout.TotalSeconds:0} s (GridSim:SolveTimeout) and was cancelled.");

/// <summary>
/// Runs CPU-bound GridSim work off the request thread, at most <see cref="GridSimOptions.MaxConcurrentSolves"/> at once,
/// each with a deadline. The token handed to the work is the request's own token linked to the deadline, so a client that
/// goes away and a solve that runs too long both stop the Newton iteration at its next step
/// (<see cref="GridSim.Core.PowerFlow.PowerFlowOptions.Cancellation"/>). Singleton.
/// </summary>
public sealed class SolveGate(IOptions<GridSimOptions> options) : IDisposable
{
    private readonly SemaphoreSlim _slots = new(options.Value.MaxConcurrentSolves, options.Value.MaxConcurrentSolves);

    /// <summary>Free slots right now (for the health check and the tests).</summary>
    public int FreeSlots => _slots.CurrentCount;

    /// <summary>Run <paramref name="work"/> in a slot, with the deadline; never queues (a full house throws at once).</summary>
    public async Task<T> RunAsync<T>(Func<CancellationToken, T> work, CancellationToken requestAborted)
    {
        if (!_slots.Wait(0, CancellationToken.None)) throw new SolveCapacityException(options.Value.MaxConcurrentSolves);
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(requestAborted);
            deadline.CancelAfter(options.Value.SolveTimeout);
            try
            {
                return await Task.Run(() => work(deadline.Token), deadline.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!requestAborted.IsCancellationRequested)
            {
                throw new SolveTimeoutException(options.Value.SolveTimeout);
            }
        }
        finally
        {
            _slots.Release();
        }
    }

    /// <inheritdoc />
    public void Dispose() => _slots.Dispose();
}
