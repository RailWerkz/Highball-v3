using RailWerkz.Core.Logging;

namespace Highball.World;

/// What meshes are made from, worked out on the thread pool a batch at a time (each its worker's, Workers.Pool, by its name), and
/// handed back on the main thread once done (Finished), where the meshes are made from it: making a mesh queues its upload, which only
/// the main thread may. One batch at a time: one started while another's under way waits for it (so batches started in a rush don't
/// take every core); they're handed back in the order they were started.
public sealed class BackgroundBuilds<T>(string name)
{
    private readonly List<Task<List<T>>> _work = [];

    /// A batch started (once the one before it's done).
    public void Start(Func<List<T>> build)
    {
        var worker = Workers.Pool(name);
        List<T> Run()
        {
            using var working = worker.Begin();
            return build();
        }

        _work.Add(_work.Count > 0 ? _work[^1].ContinueWith(_ => Run(), TaskScheduler.Default) : Task.Run(Run));
    }

    /// What's been worked out since last asked: the batches done, up to the first still under way (one that failed logged, and left out).
    public List<T> Finished()
    {
        var done = new List<T>();
        while (_work.Count > 0 && _work[0].IsCompleted)
        {
            var work = _work[0];
            _work.RemoveAt(0);
            if (work.IsCompletedSuccessfully)
                done.AddRange(work.Result);
            else
                Log.Warn($"{name}: {work.Exception?.GetBaseException()}");
        }

        return done;
    }
}
