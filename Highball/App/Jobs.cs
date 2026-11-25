using Brutal.Concurrency.Jobs;
using RailWerkz.Core.Logging;

namespace Highball.App;

/// A stream of background work on BRUTAL's job system (Brutal.Concurrency). A JobScheduler runs a batch of jobs spread
/// over its runners (thread pool work items) and takes no more until the batch is done, so the stream goes through in
/// batches: whenever the last one has finished, its owner hands over the jobs it most wants done now. Work that's no
/// longer wanted by then is never started, and the nearest or most urgent always goes first.
public sealed class JobStream : IDisposable
{
    private readonly JobScheduler _scheduler;

    /// How many jobs run at once.
    public int Runners { get; }

    /// A batch is still running.
    public bool Busy => _scheduler.IsExecuting;

    /// A batch's size: a few jobs a runner, so the scheduler can even out their costs between them.
    public int BatchSize => Runners * 3;

    /// The cores background work can have: all but two, which the main thread and the driver keep.
    public static int Cores => Math.Max(2, Environment.ProcessorCount - 2);

    /// share: the part of Cores this stream's runners take (at least one runner).
    public JobStream(string name, double share, ThreadPriority priority = ThreadPriority.BelowNormal)
    {
        Runners = Math.Max(1, (int)Math.Round(Cores * share));
        _scheduler = new JobScheduler((uint)Runners, name, priority);
    }

    /// Starts a batch if the last one has finished: each job with its rough cost, which the scheduler balances the
    /// runners by. False, with nothing taken, while a batch is still running.
    public bool TryRun(IEnumerable<(IJob Job, int Cost)> jobs)
    {
        if (Busy)
            return false;

        var any = false;
        foreach (var (job, cost) in jobs)
        {
            _scheduler.Queue(job, Math.Max(1, cost));
            any = true;
        }

        if (any)
            _scheduler.ExecuteJobs();
        return true;
    }

    /// Drops what hasn't started and waits for what has.
    public void Dispose()
    {
        _scheduler.AbortJobs(false);
        _scheduler.Wait();
    }
}

/// A job that runs a delegate, logging rather than losing anything it throws.
public sealed class Job(string name, Action run) : IJob
{
    public void Run()
    {
        try
        {
            run();
        }
        catch (Exception e)
        {
            Log.Error($"Job {name}: {e}");
        }
    }
}
