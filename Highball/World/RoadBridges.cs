namespace Highball.World;

/// A road bridge as it's built (BridgeMeshes.Roads): its object, its road's middle from one end to the other a metre a step (each place
/// at the road's height there, its surface), how far either side of it the road's paved (its section's outer edge), and its piers
/// (shares of the way from its first end to its last).
public sealed record RoadDeck(RouteObject Object, List<(double X, double Y, double Z)> Points, double Half, double[] Piers);

/// The roads' bridges: a Bridge object of the road model (RoadBridgeModel), its ends on a road, its Y the height it holds the road's
/// surface at between them: over track, high enough that what's under its girders is 23 ft over the rail out to 8 ft either side of the
/// track's middle (Illinois 92 IAC 1500.160). The road's graded up to it and down from it no steeper than the road's steepest grade
/// (RoadLeast); the ground under it's left as it is (RoadBridged); and it's built as the girder bridge is, with a road deck (RoadDecksIn).
/// A road over a tunnel's graded up over it the same way: its surface no lower than the fill over the tunnel's top (RoadLeast).
/// Worked out from the route's track and roads (RouteWorld.RoadBridges).
public sealed class RoadBridges(TrackNetwork Track, RoadNetwork Roads)
{
    public const string RoadBridgeModel = "road";

    /// How far a road bridge's road's middle can be from the line between its ends and be on it; how far past its ends its road's graded
    /// up to it at most; how far past the track under it its ends are made; how far its piers stand clear of a track's middle.
    private const double OnRoadBridge = 3.0, RampReach = 400.0, RoadBridgePast = 8.0, PierClear = TrackTunnel.SideClear + 1.5;

    /// How far under a road bridge's surface the foot of its girders is (BridgeMeshes.Roads: its deck and girders).
    public const double RoadBridgeBelow = 1.95;

    public static bool IsRoadBridge(RouteObject o) => o.Kind == ObjectKind.Bridge && o.Model == RoadBridgeModel;

    /// How far a place is from a road bridge's line between its ends, and how far along it (0 at its first end, 1 at its last).
    private static (double Distance, double Along) OffBridge(RouteObject o, (double X, double Z) p)
    {
        var (dx, dz) = (o.EndX - o.X, o.EndZ - o.Z);
        var length = Math.Max(dx * dx + dz * dz, 1e-9);
        var along = ((p.X - o.X) * dx + (p.Z - o.Z) * dz) / length;
        var t = Math.Clamp(along, 0.0, 1.0);
        var (fx, fz) = (o.X + dx * t - p.X, o.Z + dz * t - p.Z);
        return (Math.Sqrt(fx * fx + fz * fz), along);
    }

    /// The roads that cross over a stretch of track (along a run, from one place to another: a tunnel's), as far either side of it as a
    /// tunnel's side is, and a little: to be graded again when a tunnel's set, moved or taken away there.
    public HashSet<RoadSegment> RoadsOver(TrackBridge run, double from, double to)
    {
        var crossing = new HashSet<RoadSegment>();
        var reach = TrackTunnel.BoxSideClear + TrackTunnel.SideClear + Trackbed.Lining + 2.0;
        var steps = Math.Max(1, (int)Math.Ceiling(Math.Abs(to - from) / 2.0));
        for (var k = 0; k <= steps; k++)
        {
            var at = run.Point(Track, from + (to - from) * k / steps).At;
            var tile = Tiles.Under(at);
            for (var dj = -1; dj <= 1; dj++)
                for (var di = -1; di <= 1; di++)
                    if (Roads.TileSegments.TryGetValue(new Tile(tile.I + di, tile.J + dj), out var near))
                        foreach (var road in near)
                            if (!crossing.Contains(road) && road.Part.DistanceTo(at) <= reach)
                                crossing.Add(road);
        }

        return crossing;
    }

    /// The road bridges filed in a tile and the tiles round it.
    private List<RouteObject> RoadBridgesNear(Tile tile)
    {
        var found = new List<RouteObject>();
        for (var dj = -1; dj <= 1; dj++)
            for (var di = -1; di <= 1; di++)
                if (Track.TileObjects.TryGetValue(new Tile(tile.I + di, tile.J + dj), out var objects))
                    found.AddRange(objects.Values.Where(IsRoadBridge));
        return found;
    }

