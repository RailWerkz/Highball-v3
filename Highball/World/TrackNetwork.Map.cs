namespace Highball.World;

/// What the map (RouteMap) shows of a tile: its track, each segment's line with its name and kind; its main track again, simplified, for
/// when it's seen from far off; its controlled switches, its signals and its mileposts. The route's metres.
public sealed record TrackSketch(List<SketchLine> Lines, List<SketchLine> Coarse, List<(string Text, double X, double Z)> Switches,
    List<(int Id, bool Controlled, double X, double Z)> Signals, List<(string Text, double X, double Z)> Mileposts);

public sealed record SketchLine(string Name, string Type, (double X, double Z)[] Points);

public sealed partial class TrackNetwork
{
    /// How far apart a tile's simplified lines' points are at least (metres).
    private const double CoarseStep = 150.0;

    /// Whether a tile has anything filed.
    public bool IsFiled(Tile tile) => _files.ContainsKey(tile) || _junctionFiles.ContainsKey(tile) || _signalFiles.ContainsKey(tile) || _objectFiles.ContainsKey(tile) ||
                                          _bridgeFiles.ContainsKey(tile) || _tunnelFiles.ContainsKey(tile);

    /// The tiles with track filed.
    public IReadOnlyCollection<Tile> TrackTiles => _files.Keys;

    /// A tile sketched from its files, read and let go again (a copy that's only for reading them, on a worker).
    public TrackSketch ReadSketch(Tile tile)
    {
        EnsureLoaded(tile);
        // (A signal on the tile's edge can stand at a joint filed in the next.)
        if (_tileSignals.TryGetValue(tile, out var signals) && signals.Values.Any(s => !_nodes.ContainsKey(s.Joint)))
            SegmentsNear(tile);
        var sketch = SketchOf(tile);
        foreach (var read in _loadedTiles.ToList())
            LetGo(read);
        return sketch;
    }

    /// A tile that's read in sketched.
    public TrackSketch SketchOf(Tile tile)
    {
        var lines = new List<SketchLine>();
        if (_tileSegments.TryGetValue(tile, out var segments))
            foreach (var segment in segments)
            {
                var steps = segment.Part.Curve || segment.Part.Spiral ? Math.Clamp((int)(segment.Part.Length / 20.0), 2, 24) : 1;
                var points = new (double, double)[steps + 1];
                for (var k = 0; k <= steps; k++)
                {
                    var p = segment.Part.At((double)k / steps);
                    points[k] = (p.X, p.Z);
                }

                lines.Add(new SketchLine(segment.Name ?? "", segment.TrackType, points));
            }

        var switches = new List<(string, double, double)>();
        if (_tileJunctions.TryGetValue(tile, out var junctions))
            foreach (var junction in junctions.Values)
                if (junction.Controlled && junction.Kind != JunctionKind.Diamond)
                {
                    var (x, z) = junction.Points.Length > 0 && _nodes.TryGetValue(junction.Points[0], out var points) ? (points.X, points.Z) : junction.At;
                    switches.Add((junction.Name is { Length: > 0 } name ? name : $"J{junction.Id}", x, z));
                }

        var shown = new List<(int, bool, double, double)>();
        if (_tileSignals.TryGetValue(tile, out var signals))
            foreach (var signal in signals.Values)
                if (_nodes.TryGetValue(signal.Joint, out var joint))
                    shown.Add((signal.Id, signal.Kind == SignalKind.Controlled, joint.X, joint.Z));

        var mileposts = new List<(string, double, double)>();
        if (_tileObjects.TryGetValue(tile, out var objects))
            foreach (var sign in objects.Values)
                if (sign is { Kind: ObjectKind.Sign, Model: SignMeshes.Milepost } && sign.Text.Trim() is { Length: > 0 } text)
                    mileposts.Add(($"MP {text.Replace('\n', ' ')}", sign.X, sign.Z));
        return new TrackSketch(lines, CoarseOf(lines), switches, shown, mileposts);
    }

    /// A tile's main and branch lines, those of one name that run on from each other one, their points thinned.
    private static List<SketchLine> CoarseOf(List<SketchLine> lines)
    {
        static (long, long) Key((double X, double Z) p) => ((long)Math.Round(p.X * 20.0), (long)Math.Round(p.Z * 20.0));
        // (Straight on, never back on itself at a switch.)
        static bool RunsOn(List<(double X, double Z)> points, SketchLine line)
        {
            var (end, before) = (points[^1], points[^2]);
            var after = Key(line.Points[0]) == Key(end) ? line.Points[1] : line.Points[^2];
            return (end.X - before.X) * (after.X - end.X) + (end.Z - before.Z) * (after.Z - end.Z) > 0.0;
        }

        var left = lines.Where(l => l.Type is "Main" or "Branch").ToList();
        var ends = new Dictionary<(long, long), List<SketchLine>>();
        foreach (var line in left)
            foreach (var end in ((double, double)[])[line.Points[0], line.Points[^1]])
            {
                if (!ends.TryGetValue(Key(end), out var at))
                    ends[Key(end)] = at = [];
                at.Add(line);
            }

        var used = new HashSet<SketchLine>(ReferenceEqualityComparer.Instance);
        var coarse = new List<SketchLine>();
        foreach (var first in left)
        {
            if (!used.Add(first))
                continue;
            var points = first.Points.ToList();
            for (var way = 0; way < 2; way++)
            {
                while (ends[Key(points[^1])].Find(l => l.Name == first.Name && !used.Contains(l) && RunsOn(points, l)) is { } next)
                {
                    used.Add(next);
                    points.AddRange(Key(next.Points[0]) == Key(points[^1]) ? next.Points.Skip(1) : next.Points.Reverse().Skip(1));
                }

                points.Reverse();
            }

            var kept = new List<(double X, double Z)> { points[0] };
            for (var k = 1; k < points.Count; k++)
            {
                var (dx, dz) = (points[k].X - kept[^1].X, points[k].Z - kept[^1].Z);
                if (k == points.Count - 1 || dx * dx + dz * dz > CoarseStep * CoarseStep)
                    kept.Add(points[k]);
            }

            coarse.Add(new SketchLine(first.Name, first.Type, [.. kept]));
        }

        return coarse;
    }
}
