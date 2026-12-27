using RailWerkz.Core.Logging;

namespace Highball.World;

/// The grading worker: a thread of its own (Grading, in View > Threads) that works out the track's grade a window at a time
/// (GradeSolver: the tiles round one, and a margin past them for what lies beyond their edges), over and over. First round every
/// change (laid, moved, held, taken up, undone or redone): the window round each tile it touched; then, with nothing changed, those of
/// the windows round the camera that are near a change (or whose track's never been graded, or whose ground's just been downloaded) in
/// turn, and a few times more (SettlingPasses) as the grading round them settles. Track nothing's changed near is left as it was
/// saved: flying over it neither grades it again nor saves it. Each
/// window's track is taken on the main thread (TrackNetwork.GradeWindowAt) and solved on the worker; what comes back taken in, the
/// tiles whose track's heights changed drawn again and their trackbed worked out again.
public sealed partial class RouteWorld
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

    /// The tiles whose windows are to be solved as the camera's near them, and how many edits there had been when each was last made so
    /// (those within GradeRound tiles of a change, those with track never graded); and those whose ground's been downloaded since, made
    /// so once it's in at its full detail.
    private readonly Dictionary<Tile, int> _gradeNear = [];
    private readonly HashSet<Tile> _gradeGroundCame = [];
    private const int GradeRound = 2;

    /// The tiles whose track's been looked over and found all graded (Ungraded).
    private readonly HashSet<Tile> _gradeWhole = [];

    /// An edit made (a change, an undo or a redo): the windows round the camera due again.
    public void Edited() => _edits++;

    /// Windows due round the tiles a change touched.
    public void GradeDue(IEnumerable<Tile> tiles)
    {
        var due = tiles.ToList();
        foreach (var tile in due)
            if (!_gradeDue.Contains(tile))
                _gradeDue.Add(tile);
        foreach (var tile in Round(due, GradeRound))
            _gradeNear[tile] = _edits;
    }

    /// The tiles whose ground's been downloaded or changed: the track on them graded to it once it's in.
    private void GradeToGround(IEnumerable<Tile> tiles) => _gradeGroundCame.UnionWith(tiles);

    /// Whether a tile's window is to be solved while the camera's near it.
    private bool ToGrade(Tile tile)
    {
        if (_gradeGroundCame.Contains(tile) && Track.TileSegments.TryGetValue(tile, out var on) &&
            on.All(s => s.Part.At(0.5) is var at && Track.GroundWhole?.Invoke(at.X, at.Z) == true))
        {
            _gradeGroundCame.Remove(tile);
            _gradeStamps.Remove(tile);
            _gradeNear[tile] = _edits;
        }

        if (_gradeNear.ContainsKey(tile))
            return true;
        if (_gradeWhole.Contains(tile) || !Track.TileSegments.TryGetValue(tile, out var segments) || segments.Count == 0)
            return false;
        if (segments.All(Track.Graded))
        {
            _gradeWhole.Add(tile);
            return false;
        }

        // (Never graded: once its ground's in, not to the rough look of it on its way in.)
        if (!segments.All(s => s.Part.At(0.5) is var at && Track.GroundWhole?.Invoke(at.X, at.Z) == true))
            return false;
        _gradeNear[tile] = _edits;
        return true;
    }

    /// Once a frame: a window solved taken in; with none being solved, the next one started (round the camera's tile, with no change
    /// waiting).
    private void UpdateGrading(TerrainSource source, Tile camera)
    {
        (GradeWindow Window, Dictionary<int, double[]> Solved)? done;
        lock (_gradeLock)
            (done, _gradeDone) = (_gradeDone, null);
        if (done is { } taken)
        {
            _grading = false;
            var changed = Track.TakeGrades(taken.Window, taken.Solved);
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
            // (Those near a change, due once the track near them's changed since they were solved; or, a few times after that, once the
            // grading round them has.)
            for (var k = 0; k < 9 && centre is null; k++)
            {
                var tile = new Tile(camera.I + k % 3 - 1, camera.J + k / 3 - 1);
                if (!ToGrade(tile))
                    continue;
                if (_gradeStamps.TryGetValue(tile, out var was) && was.Edits == _gradeNear[tile] &&
                    (was.Grade == Track.GradeVersion || was.Passes >= SettlingPasses))
                    continue;
                if (TrackRound(tile))
                    centre = tile;
                else
                    _gradeStamps[tile] = (_gradeNear[tile], Track.GradeVersion, SettlingPasses);
            }
        }

        if (centre is not { } at)
            return;
        var edits = _gradeNear.GetValueOrDefault(at, _edits);
        var passes = _gradeStamps.TryGetValue(at, out var last) && last.Edits == edits ? last.Passes + 1 : 1;
        _gradeStamps[at] = (edits, Track.GradeVersion, passes);
        var window = Track.GradeWindowAt(at, source.LoadedGroundAtRoute(), Track.AnyPaved ? SurfaceAt() : null);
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

    /// The height of the surface over a place (the route's metres), if one is: each surface's triangles worked out once.
    private Func<double, double, double?> SurfaceAt()
    {
        var known = new Dictionary<RoadArea, List<(int A, int B, int C)>>();
        return (x, z) =>
        {
            foreach (var area in Roads.AreasNear((x, z), 0.0))
            {
                if (area.Corners.Length < 3)
                    continue;
                if (!known.TryGetValue(area, out var triangles))
                    known[area] = triangles = Outline.Triangles(area.Corners);
                if (Outline.HeightAt(area.Corners, triangles, (x, z)) is { } height)
                    return height;
            }

            return null;
        };
    }

    /// Surfaces laid, changed or taken away (or that undone or redone): the paved track near them graded again, to lie level with them.
    public void SurfacesChanged(RoadChange change)
    {
        if (!Track.AnyPaved)
            return;
        var areas = change.AddedAreas.Concat(change.RemovedAreas).Concat(change.ChangedAreas.Keys).ToList();
        var tiles = Round(areas.SelectMany(a => a.Corners.Select(c => Tiles.Under((c.X, c.Z)))).Concat(change.ChangedAreas.Values.SelectMany(c => c.Before.Item1.Corners).Select(c => Tiles.Under((c.X, c.Z)))), 1);
        tiles.RemoveWhere(t => !Track.TileSegments.TryGetValue(t, out var on) || !on.Any(s => s.Paved != Paving.None));
        if (tiles.Count == 0)
            return;
        Edited();
        GradeDue(tiles);
    }

    /// Whether any of the tiles round one has track read in.
    private bool TrackRound(Tile tile)
    {
        for (var dj = -1; dj <= 1; dj++)
            for (var di = -1; di <= 1; di++)
                if (Track.TileSegments.TryGetValue(new Tile(tile.I + di, tile.J + dj), out var segments) && segments.Count > 0)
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
