using Highball.World;
using RailWerkz.Core.Logging;

namespace Highball.Editor;

/// The grading worker: a thread of its own (Grading, in View > Threads) that works out the track's grade a window at a time
/// (GradeSolver: the tiles round one, and a margin past them for what lies beyond their edges), over and over. First round every
/// change (laid, moved, held, taken up, undone or redone): the window round each tile it touched; then, with nothing changed, the
/// windows round the camera in turn, each solved again whenever the track has changed since, and a few times more (SettlingPasses)
/// as the grading round it settles. Each
/// window's track is taken on the main thread (TrackNetwork.GradeWindowAt) and solved on the worker; what comes back taken in, the
/// tiles whose track's heights changed drawn again and their trackbed worked out again.
public sealed partial class EditorScreen
{
    private Thread? _gradeThread;
    private readonly object _gradeLock = new();
    private GradeWindow? _gradeJob;
    private (GradeWindow Window, Dictionary<int, double[]> Solved)? _gradeDone;
    private bool _grading;

    /// The tiles round which windows are due, first come first; when each window round the camera was last solved (how many edits there
    /// had been, and the grading's version then), and how many times since the last edit.
    private readonly List<Tile> _gradeDue = [];
    private readonly Dictionary<Tile, (int Edits, int Grade, int Passes)> _gradeStamps = [];

    /// How many times a window round the camera's solved again for the grading round it changing, once the track's changed: no more, so
    /// windows that keep moving each other by a little can't keep the worker (and the trackbed after it) going for ever.
    private const int SettlingPasses = 3;

    /// How many edits (changes, undos, redos) have been made: what a window's due again for, not the track's tiles coming and going.
    private int _edits;

    /// Windows due round the tiles a change touched.
    private void GradeDue(IEnumerable<Tile> tiles)
    {
        foreach (var tile in tiles)
            if (!_gradeDue.Contains(tile))
                _gradeDue.Add(tile);
    }

    /// Once a frame in 3D: a window solved taken in; with none being solved, the next one started.
    private void UpdateGrading(TerrainSource source)
    {
        (GradeWindow Window, Dictionary<int, double[]> Solved)? done;
        lock (_gradeLock)
            (done, _gradeDone) = (_gradeDone, null);
        if (done is { } taken)
        {
            _grading = false;
            var changed = _network.TakeGrades(taken.Window, taken.Solved);
            if (changed.Count > 0)
                TrackbedDue(changed);
        }

        if (_grading)
            return;
        Tile? centre = null;
        if (_gradeDue.Count > 0)
        {
            centre = _gradeDue[0];
            _gradeDue.RemoveAt(0);
        }
        else
        {
            // (Due once the track's changed since it was solved; or, a few times after that, once the grading round it has.)
            var camera = Tiles.Under(ToRoute(source, _camera.X, _camera.Z));
            for (var k = 0; k < 9 && centre is null; k++)
            {
                var tile = new Tile(camera.I + k % 3 - 1, camera.J + k / 3 - 1);
                if (_gradeStamps.TryGetValue(tile, out var was) && was.Edits == _edits &&
                    (was.Grade == _network.GradeVersion || was.Passes >= SettlingPasses))
                    continue;
                if (TrackRound(tile))
                    centre = tile;
                else
                    _gradeStamps[tile] = (_edits, _network.GradeVersion, SettlingPasses);
            }
        }

        if (centre is not { } at)
            return;
        var passes = _gradeStamps.TryGetValue(at, out var last) && last.Edits == _edits ? last.Passes + 1 : 1;
        _gradeStamps[at] = (_edits, _network.GradeVersion, passes);
        var window = _network.GradeWindowAt(at, LoadedGroundAt(source));
        if (!window.Segments.Any(s => s.Inner))
            return;

        _gradeThread ??= StartGrading();
        lock (_gradeLock)
        {
            _gradeJob = window;
            _grading = true;
            Monitor.Pulse(_gradeLock);
        }
    }

    /// Whether any of the tiles round one has track read in.
    private bool TrackRound(Tile tile)
    {
        for (var dj = -1; dj <= 1; dj++)
            for (var di = -1; di <= 1; di++)
                if (_network.TileSegments.TryGetValue(new Tile(tile.I + di, tile.J + dj), out var segments) && segments.Count > 0)
                    return true;
        return false;
    }

    /// The worker's thread: each window given it solved, and handed back.
    private Thread StartGrading()
    {
        var thread = new Thread(() =>
        {
            var worker = Workers.OwnThread("Grading");
            while (true)
            {
                GradeWindow job;
                lock (_gradeLock)
                {
                    while (_gradeJob is null)
                        Monitor.Wait(_gradeLock);
                    (job, _gradeJob) = (_gradeJob, null);
                }

                Dictionary<int, double[]> solved;
                using (worker.Begin())
                {
                    try
                    {
                        solved = GradeSolver.Solve(job);
                    }
                    catch (Exception e)
                    {
                        Log.Warn($"Grading: {e.Message}");
                        solved = [];
                    }
                }

                lock (_gradeLock)
                    _gradeDone = (job, solved);
            }
        })
        {
            IsBackground = true,
            Name = "Grading",
            Priority = ThreadPriority.BelowNormal,
        };
        thread.Start();
        return thread;
    }
}
