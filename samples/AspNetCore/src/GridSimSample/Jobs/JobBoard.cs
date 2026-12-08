using System.Collections.Concurrent;
using System.Threading.Channels;

namespace GridSimSample.Jobs;

/// <summary>The study queue: a bounded channel of jobs and the index of every job by id. Singleton.</summary>
public sealed class JobBoard
{
    /// <summary>How many jobs may wait before a new one is refused (503).</summary>
    public const int Capacity = 32;

    private readonly Channel<ContingencyJob> _channel = Channel.CreateBounded<ContingencyJob>(
        new BoundedChannelOptions(Capacity) { FullMode = BoundedChannelFullMode.Wait, SingleReader = true });
    private readonly ConcurrentDictionary<string, ContingencyJob> _jobs = new(StringComparer.Ordinal);

    /// <summary>Queue a job; false when the queue is full.</summary>
    public bool TryEnqueue(ContingencyJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        _jobs[job.Id] = job;
        if (_channel.Writer.TryWrite(job)) return true;
        _jobs.TryRemove(job.Id, out _);
        return false;
    }

    /// <summary>The job of that id, or null.</summary>
    public ContingencyJob? Find(string id) => _jobs.TryGetValue(id, out ContingencyJob? j) ? j : null;

    /// <summary>The reader the worker drains.</summary>
    public ChannelReader<ContingencyJob> Reader => _channel.Reader;
}
