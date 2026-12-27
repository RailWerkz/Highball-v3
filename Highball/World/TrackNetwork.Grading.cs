using System.Globalization;
using System.Text;
using System.Xml.Linq;

namespace Highball.World;

/// The track's grade as the grading worker works it out (GradeSolver): each segment's heights at its stations, by its id, taken in as
/// each window's solved (TakeGrades) and saved with its tile, read with its track and let go with it:
///
///   <Grades Tile="Tile_+0500_+0217">
///     <Segment Id="12" Heights="225.410 225.388 225.360 …" Gaps="31.0-47.0! …" />     (its heights at its stations, from its part's
///                                                                      From; the gaps under it, metres along it: TrackNetwork.Gap)
///   </Grades>
///
/// in Grades/{tile}.xml beside its track file. A window's track (GradeWindowAt) is taken on the main thread for the worker, from the
/// tiles read in (it reads none itself: what's streamed is what's graded).
public sealed partial class TrackNetwork
{
    private const string GradeFolderName = "Grades";

    /// Each segment's heights as graded, by its id.
    private readonly Dictionary<int, double[]> _solved = [];

    /// Counts up whenever a window's grading changes any track's heights.
    public int GradeVersion { get; private set; }

    /// When each segment's solved heights last changed (a count of the heights taken in), by its id.
    private readonly Dictionary<int, int> _gradedAt = [];
    private int _gradings;

    /// Whether a segment's been graded as it is now.
    public bool Graded(TrackSegment segment) =>
        _solved.TryGetValue(segment.Id, out var solved) && solved.Length == GradeRules.Track.Intervals(segment.Part.Length) + 1;

    /// How far a segment's heights have to change for it to count (metres): less and the track and the ground under it are left be.
    private const double GradeChanged = 0.003;

