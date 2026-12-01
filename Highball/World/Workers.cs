using System.Diagnostics;

namespace Highball.World;

/// What the background work's doing, for View > Threads: each worker (a thread of its own, such as a tile streamer's, or a kind of job
/// run on the thread pool, such as growing the vegetation's cells) by its name, its priority, whether it's working now, and how long it
/// worked in the last frame (and the most it has in a frame since asked to forget). A kind of job run several at once adds up their
/// times. A step of the main thread's frame (MainSteps) is one too, its time its share of Main's.
public sealed class Worker
{
    public string Name { get; }

    /// Whether it's a step of the main thread's frame.
    public bool IsStep { get; }

    /// Its thread's priority (a thread of its own), or the pool's (jobs on the thread pool).
    public string Priority { get; }

    private readonly object _lock = new();
    private long _done, _startedSum, _sampled;
    private int _active;

    /// Whether it's working now.
    public bool Running => Volatile.Read(ref _active) > 0;

    /// How long it worked in the last frame, and the most it has in a frame since Reset (milliseconds).
    public double Current { get; private set; }
    public double Max { get; private set; }

    internal Worker(string name, string priority, bool step) => (Name, Priority, IsStep) = (name, priority, step);

    /// A piece of its work starting, ended when what this returns is disposed.
    public Scope Begin()
    {
        var now = Stopwatch.GetTimestamp();
        lock (_lock)
        {
            _active++;
            _startedSum += now;
        }

        return new Scope(this, now);
    }

    private void End(long started)
    {
        var now = Stopwatch.GetTimestamp();
        lock (_lock)
        {
            _active--;
            _startedSum -= started;
            _done += now - started;
        }
    }

    /// The time it's worked since last sampled taken as the last frame's (once a frame, on the main thread).
    internal void Sample(long now)
    {
        long total;
        lock (_lock)
            total = _done + _active * now - _startedSum;
        Current = (total - _sampled) * 1000.0 / Stopwatch.Frequency;
        _sampled = total;
        Max = Math.Max(Max, Current);
    }

    /// Its time given outright for the last frame (the main thread's: the frame's own CPU time).
    internal void Set(double ms)
    {
        Current = ms;
        Max = Math.Max(Max, ms);
    }

    internal void Reset() => Max = Current;

    public readonly struct Scope(Worker worker, long started) : IDisposable
    {
        public void Dispose() => worker.End(started);
    }
}

public static class Workers
{
    private static readonly List<Worker> All = [];

    /// The main thread's worker: its time is the frame's CPU time.
    public static Worker Main { get; } = Add("Main", System.Threading.Thread.CurrentThread.Priority.ToString(), false);

    /// Every worker, in the order they were first asked for.
    public static IReadOnlyList<Worker> List
    {
        get
        {
            lock (All)
                return [.. All];
        }
    }

    private static Worker Add(string name, string priority, bool step)
    {
        lock (All)
        {
            if (All.Find(w => w.Name == name && w.IsStep == step) is { } known)
                return known;
            var worker = new Worker(name, priority, step);
            All.Add(worker);
            return worker;
        }
    }

    /// A thread of its own's worker (by its name; the thread it's asked for on gives its priority).
    public static Worker OwnThread(string name) => Add(name, System.Threading.Thread.CurrentThread.Priority.ToString(), false);

    /// A kind of job on the thread pool's worker.
    public static Worker Pool(string name) => Add(name, "Pool", false);

    /// A step of the main thread's frame's worker (its priority Main's).
    internal static Worker Step(string name) => Add(name, Main.Priority, true);

    /// Every worker's last frame taken (once a frame, on the main thread), the main thread's from the frame's CPU time.
    public static void Sample(double mainMs)
    {
        var now = Stopwatch.GetTimestamp();
        foreach (var worker in List)
            if (worker == Main)
                worker.Set(mainMs);
            else
                worker.Sample(now);
    }

    /// Every worker's most forgotten (its last frame's kept).
    public static void Reset()
    {
        foreach (var worker in List)
            worker.Reset();
    }
}

/// The steps of the main thread's frame timed, each shown under Main in the order they run: the track and roads streamed; the
/// grading's and the trackbed's work started and taken in; the OpenStreetMap guides baked again; the track meshes' work started and
/// taken in, and with it (its own share of that) the lights, poles, signs, buildings and signals set; the crossings and the roads laid
/// out; the editor's tools (an edit made, saved); undoing and redoing (itself, or within the tools' share); the terrain's patches
/// chosen; the world's drawing recorded.
public static class MainSteps
{
    public static readonly Worker Streaming = Workers.Step("Streaming"), Grading = Workers.Step("Grading"), Trackbed = Workers.Step("Trackbed"),
        Guides = Workers.Step("Guides"), TrackMeshes = Workers.Step("Track meshes"), Objects = Workers.Step("Objects"),
        Crossings = Workers.Step("Crossings"), Roads = Workers.Step("Roads"), Editing = Workers.Step("Editing"),
        UndoRedo = Workers.Step("Undo and redo"), Terrain = Workers.Step("Terrain"), Drawing = Workers.Step("Drawing");
}
