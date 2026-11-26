using RailWerkz.Core.Logging;

namespace Highball.World;

/// Background work on the route's tiles, nearest first: a fixed set of worker threads (below normal priority, so they never take time
/// from the frame) taking jobs from one queue in order of a priority the owner works out (how far the tile is from where it's wanted,
/// what kind of job it is, whether it's ahead or behind). When where it's wanted moves, the queue's put in order again and jobs no
/// longer wanted are dropped before they're started. Every layer that reads tiles (the terrain, the guides, and later the track, the
/// objects, the vegetation) shares one, so they're all ordered together.
public sealed class TileStreamer : IDisposable
{
    private readonly object _lock = new();
    private PriorityQueue<(Tile Tile, int Band, Action Work), double> _queue = new();
    private readonly SemaphoreSlim _ready = new(0);
    private readonly Thread[] _threads;
    private volatile bool _stopping;

    /// A job's priority (lower first), or null if it's no longer wanted: from its tile and its band (the kind of job).
    private readonly Func<Tile, int, double?> _priority;

    public TileStreamer(Func<Tile, int, double?> priority, int workers = 0)
    {
        _priority = priority;
        if (workers <= 0)
            workers = Math.Clamp(Environment.ProcessorCount / 3, 2, 6);
        _threads = new Thread[workers];
        for (var k = 0; k < workers; k++)
        {
            _threads[k] = new Thread(Work) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = $"Tiles {k}" };
            _threads[k].Start();
        }
    }

    /// Jobs waiting.
    public int Pending
    {
        get
        {
            lock (_lock)
                return _queue.Count;
        }
    }

    /// A job queued, in order of its priority now (not at all if it isn't wanted).
    public void Enqueue(Tile tile, int band, Action work)
    {
        if (_priority(tile, band) is not { } priority)
            return;
        lock (_lock)
            _queue.Enqueue((tile, band, work), priority);
        _ready.Release();
    }

    /// The queue put in order again (where it's wanted has moved), the jobs no longer wanted dropped. Returns those dropped, so their
    /// owners can ask again later.
    public List<(Tile Tile, int Band)> Reorder()
    {
        var dropped = new List<(Tile, int)>();
        lock (_lock)
        {
            var queue = new PriorityQueue<(Tile Tile, int Band, Action Work), double>(_queue.Count);
            while (_queue.TryDequeue(out var job, out _))
            {
                if (_priority(job.Tile, job.Band) is { } priority)
                    queue.Enqueue(job, priority);
                else
                    dropped.Add((job.Tile, job.Band));
            }

            _queue = queue;
        }

        return dropped;
    }

    private void Work()
    {
        while (!_stopping)
        {
            _ready.Wait();
            (Tile Tile, int Band, Action Work) job;
            lock (_lock)
                if (!_queue.TryDequeue(out job, out _))
                    continue;
            try
            {
                job.Work();
            }
            catch (Exception e)
            {
                Log.Warn($"Tiles {TileFiles.NameOf(job.Tile)}: {e.GetBaseException().Message}");
            }
        }
    }

    public void Dispose()
    {
        _stopping = true;
        _ready.Release(_threads.Length);
    }
}
