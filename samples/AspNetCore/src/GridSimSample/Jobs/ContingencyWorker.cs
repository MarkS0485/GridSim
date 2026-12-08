using GridSim.Core.Abstractions;
using GridSim.Core.Analysis;
using GridSim.Core.Licensing;
using GridSim.Core.PowerFlow;
using Microsoft.Extensions.Options;

namespace GridSimSample.Jobs;

/// <summary>
/// Drains the study queue, one job at a time. Inside a job the outages are screened in parallel on up to
/// <see cref="GridSimOptions.MaxConcurrentSolves"/> threads, each thread with its own solver (solvers are not
/// thread-safe; the model is immutable and shared). The solver and options are the ones the CLI <c>nminus1</c> verb uses
/// (<see cref="ContingencyAnalysis.CreateStudySolver"/>, <see cref="ContingencyAnalysis.StudyOptions"/>).
/// </summary>
public sealed class ContingencyWorker(JobBoard queue, LicenceGate licence, IOptions<GridSimOptions> options,
    ILogger<ContingencyWorker> log) : BackgroundService
{
    /// <summary>Run one job to its end. Public so a test can drive it without the hosted service.</summary>
    public static void Run(ContingencyJob job, LicenceGate licence, int maxDegreeOfParallelism, CancellationToken stopping)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(licence);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(stopping, job.Cancellation.Token);
        CancellationToken ct = linked.Token;
        licence.Enforce(job.Case.Model.BusCount, job.Case.Bundled);
        job.SetState(JobState.Running);
        int[] branches = ContingencyAnalysis.InServiceBranchIndices(job.Case.Model);
        // The token reaches every Newton step as well as the loop: a cancel stops the outage in flight, not only the next one.
        PowerFlowOptions studyOptions = ContingencyAnalysis.StudyOptions with { Cancellation = ct };
        using var solver = new ThreadLocal<IPowerFlowSolver>(() => ContingencyAnalysis.CreateStudySolver(job.Case.Model));
        Parallel.For(0, branches.Length,
            new ParallelOptions { MaxDegreeOfParallelism = maxDegreeOfParallelism, CancellationToken = ct },
            k =>
            {
                ContingencyResult r = ContingencyAnalysis.ScreenOutage(job.Case.Model, [branches[k]], solver.Value!, studyOptions);
                job.Record(k, OutageResult.From(branches[k], r));
            });
        job.SetState(JobState.Completed);
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (ContingencyJob job in queue.Reader.ReadAllAsync(stoppingToken).ConfigureAwait(false))
        {
            try
            {
                await Task.Run(() => Run(job, licence, options.Value.MaxConcurrentSolves, stoppingToken), CancellationToken.None)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                job.SetState(JobState.Cancelled);
            }
            catch (Exception ex) when (ex is LicenceException or InvalidOperationException or ArgumentException)
            {
                Log.StudyFailed(log, ex, job.Id);
                job.SetState(JobState.Failed, ex.Message);
            }
        }
    }
}
