using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GridSim.Core.Analysis;
using GridSim.Core.Licensing;
using GridSimSample.Jobs;
using Xunit;

namespace GridSimSample.Tests;

/// <summary>Long-running studies: the background queue, Server-Sent Events progress and cancellation.</summary>
public sealed class JobTests : IClassFixture<SampleFactory>
{
    private readonly SampleFactory _factory;

    public JobTests(SampleFactory factory) => _factory = factory;

    [Fact]
    public async Task N1_job_streams_progress_and_ends_with_the_results_of_the_core_parallel_screen()
    {
        HttpClient client = _factory.CreateClient();
        HttpResponseMessage accepted = await client.PostAsJsonAsync("/api/jobs/n1", new PowerFlowRequest("case30"), Repo.Json);
        Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
        StudyEndpoints.JobResponse? job = await accepted.Content.ReadFromJsonAsync<StudyEndpoints.JobResponse>(Repo.Json);
        Assert.NotNull(job);

        // Read the event stream to its end: one "outage" event per screened branch, then the "state" event Completed.
        using var stream = new StreamReader(await client.GetStreamAsync(new Uri($"/api/jobs/{job.Id}/events", UriKind.Relative)));
        var outages = new List<JobProgress>();
        JobProgress? last = null;
        string? eventName = null;
        while (await stream.ReadLineAsync() is { } line)
        {
            if (line.StartsWith("event: ", StringComparison.Ordinal)) eventName = line[7..];
            else if (line.StartsWith("data: ", StringComparison.Ordinal))
            {
                last = JsonSerializer.Deserialize<JobProgress>(line[6..], Repo.Json)!;
                if (eventName == "outage") outages.Add(last);
            }
        }
        Assert.NotNull(last);
        Assert.Equal(JobState.Completed, last.State);
        Assert.Equal(job.Total, outages.Count);
        Assert.Equal(job.Total, outages.Max(o => o.Done));

        StudyEndpoints.JobResponse? done = await client.GetFromJsonAsync<StudyEndpoints.JobResponse>($"/api/jobs/{job.Id}", Repo.Json);
        Assert.NotNull(done?.Results);

        // The same screen run by GridSim.Core's own parallel N-1, with the CLI's study solver and options.
        GridSim.Core.Model.GridModel model = GridSim.Core.IO.IeeeCases.Case30();
        IReadOnlyList<ContingencyResult> reference = ContingencyAnalysis.ScreenBranchesParallel(model,
            ContingencyAnalysis.StudySolverFactory(model), ContingencyAnalysis.StudyOptions);
        Assert.Equal(reference.Count, done.Results.Count);
        for (int i = 0; i < reference.Count; i++)
        {
            OutageResult got = done.Results[i]!;
            Assert.Equal(reference[i].Outage, got.Outage);
            Assert.Equal(reference[i].Converged, got.Converged);
            Assert.Equal(BitConverter.DoubleToInt64Bits(reference[i].MaxBranchLoadingPercent), BitConverter.DoubleToInt64Bits(got.MaxBranchLoadingPercent));
            Assert.Equal(BitConverter.DoubleToInt64Bits(reference[i].MinVm), BitConverter.DoubleToInt64Bits(got.MinVm));
            Assert.Equal(BitConverter.DoubleToInt64Bits(reference[i].MaxVm), BitConverter.DoubleToInt64Bits(got.MaxVm));
            Assert.Equal(reference[i].Violations, got.Violations);
        }
    }

    [Fact]
    public void A_cancelled_job_stops_with_OperationCanceledException()
    {
        var library = new CaseLibrary(Microsoft.Extensions.Options.Options.Create(new GridSimOptions()));
        LoadedCase case300 = library.Find(TenantMiddleware.Public, "case300")!;
        using var job = new ContingencyJob("cancelled", case300, ContingencyAnalysis.InServiceBranchIndices(case300.Model).Length);
        job.Cancellation.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() =>
            ContingencyWorker.Run(job, LicenceGate.Resolve(), 2, CancellationToken.None));
        Assert.True(job.Done < job.Total);
    }

    [Fact]
    public async Task Unknown_job_is_404()
    {
        HttpResponseMessage r = await _factory.CreateClient().GetAsync(new Uri("/api/jobs/none", UriKind.Relative));
        Assert.Equal(HttpStatusCode.NotFound, r.StatusCode);
    }
}