    /// The road a road bridge's on: the piece under its first end, and on from it through nodes where only two pieces meet, as far as
    /// RampReach past it.
    public HashSet<RoadSegment> RoadOf(RouteObject bridge)
    {
        var road = new HashSet<RoadSegment>();
        if (Roads.SegmentsNear((bridge.X, bridge.Z), OnRoadBridge).OrderBy(s => s.Part.DistanceTo((bridge.X, bridge.Z))).FirstOrDefault() is not { } first)
            return road;
        var reach = RampReach + Math.Sqrt((bridge.EndX - bridge.X) * (bridge.EndX - bridge.X) + (bridge.EndZ - bridge.Z) * (bridge.EndZ - bridge.Z));
        var queue = new Queue<(RoadSegment, double)>([(first, 0.0)]);
        road.Add(first);
        while (queue.Count > 0)
        {
            var (segment, so) = queue.Dequeue();
            var on = so + segment.Part.Length;
            if (on > reach)
                continue;
            foreach (var node in (ReadOnlySpan<RoadNode>)[segment.From, segment.To])
                if (node.Segments.Count == 2 && node.Segments.Find(s => s != segment) is { } next && road.Add(next))
                    queue.Enqueue((next, on));
        }

        return road;
    }

    /// The least heights a road piece's to be graded to at evenly spaced places along it (so many), for the road bridges on its road: each
    /// one's height over its length, less the road's steepest grade a metre away from it. Null where there are none.
    /// The least heights a road's to be at, so many evenly along it, over the tunnels it crosses (null if it crosses none): no lower
    /// than the fill over a tunnel's top (Trackbed.Cover over it) where it's over it, held a station on, then down along the road no
    /// steeper than its steepest (along it, not straight out from the tunnel: a road crossing it at a slant would otherwise be held up
    /// far past it, wherever the ground falls away more steeply than that).
    public double[]? TunnelLeast(RoadSegment segment, int count)
    {
        double[]? least = null;
        var step = count > 1 ? segment.Part.Length / (count - 1) : 0.0;
        foreach (var tunnel in Track.TunnelsNear(segment.Tile))
        {
            var over = new List<(int K, double Height)>();
            for (var k = 0; k < count; k++)
            {
                var p = segment.Part.At(count == 1 ? 0.5 : k / (double)(count - 1));
                var (s, _, left) = tunnel.Along.Nearest(p);
                var across = Math.Max(Math.Abs(left - tunnel.Middle) - tunnel.BoreHalf - Trackbed.Lining, 0.0);
                var beyond = Math.Max(Math.Max(tunnel.Along.From - s, s - tunnel.Along.To), 0.0);
                // (Its stations a spacing apart: one within half that of the tunnel's sides is over it.)
                if (Math.Sqrt(across * across + beyond * beyond) <= GradeRules.Roads.Spacing * 0.5)
                    over.Add((k, tunnel.Along.Point(Track, Math.Clamp(s, tunnel.Along.From, tunnel.Along.To)).Height + tunnel.Top + Trackbed.Cover));
            }

            if (over.Count == 0)
                continue;
            least ??= Enumerable.Repeat(double.MinValue, count).ToArray();
            for (var k = 0; k < count; k++)
                foreach (var (c, height) in over)
                    least[k] = Math.Max(least[k], height - Math.Max(Math.Abs(k - c) * step - GradeRules.Roads.Spacing, 0.0) * GradeRules.Roads.MaxGrade);
        }

        return least;
    }

    public Func<RoadSegment, int, double[]?> RoadLeast() => (segment, count) =>
    {
        double[]? least = null;
        if (TunnelLeast(segment, count) is { } over)
            least = over;

        foreach (var bridge in RoadBridgesNear(segment.Tile))
        {
            if (!RoadOf(bridge).Contains(segment))
                continue;
            least ??= Enumerable.Repeat(double.MinValue, count).ToArray();
            for (var k = 0; k < count; k++)
            {
                var p = segment.Part.At(count == 1 ? 0.5 : k / (double)(count - 1));
                var (distance, along) = OffBridge(bridge, p);
                // (Held at its height a station past its ends, so the road's level all across it between its stations.)
                var away = along is >= 0.0 and <= 1.0 && distance <= OnRoadBridge ? 0.0 : Math.Max(distance - GradeRules.Roads.Spacing, 0.0);
                least[k] = Math.Max(least[k], bridge.Y - away * GradeRules.Roads.MaxGrade);
            }
        }

        return least;
    };

    /// The stretches of a road piece its road's bridges carry (shares of the way along it), or null where there are none.
    public (double From, double To)[]? RoadBridged(RoadSegment segment)
    {
        List<(double, double)>? stretches = null;
        foreach (var bridge in RoadBridgesNear(segment.Tile))
        {
            if (!RoadOf(bridge).Contains(segment))
                continue;
            var steps = Math.Max(1, (int)Math.Ceiling(segment.Part.Length));
            double? start = null;
            for (var k = 0; k <= steps; k++)
            {
                var t = k / (double)steps;
                var (distance, along) = OffBridge(bridge, segment.Part.At(t));
                var on = along is >= 0.0 and <= 1.0 && distance <= OnRoadBridge;
                if (on)
                    start ??= t;
                else if (start is { } s)
                {
                    (stretches ??= []).Add((s, (k - 1) / (double)steps));
                    start = null;
                }
            }

            if (start is { } open)
                (stretches ??= []).Add((open, 1.0));
        }

        return stretches?.ToArray();
    }

