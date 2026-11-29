using System.Globalization;
using System.Text;

namespace Highball.World;

/// The track's grade as the grading worker works it out (GradeSolver): each segment's heights at its stations, by its id, taken in as
/// each window's solved (TakeGrades) and saved with its tile (Grades/{tile}.txt beside its track file: a line for each segment graded,
/// its id and its heights), read with its track. A window's track (GradeWindowAt) is taken on the main thread for the worker.
public sealed partial class TrackNetwork
{
    private const string GradeFolderName = "Grades";

    /// Each segment's heights as graded, by its id.
    private readonly Dictionary<int, double[]> _solved = [];

    /// Counts up whenever a window's grading changes any track's heights.
    public int GradeVersion { get; private set; }

    /// How far a segment's heights have to change for it to count (metres): less and the track and the ground under it are left be.
    private const double GradeChanged = 0.003;

    /// The track in a window of tiles round one, for the grading worker: every segment filed in the tiles round it (its inner tiles)
    /// and those in the tiles past them within GradeSolver.Margin of them, each with its stations, the ground under the trackbed at
    /// them (groundAt: the route's metres), and its heights as graded now; the nodes at their ends; and the diamonds where they cross.
    public GradeWindow GradeWindowAt(Tile centre, Func<double, double, double> groundAt)
    {
        var (x0, x1) = ((centre.I - 1) * Tiles.Size, (centre.I + 2) * Tiles.Size);
        var (zLow, zHigh) = (-(centre.J + 2) * Tiles.Size, -(centre.J - 1) * Tiles.Size);
        double Outside((double X, double Z) p)
        {
            var dx = Math.Max(Math.Max(x0 - p.X, p.X - x1), 0.0);
            var dz = Math.Max(Math.Max(zLow - p.Z, p.Z - zHigh), 0.0);
            return Math.Sqrt(dx * dx + dz * dz);
        }

        var segments = new List<GradeWindow.Segment>();
        var nodes = new Dictionary<int, GradeWindow.Node>();
        var ids = new HashSet<int>();
        for (var dj = -2; dj <= 2; dj++)
            for (var di = -2; di <= 2; di++)
            {
                var tile = new Tile(centre.I + di, centre.J + dj);
                EnsureLoaded(tile);
                if (!_tileSegments.TryGetValue(tile, out var filed))
                    continue;
                var inner = Math.Abs(di) <= 1 && Math.Abs(dj) <= 1;
                foreach (var segment in filed)
                {
                    var part = segment.Part;
                    if (!inner && Math.Min(Outside(part.From), Math.Min(Outside(part.At(0.5)), Outside(part.To))) > GradeSolver.Margin)
                        continue;
                    var n = GradeSolver.Intervals(part.Length);
                    var points = new (double X, double Z)[n + 1];
                    var ground = new double[n + 1];
                    for (var k = 0; k <= n; k++)
                    {
                        points[k] = part.At((double)k / n);
                        ground[k] = groundAt(points[k].X, points[k].Z);
                    }

                    var (first, last) = EndsOf(segment);
                    var solved = _solved.TryGetValue(segment.Id, out var known) && known.Length == n + 1;
                    var now = solved ? (double[])known!.Clone() : [.. Enumerable.Range(0, n + 1).Select(k => NodeHeight(first) + (NodeHeight(last) - NodeHeight(first)) * k / n)];
                    nodes[first.Id] = new GradeWindow.Node(first.Y, first.Kind == NodeKind.Placed, first.Held);
                    nodes[last.Id] = new GradeWindow.Node(last.Y, last.Kind == NodeKind.Placed, last.Held);
                    segments.Add(new GradeWindow.Segment(segment.Id, part, inner, IsLeg(segment), first.Id, last.Id, points, ground, now, solved));
                    ids.Add(segment.Id);
                }
            }

        var diamonds = _junctions.Values.Where(j => j.Kind == JunctionKind.Diamond && j.Crossing.Length == 2 && ids.Contains(j.Crossing[0]) && ids.Contains(j.Crossing[1]))
            .Select(j => new GradeWindow.Diamond(j.Crossing[0], j.Crossing[1], j.At)).ToArray();
        return new GradeWindow(centre, Version, [.. segments], nodes, diamonds);
    }

    /// A window's grading taken in: each segment still there (the same part) given its heights where they've changed; the tiles whose
    /// track's heights changed saved with them, and returned.
    public HashSet<Tile> TakeGrades(GradeWindow window, Dictionary<int, double[]> solved)
    {
        var changed = new HashSet<Tile>();
        var parts = window.Segments.ToDictionary(s => s.Id, s => s.Part);
        foreach (var (id, heights) in solved)
        {
            if (!_segments.TryGetValue(id, out var segment) || !ReferenceEquals(segment.Part, parts[id]) ||
                heights.Length != GradeSolver.Intervals(segment.Part.Length) + 1)
                continue;
            if (_solved.TryGetValue(id, out var had) && had.Length == heights.Length && !heights.Where((h, k) => Math.Abs(h - had[k]) > GradeChanged).Any())
                continue;
            _solved[id] = heights;
            changed.Add(segment.Tile);
        }

        if (changed.Count == 0)
            return changed;
        GradeVersion++;
        foreach (var tile in changed)
            SaveGrades(tile);
        return changed;
    }

    /// Where a tile's grades are saved: Grades/{tile}.txt beside its track file.
    private string GradeFileOf(Tile tile) => Path.ChangeExtension(FileOf(tile, GradeFolderName), ".txt");

    /// The grades file beside a track file.
    private static string GradeFileBeside(string trackFile) =>
        Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(trackFile)!)!, GradeFolderName, Path.GetFileNameWithoutExtension(trackFile) + ".txt");

    /// A tile's grades written again, in the background: every segment filed in it that's been graded.
    private void SaveGrades(Tile tile)
    {
        if (!_tileSegments.TryGetValue(tile, out var filed))
            return;
        var c = CultureInfo.InvariantCulture;
        var text = new StringBuilder();
        foreach (var segment in filed.OrderBy(s => s.Id))
        {
            if (!_solved.TryGetValue(segment.Id, out var heights))
                continue;
            text.Append(c, $"{segment.Id}");
            foreach (var h in heights)
                text.Append(c, $" {h:0.000}");
            text.Append("\r\n");
        }

        Write(GradeFileOf(tile), text.ToString());
    }

    /// A tile's grades read (none where there's no file, or it can't be read).
    private static Dictionary<int, double[]> ReadGrades(string? trackFile)
    {
        var grades = new Dictionary<int, double[]>();
        if (trackFile is null || GradeFileBeside(trackFile) is not { } file || !File.Exists(file))
            return grades;
        try
        {
            var c = CultureInfo.InvariantCulture;
            foreach (var line in File.ReadLines(file))
            {
                var fields = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (fields.Length >= 3)
                    grades[int.Parse(fields[0], c)] = [.. fields.Skip(1).Select(f => double.Parse(f, c))];
            }
        }
        catch (Exception e) when (e is IOException or FormatException or UnauthorizedAccessException)
        {
            grades.Clear();
        }

        return grades;
    }
}
