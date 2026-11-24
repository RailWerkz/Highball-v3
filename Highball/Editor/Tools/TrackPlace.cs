namespace Highball.Editor.Tools;

/// A place on a track: its line, the stretch (from point Index to the next), how far along that stretch, and where.
public readonly record struct OnTrack(Way Way, int Index, double T, RoutePoint At);

/// Finding track under the pointer, and working along a line of it by distance: what the prefabs and the Siding tool lay onto.
public static class TrackPlace
{
    /// The track nearest a place within reach (metres), of the lines shown; one of the lines left out, if given.
    public static OnTrack? Near(EditorContext editor, RoutePoint p, double reach, long? not = null)
    {
        var route = editor.Route;
        var size = route.Info.CellSize;
        var (ci, cj) = ((int)Math.Floor(p.East / size), (int)Math.Floor(p.North / size));
        OnTrack? best = null;
        var bestDistance = reach;
        for (var j = cj - 2; j <= cj + 2; j++)
        for (var i = ci - 2; i <= ci + 2; i++)
        {
            if (!route.Cells.TryGetValue(new CellKey(i, j), out var cell))
                continue;
            foreach (var way in cell.Ways.Values)
            {
                if (!way.Rail || way.Id == not || way.Nodes.Length < 2 || way.Lat.Length != way.Nodes.Length || !editor.Shown(way))
                    continue;
                var last = route.Projection.Forward(new GeoPoint(way.Lat[0], way.Lon[0]));
                for (var k = 1; k < way.Nodes.Length; k++)
                {
                    var next = route.Projection.Forward(new GeoPoint(way.Lat[k], way.Lon[k]));
                    var (dx, dy) = (next.East - last.East, next.North - last.North);
                    var lengthSquared = dx * dx + dy * dy;
                    var t = lengthSquared < 1e-9 ? 0.0 : Math.Clamp(((p.East - last.East) * dx + (p.North - last.North) * dy) / lengthSquared, 0.0, 1.0);
                    var at = new RoutePoint(last.East + dx * t, last.North + dy * t);
                    var d = Math.Sqrt((at.East - p.East) * (at.East - p.East) + (at.North - p.North) * (at.North - p.North));
                    if (d < bestDistance)
                        (best, bestDistance) = (new OnTrack(way, k - 1, t, at), d);
                    last = next;
                }
            }
        }

        return best;
    }

    /// A line of track's points and how far along it each is.
    public sealed class Line
    {
        public required Way Way { get; init; }
        public required List<RoutePoint> Points { get; init; }
        public required double[] Along { get; init; }
        public double Length => Along[^1];

        /// How far along the line a place on it is.
        public double S(OnTrack on) => Along[on.Index] + (Along[on.Index + 1] - Along[on.Index]) * on.T;

        /// Where s along the line is, and which way the line runs there (east, north).
        public (RoutePoint At, double E, double N) At(double s)
        {
            s = Math.Clamp(s, 0.0, Length);
            var found = Array.BinarySearch(Along, s);
            var k = Math.Clamp(found >= 0 ? found : ~found - 1, 0, Points.Count - 2);
            var (a, b) = (Points[k], Points[k + 1]);
            var span = Math.Max(Along[k + 1] - Along[k], 1e-9);
            var t = (s - Along[k]) / span;
            return (new RoutePoint(a.East + (b.East - a.East) * t, a.North + (b.North - a.North) * t), (b.East - a.East) / span, (b.North - a.North) / span);
        }
    }

    public static Line Of(RouteState route, Way way)
    {
        var points = Enumerable.Range(0, way.Nodes.Length).Select(i => route.Projection.Forward(new GeoPoint(way.Lat[i], way.Lon[i]))).ToList();
        var along = new double[points.Count];
        for (var i = 1; i < points.Count; i++)
            along[i] = along[i - 1] + Math.Sqrt(Math.Pow(points[i].East - points[i - 1].East, 2) + Math.Pow(points[i].North - points[i - 1].North, 2));
        return new Line { Way = way, Points = points, Along = along };
    }

    /// The line with points put in at these distances along it (a point of its own within half a metre is taken instead), and each
    /// one's node and place. New nodes take ids from next down.
    public static (Way Way, (long Node, double Lat, double Lon)[] At) Insert(RouteState route, Line line, IReadOnlyList<double> at, ref long next)
    {
        var way = line.Way;
        var (nodes, lats, lons, along) = (way.Nodes.ToList(), way.Lat.ToList(), way.Lon.ToList(), line.Along.ToList());
        var result = new (long, double, double)[at.Count];
        foreach (var i in Enumerable.Range(0, at.Count).OrderBy(i => at[i]))
        {
            var s = at[i];
            var nearest = Enumerable.Range(0, along.Count).MinBy(k => Math.Abs(along[k] - s));
            if (Math.Abs(along[nearest] - s) < 0.5)
            {
                result[i] = (nodes[nearest], lats[nearest], lons[nearest]);
                continue;
            }

            var g = route.Projection.Inverse(line.At(s).At);
            var k = along.FindIndex(a => a > s);
            var id = next - 1;
            next--;
            nodes.Insert(k, id);
            lats.Insert(k, g.Lat);
            lons.Insert(k, g.Lon);
            along.Insert(k, s);
            result[i] = (id, g.Lat, g.Lon);
        }

        return (way with { Nodes = [.. nodes], Lat = [.. lats], Lon = [.. lons] }, result);
    }

    /// The tags of track laid by hand.
    public static SortedDictionary<string, string> LaidTags() => new(StringComparer.Ordinal)
    {
        ["railway"] = "rail",
        ["highball:edited"] = "yes",
        ["highball:exact"] = "yes",
    };

    /// A new line through these points from the first node given (and to the last, if given), its other nodes new from next down.
    public static Way Through(RouteState route, IReadOnlyList<RoutePoint> points, (long Node, double Lat, double Lon) first,
        (long Node, double Lat, double Lon)? last, ref long next)
    {
        var n = points.Count;
        var (nodes, lats, lons) = (new long[n], new double[n], new double[n]);
        (nodes[0], lats[0], lons[0]) = first;
        for (var i = 1; i < n; i++)
        {
            var g = route.Projection.Inverse(points[i]);
            (nodes[i], lats[i], lons[i]) = (--next, g.Lat, g.Lon);
        }

        if (last is { } end)
            (nodes[n - 1], lats[n - 1], lons[n - 1]) = end;
        return new Way(--next, true, 0, nodes, lats, lons, LaidTags());
    }
}