    /// The road bridge a road piece's on, if it's on one.
    public RouteObject? RoadBridgeOver(RoadSegment segment)
    {
        foreach (var bridge in RoadBridgesNear(segment.Tile))
            if (RoadOf(bridge).Contains(segment) &&
                Enumerable.Range(0, 33).Select(k => OffBridge(bridge, segment.Part.At(k / 32.0))).Any(o => o.Along is >= 0.0 and <= 1.0 && o.Distance <= OnRoadBridge))
                return bridge;
        return null;
    }

    /// The road bridges filed in a tile, laid out to be built: each one's road a metre a step from end to end at its height, its piers
    /// evenly no more than TrackNetwork.BridgeSpanMost apart, each moved clear of any track under it.
    public List<RoadDeck> RoadDecksIn(Tile tile)
    {
        var decks = new List<RoadDeck>();
        if (!Track.TileObjects.TryGetValue(tile, out var objects))
            return decks;
        foreach (var bridge in objects.Values.Where(IsRoadBridge))
        {
            var points = new List<(double Along, double X, double Y, double Z)>();
            var half = 0.0;
            foreach (var segment in RoadOf(bridge))
            {
                var heights = RoadNetwork.HeightsFor(segment);
                var steps = Math.Max(1, (int)Math.Ceiling(segment.Part.Length));
                for (var k = 0; k <= steps; k++)
                {
                    var t = k / (double)steps;
                    var at = segment.Part.At(t);
                    var (distance, along) = OffBridge(bridge, at);
                    if (along is < 0.0 or > 1.0 || distance > OnRoadBridge)
                        continue;
                    points.Add((along, at.X, RoadNetwork.HeightAlong(heights, t), at.Z));
                    half = Math.Max(half, segment.Section.Outer);
                }
            }

            if (points.Count < 2)
                continue;
            points.Sort((a, b) => a.Along.CompareTo(b.Along));
            var length = Math.Sqrt((bridge.EndX - bridge.X) * (bridge.EndX - bridge.X) + (bridge.EndZ - bridge.Z) * (bridge.EndZ - bridge.Z));
            var spans = Math.Max(1, (int)Math.Ceiling(length / TrackNetwork.BridgeSpanMost));
            var piers = new List<double>();
            for (var k = 1; k < spans; k++)
            {
                var share = k / (double)spans;
                // (Moved a metre at a time either way till it's clear of the track, no further than halfway to its neighbours.)
                var room = 0.5 / spans;
                for (var step = 0; step * 1.0 / length <= room; step++)
                {
                    var clear = Array.Find([share + step / length, share - step / length], s => TrackClearAt(bridge, s, half));
                    if (clear != 0.0)
                    {
                        piers.Add(clear);
                        break;
                    }
                }
            }

            decks.Add(new RoadDeck(bridge, [.. points.Select(p => (p.X, p.Y, p.Z))], half, [.. piers]));
        }

        return decks;
    }

    /// Whether a pier so far along a road bridge (a share of the way) stands clear of every track under it, as wide as the road.
    private bool TrackClearAt(RouteObject bridge, double share, double half)
    {
        var at = (bridge.X + (bridge.EndX - bridge.X) * share, bridge.Z + (bridge.EndZ - bridge.Z) * share);
        return Track.SegmentsNear(at, half + PierClear).Count == 0;
    }

    /// Where a road bridge's to be made on a piece of road: over the track it crosses (and RoadBridgePast either side), or the whole
    /// piece where it crosses none; and the height it holds the road's surface at (its highest now, or what clears the track under it).
    public ((double X, double Z) From, (double X, double Z) To, double Height) RoadBridgeOn(RoadSegment segment)
    {
        var part = segment.Part;
        var half = segment.Section.Outer;
        var heights = RoadNetwork.HeightsFor(segment);
        var steps = Math.Max(1, (int)Math.Ceiling(part.Length));
        var height = double.MinValue;
        (double First, double Last)? over = null;
        for (var k = 0; k <= steps; k++)
        {
            var t = k / (double)steps;
            var at = part.At(t);
            foreach (var track in Track.SegmentsNear(at, half + TrackTunnel.SideClear))
            {
                var rail = Track.ProfileOf(track).HeightAt(track.Part.NearestShare(at)) + TrackMesh.RailTop;
                height = Math.Max(height, rail + TrackTunnel.Clear + RoadBridgeBelow);
                over = over is { } o ? (o.First, t) : (t, t);
            }
        }

        var (from, to) = over is { } stretch
            ? (Math.Max(stretch.First - RoadBridgePast / part.Length, 0.0), Math.Min(stretch.Last + RoadBridgePast / part.Length, 1.0))
            : (0.0, 1.0);
        for (var k = 0; k <= steps; k++)
            if (k / (double)steps is var t && t >= from && t <= to)
                height = Math.Max(height, RoadNetwork.HeightAlong(heights, t));
        return (part.At(from), part.At(to), height);
    }
}