    /// The track in a window of tiles round one, for the grading worker: every segment filed in the tiles round it (its inner tiles)
    /// and those in the tiles past them within GradeSolver.Margin of them (of those read in), each with its stations, the ground under the trackbed at
    /// them (groundAt: the route's metres), and its heights as graded now; the nodes at their ends; and the diamonds where they cross.
    /// Paved track's to lie with its rails level with the ground, or the surface over it (surfaceAt: its height at a place, if one's there).
    public GradeWindow GradeWindowAt(Tile centre, Func<double, double, double> groundAt, Func<double, double, double?>? surfaceAt = null)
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
                if (!_tileSegments.TryGetValue(tile, out var filed))
                    continue;
                var inner = Math.Abs(di) <= 1 && Math.Abs(dj) <= 1;
                foreach (var segment in filed)
                {
                    var part = segment.Part;
                    if (!inner && Math.Min(Outside(part.From), Math.Min(Outside(part.At(0.5)), Outside(part.To))) > GradeSolver.Margin)
                        continue;
                    var n = GradeRules.Track.Intervals(part.Length);
                    var points = new (double X, double Z)[n + 1];
                    var ground = new double[n + 1];
                    for (var k = 0; k <= n; k++)
                    {
                        points[k] = part.At((double)k / n);
                        ground[k] = groundAt(points[k].X, points[k].Z);
                    }

                    var fine = new double[n * GradeWindow.FineEach + 1];
                    for (var k = 0; k < fine.Length; k++)
                        if (k % GradeWindow.FineEach == 0)
                            fine[k] = ground[k / GradeWindow.FineEach];
                        else
                        {
                            var p = part.At((double)k / (fine.Length - 1));
                            fine[k] = groundAt(p.X, p.Z);
                        }

                    // (A building's own track follows its floor, or its concrete, not the ground.)
                    if (segment.Building != 0)
                    {
                        Array.Fill(ground, segment.From.Y);
                        Array.Fill(fine, segment.From.Y);
                    }

                    var paved = segment.Paved != Paving.None;
                    if (paved && segment.Building == 0)
                        ground = PavedHeights(part, n, fine, surfaceAt);

                    var (first, last) = EndsOf(segment);
                    var solved = _solved.TryGetValue(segment.Id, out var known) && known.Length == n + 1;
                    var now = solved ? (double[])known!.Clone() : [.. Enumerable.Range(0, n + 1).Select(k => NodeHeight(first) + (NodeHeight(last) - NodeHeight(first)) * k / n)];
                    nodes[first.Id] = new GradeWindow.Node(first.Y, first.Kind == NodeKind.Placed, first.Held);
                    nodes[last.Id] = new GradeWindow.Node(last.Y, last.Kind == NodeKind.Placed, last.Held);
                    segments.Add(new GradeWindow.Segment(segment.Id, part, inner, IsLeg(segment), first.Id, last.Id, points, ground, now, solved, fine, paved ? null : GroundLetGo(segment, n),
                        paved, segment.TrackType == "Main"));
                    ids.Add(segment.Id);
                }
            }

        var diamonds = _junctions.Values.Where(j => j.Kind == JunctionKind.Diamond && j.Crossing.Length == 2 && ids.Contains(j.Crossing[0]) && ids.Contains(j.Crossing[1]))
            .Select(j => new GradeWindow.Diamond(j.Crossing[0], j.Crossing[1], j.At)).ToArray();
        return new GradeWindow(centre, Version, [.. segments], nodes, diamonds, GradeRules.Track);
    }

    /// How far past a road's edge, along the track, the ground under a road crossing over it is let go: its embankment's slopes (metres).
    private const double EmbankmentReach = 30.0;

    /// Where along a segment (at each of its n + 1 stations) the ground over it isn't to be followed: through a tunnel set by hand, and
    /// under a road crossing over it, its embankment's slopes too (a road's fill isn't ground the track climbs onto; at a grade crossing
    /// it's at the track's height anyway). Null where it's all followed.
    private bool[]? GroundLetGo(TrackSegment segment, int n)
    {
        bool[]? letGo = null;
        void Let(double from, double to)
        {
            for (var k = Math.Max(0, (int)Math.Ceiling(from * n)); k <= Math.Min(n, (int)Math.Floor(to * n)); k++)
                (letGo ??= new bool[n + 1])[k] = true;
        }

        foreach (var bore in TunnelsOf(segment) ?? [])
            Let(Math.Min(bore.From, bore.To), Math.Max(bore.From, bore.To));
        var length = Math.Max(segment.Part.Length, 1e-6);
        foreach (var crossed in CrossedBy(segment))
            if (crossed.Road is not null)
            {
                var half = (crossed.Half + EmbankmentReach) / length;
                Let(crossed.T - half, crossed.T + half);
            }

        return letGo;
    }

    /// A window's grading taken in: each segment still there (the same part) given its heights where they've changed; the tiles whose
    /// track's heights changed saved with them, and returned.
    public HashSet<Tile> TakeGrades(GradeWindow window, Dictionary<int, double[]> solved)
    {
        var changed = new HashSet<Tile>();
        var parts = window.Segments.ToDictionary(s => s.Id, s => s.Part);
        foreach (var (id, exact) in solved)
        {
            // (To the millimetre, as they're saved: read again, the ground's shaped to the very same heights.)
            var heights = Array.ConvertAll(exact, h => Math.Round(h, 3));
            if (!_segments.TryGetValue(id, out var segment) || !ReferenceEquals(segment.Part, parts[id]) ||
                heights.Length != GradeRules.Track.Intervals(segment.Part.Length) + 1)
                continue;
            if (_solved.TryGetValue(id, out var had) && had.Length == heights.Length && !heights.Where((h, k) => Math.Abs(h - had[k]) > GradeChanged).Any())
                continue;
            _solved[id] = heights;
            _gradedAt[id] = ++_gradings;
            changed.Add(segment.Tile);
        }

        if (changed.Count == 0)
            return changed;
        GradeVersion++;
        Changed.Touch(changed);
        foreach (var tile in changed)
            SaveGrades(tile);
        return changed;
    }

    /// Where a tile's grades are saved: Grades/{tile}.xml beside its track file.
    private string GradeFileOf(Tile tile) => FileOf(tile, GradeFolderName);

    /// The grades file beside a track file.
    private static string GradeFileBeside(string trackFile) =>
        Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(trackFile)!)!, GradeFolderName, Path.GetFileName(trackFile));

    /// A tile's grades written again, in the background: every segment filed in it that's been graded.
    private void SaveGrades(Tile tile)
    {
        if (!_tileSegments.TryGetValue(tile, out var filed))
            return;
        var c = CultureInfo.InvariantCulture;
        var text = new StringBuilder();
        text.Append("<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n");
        text.Append(c, $"<Grades Tile=\"{TileFiles.NameOf(tile)}\">\r\n");
        foreach (var segment in filed.OrderBy(s => s.Id))
            if (_solved.TryGetValue(segment.Id, out var heights))
            {
                var gaps = _gaps.TryGetValue(segment.Id, out var found) && found.Saved ? $" Gaps=\"{string.Join(' ', found.Gaps.Select(g => g.Text))}\"" : "";
                text.Append(c, $"  <Segment Id=\"{segment.Id}\" Heights=\"{string.Join(' ', heights.Select(h => h.ToString("0.000", c)))}\"{gaps} />\r\n");
            }


        text.Append("</Grades>\r\n");
        Write(GradeFileOf(tile), text.ToString());
    }

    /// A tile's grades read (none where there's no file, or it can't be read).
    private static Dictionary<int, (double[] Heights, Gap[]? Gaps)> ReadGrades(string? trackFile)
    {
        var grades = new Dictionary<int, (double[] Heights, Gap[]? Gaps)>();
        if (trackFile is null || GradeFileBeside(trackFile) is not { } file || !File.Exists(file))
            return grades;
        try
        {
            var c = CultureInfo.InvariantCulture;
            foreach (var e in XDocument.Load(file).Root!.Elements("Segment"))
                grades[(int)e.Attribute("Id")!] = ([.. ((string)e.Attribute("Heights")!).Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(v => double.Parse(v, c))],
                    ((string?)e.Attribute("Gaps"))?.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(Gap.Of).ToArray());
        }
        catch (Exception e) when (e is IOException or FormatException or UnauthorizedAccessException or System.Xml.XmlException or NullReferenceException)
        {
            grades.Clear();
        }

        return grades;
    }
}
