namespace Highball.World;

/// A road bridge as it's built (BridgeMeshes.Roads): its object (none for one over a gap, found), its road's middle from one end to the
/// other a metre a step (each place at the road's height there, its surface), how far either side of it the road's paved (its section's
/// outer edge), and its piers (shares of the way from its first end to its last).
public sealed record RoadDeck(RouteObject? Object, List<(double X, double Y, double Z)> Points, double Half, double[] Piers);

/// The roads' bridges: a Bridge object of the road model (RoadBridgeModel), its ends on a road, its Y the height it holds the road's
/// surface at between them: over track, high enough that what's under its girders is 23 ft over the rail out to 8 ft either side of the
/// track's middle (Illinois 92 IAC 1500.160). The road's graded up to it and down from it no steeper than the road's steepest grade
/// (RoadLeast); the ground under it's left as it is (RoadBridged); and it's built as the girder bridge is, with a road deck (RoadDecksIn).
/// A road over a tunnel's graded up over it the same way: its surface no lower than the fill over the tunnel's top (RoadLeast).
/// And a road carried over a gap as it's graded (GradeRules.Roads) is bridged as the track is (GapsOn): wherever it stands more than
/// TrackNetwork.BridgeAbove over the ground under its middle and both its edges, gaps within TrackNetwork.BridgeGap of each other one,
/// on through nodes where only two pieces meet, none shorter than TrackNetwork.BridgeLeast; found, not set (no object), its ground left
/// as it is and built as the others are.
/// Worked out from the route's track and roads (RouteWorld.RoadBridges).
public sealed class RoadBridges(TrackNetwork Track, RoadNetwork Roads)
{
    public const string RoadBridgeModel = "road";

    /// How far a road bridge's road's middle can be from the line between its ends and be on it; how far past its ends its road's graded
    /// up to it at most; how far past the track under it its ends are made; how far its piers stand clear of a track's middle.
    private const double OnRoadBridge = 3.0, RampReach = 400.0, RoadBridgePast = 8.0, PierClear = TrackTunnel.SideClear + 1.5;

    /// How far under a road bridge's surface the foot of its girders is (BridgeMeshes.Roads: its deck and girders).
    public const double RoadBridgeBelow = 1.95;

    /// How high over the rail a road crossing track has to come to be carried over it on a bridge, not cross it (metres).
    public const double OverTrack = 4.5;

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
                var beyond = Math.Max(Math.Max(tunnel.PortalAt(false, left) - s, s - tunnel.PortalAt(true, left)), 0.0);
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

    /// The least heights a road's to be at, so many evenly along it, over what it's carried over found (none if nothing): the tunnels
    /// it crosses (TunnelLeast) and the track it passes over (TrackLeast), the higher of the two.
    public double[]? HeldLeast(RoadSegment segment, int count)
    {
        var (tunnels, track) = (TunnelLeast(segment, count), TrackLeast(segment, count));
        return tunnels is null ? track : track is null ? tunnels : [.. tunnels.Zip(track, Math.Max)];
    }

    /// The least heights a road's to be at, so many evenly along it, over the track it passes over (null if it passes over none): where,
    /// as it's graded now, it stands OverTrack or more over the rail within its half width and TrackTunnel.SideClear of a track's middle
    /// (not in a tunnel), high enough that what's under its girders clears the rail by TrackTunnel.Clear, held a station on, then down
    /// along the road no steeper than its steepest.
    public double[]? TrackLeast(RoadSegment segment, int count)
    {
        var heights = RoadNetwork.HeightsFor(segment);
        var step = count > 1 ? segment.Part.Length / (count - 1) : 0.0;
        var reach = segment.Section.Outer + TrackTunnel.SideClear;
        var over = new List<(int K, double Height)>();
        var tracks = TrackStretches(segment, reach);
        if (tracks.Count == 0)
            return null;
        for (var k = 0; k < count; k++)
        {
            var t = count == 1 ? 0.5 : k / (double)(count - 1);
            var p = segment.Part.At(t);
            var height = RoadNetwork.HeightAlong(heights, t);
            foreach (var (track, from, to) in tracks)
            {
                if (t < from || t > to)
                    continue;
                var share = track.Part.NearestShare(p);
                var foot = track.Part.At(share);
                if ((p.X - foot.X) * (p.X - foot.X) + (p.Z - foot.Z) * (p.Z - foot.Z) > reach * reach)
                    continue;
                var rail = Track.ProfileOf(track).HeightAt(share) + TrackMesh.RailTop;
                if (height - rail >= OverTrack && !Track.InTunnel(foot))
                    over.Add((k, rail + TrackTunnel.Clear + RoadBridgeBelow));
            }
        }

        if (over.Count == 0)
            return null;
        var least = Enumerable.Repeat(double.MinValue, count).ToArray();
        for (var k = 0; k < count; k++)
            foreach (var (c, height) in over)
                least[k] = Math.Max(least[k], height - Math.Max(Math.Abs(k - c) * step - GradeRules.Roads.Spacing, 0.0) * GradeRules.Roads.MaxGrade);
        return least;
    }

    /// The track near a road piece, each with the stretch of the piece within so far of it (shares of the way along it, from a look
    /// every StretchStep, widened by one either way): so a place on it need only be measured against the track near it there.
    private List<(TrackSegment Track, double From, double To)> TrackStretches(RoadSegment segment, double reach)
    {
        var part = segment.Part;
        var found = new List<(TrackSegment, double, double)>();
        var near = Track.SegmentsNear(part.At(0.5), part.Length * 0.5 + reach);
        if (near.Count == 0)
            return found;
        var looks = Math.Max(1, (int)Math.Ceiling(part.Length / StretchStep));
        var points = Enumerable.Range(0, looks + 1).Select(k => part.At(k / (double)looks)).ToArray();
        foreach (var track in near)
        {
            int? first = null, last = null;
            for (var k = 0; k <= looks; k++)
                if (track.Part.DistanceTo(points[k]) <= reach + StretchStep)
                    (first, last) = (first ?? k, k);
            if (first is { } a && last is { } b)
                found.Add((track, Math.Max(a - 1, 0) / (double)looks, Math.Min(b + 1, looks) / (double)looks));
        }

        return found;
    }

    /// How far apart a road piece's looks for the track near it are (metres).
    private const double StretchStep = 10.0;

    public Func<RoadSegment, int, double[]?> RoadLeast() => (segment, count) =>
    {
        double[]? least = null;
        if (HeldLeast(segment, count) is { } over)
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

    /// The stretches of a road piece bridged (shares of the way along it): those its road's bridges carry, and those over a gap
    /// (GapDecks; groundAt: the ground as it lies, the route's metres, NaN where it's not in); or null where there are none.
    public (double From, double To)[]? RoadBridged(RoadSegment segment, Func<double, double, double> groundAt)
    {
        var set = SetBridged(segment);
        var found = new Dictionary<RoadSegment, List<(double From, double To)>>();
        List<(double, double)>? stretches = set is null ? null : [.. set];
        foreach (var deck in GapDecks([segment], groundAt, found))
            foreach (var (piece, from, to) in deck)
                if (piece == segment)
                    (stretches ??= []).Add((from, to));
        return stretches?.ToArray();
    }

    /// The stretches of a road piece its road's bridges carry (shares of the way along it), or null where there are none.
    private (double From, double To)[]? SetBridged(RoadSegment segment)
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
    /// (PiersOf); and those over gaps (GapDecks) whose
    /// middle's in it (groundAt: the ground as it lies, the route's metres, NaN where it's not in).
    public List<RoadDeck> RoadDecksIn(Tile tile, Func<double, double, double> groundAt)
    {
        var decks = new List<RoadDeck>();
        var near = new List<RoadSegment>();
        for (var dj = -1; dj <= 1; dj++)
            for (var di = -1; di <= 1; di++)
                if (Roads.TileSegments.TryGetValue(new Tile(tile.I + di, tile.J + dj), out var pieces))
                    near.AddRange(pieces);
        foreach (var deck in GapDecks(near, groundAt, []))
        {
            var points = new List<(double X, double Y, double Z)>();
            foreach (var (piece, from, to) in deck)
            {
                var heights = RoadNetwork.HeightsFor(piece);
                var steps = Math.Max(1, (int)Math.Ceiling(Math.Abs(to - from) * piece.Part.Length));
                for (var k = points.Count == 0 ? 0 : 1; k <= steps; k++)
                {
                    var t = from + (to - from) * k / steps;
                    var at = piece.Part.At(t);
                    points.Add((at.X, RoadNetwork.HeightAlong(heights, t), at.Z));
                }
            }

            if (points.Count < 2 || Tiles.Under((points[points.Count / 2].X, points[points.Count / 2].Z)) != tile)
                continue;
            var half = deck.Max(d => d.Segment.Section.Outer);
            var length = 0.0;
            for (var k = 1; k < points.Count; k++)
                length += Math.Sqrt((points[k].X - points[k - 1].X) * (points[k].X - points[k - 1].X) + (points[k].Z - points[k - 1].Z) * (points[k].Z - points[k - 1].Z));
            var spans = Math.Max(1, (int)Math.Ceiling(length / TrackNetwork.BridgeSpanMost));
            var piers = new List<double>();
            for (var k = 1; k < spans; k++)
            {
                // (Moved a point at a time either way till it's clear of the track, no further than halfway to its neighbours.)
                var share = k / (double)spans;
                var room = (int)(points.Count * 0.5 / spans);
                var middle = (int)Math.Round(share * (points.Count - 1));
                for (var step = 0; step <= room; step++)
                {
                    var clear = Array.FindIndex([middle + step, middle - step], i => i > 0 && i < points.Count - 1 &&
                        Track.SegmentsNear((points[i].X, points[i].Z), half + PierClear).Count == 0);
                    if (clear >= 0)
                    {
                        piers.Add((middle + (clear == 0 ? step : -step)) / (double)(points.Count - 1));
                        break;
                    }
                }
            }

            decks.Add(new RoadDeck(null, points, half, [.. piers]));
        }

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
            decks.Add(new RoadDeck(bridge, [.. points.Select(p => (p.X, p.Y, p.Z))], half, PiersOf(bridge, half)));
        }

        return decks;
    }

    /// A road bridge's piers (shares of the way from its first end): those set by hand (its Piers), or evenly no more than
    /// TrackNetwork.BridgeSpanMost apart, each moved clear of any track under it (half: how far either side of its road's middle it's
    /// paved; none given: its road's widest).
    public double[] PiersOf(RouteObject bridge, double? half = null)
    {
        if (bridge.Piers is { } set)
            return set;
        var wide = half ?? RoadOf(bridge).Select(s => s.Section.Outer).DefaultIfEmpty(0.0).Max();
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
                var clear = Array.Find([share + step / length, share - step / length], s => TrackClearAt(bridge, s, wide));
                if (clear != 0.0)
                {
                    piers.Add(clear);
                    break;
                }
            }
        }

        return [.. piers];
    }

    /// Whether a pier so far along a road bridge (a share of the way) stands clear of every track under it, as wide as the road.
    private bool TrackClearAt(RouteObject bridge, double share, double half)
    {
        var at = (bridge.X + (bridge.EndX - bridge.X) * share, bridge.Z + (bridge.EndZ - bridge.Z) * share);
        return Track.SegmentsNear(at, half + PierClear).Count == 0;
    }

    /// A road piece's gaps (shares of the way along it): wherever, as it's graded, it stands more than TrackNetwork.BridgeAbove over the
    /// ground (as the track's cuts dig it) under its middle and both its edges (a metre a step), those within TrackNetwork.BridgeGap of each other one; none where its
    /// road's bridges carry it (SetBridged), nor where it's held up to one or over a tunnel (RoadLeast: a ramp, banked), nor where the
    /// ground's not in.
    public List<(double From, double To)> GapsOn(RoadSegment segment, Func<double, double, double> groundAt)
    {
        var gaps = new List<(double From, double To)>();
        var part = segment.Part;
        var heights = RoadNetwork.HeightsFor(segment);
        // (The ground as the track near it cuts it: no higher than a cut's side rising from its formation, Trackbed.CutSlope, but where
        // it's in a tunnel.)
        // (Only the track within reach of each stretch of it looked at there: TrackStretches.)
        var cutting = TrackStretches(segment, segment.Section.Outer + Trackbed.Reach);
        var natural = groundAt;
        // (The ground as it lies wherever the road's no more than BridgeAbove over that already: a cut only lowers it, and it's no gap
        // there either way; and a track's tunnel looked for only where its cut would lower it.)
        double Ground(double x, double z, double t, double height)
        {
            var ground = natural(x, z);
            if (double.IsNaN(ground) || height - ground <= TrackNetwork.BridgeAbove)
                return ground;
            foreach (var (track, from, to) in cutting)
            {
                if (t < from || t > to)
                    continue;
                var share = track.Part.NearestShare((x, z));
                var foot = track.Part.At(share);
                var d = Math.Sqrt((x - foot.X) * (x - foot.X) + (z - foot.Z) * (z - foot.Z));
                if (d > Trackbed.Reach)
                    continue;
                var cut = Track.ProfileOf(track).HeightAt(share) + Math.Max(d - Trackbed.Formation, 0.0) * Trackbed.CutSlope;
                if (cut < ground && !Track.InTunnel(foot))
                    ground = cut;
            }

            return ground;
        }

        // (First a look every few metres under its middle, none of them over a gap (a gap as long as the shortest bridged can't fall
        // between two): none, nearly every piece.)
        var looks = Math.Max(1, (int)Math.Ceiling(part.Length / (TrackNetwork.BridgeLeast * 0.5)));
        if (!Enumerable.Range(0, looks + 1).Any(k => part.At(k / (double)looks) is var p &&
                RoadNetwork.HeightAlong(heights, k / (double)looks) is var h && h - Ground(p.X, p.Z, k / (double)looks, h) > TrackNetwork.BridgeAbove))
            return gaps;
        var set = SetBridged(segment);
        var held = RoadLeast()(segment, heights.Length);
        var steps = Math.Max(1, (int)Math.Ceiling(part.Length));
        var half = segment.Section.Outer;
        var join = TrackNetwork.BridgeGap / Math.Max(part.Length, 1e-6);
        double? start = null;
        var last = 0.0;
        for (var k = 0; k <= steps; k++)
        {
            var t = k / (double)steps;
            var (at, way) = (part.At(t), part.DirectionAt(t));
            var left = JunctionGeometry.LeftOf(way);
            var height = RoadNetwork.HeightAlong(heights, t);
            var over = set?.Any(s => t >= s.From && t <= s.To) != true && (held is null || RoadNetwork.HeightAlong(held, t) < height - 0.5);
            // (Its middle and both edges, while it's still over a gap.)
            foreach (var l in (ReadOnlySpan<double>)[0.0, half, -half])
            {
                if (!over)
                    break;
                var ground = Ground(at.X + left.X * l, at.Z + left.Z * l, t, height);
                if (double.IsNaN(ground) || height - ground <= TrackNetwork.BridgeAbove)
                    over = false;
            }

            if (over)
            {
                if (start is null && gaps.Count > 0 && t - gaps[^1].To <= join)
                {
                    start = gaps[^1].From;
                    gaps.RemoveAt(gaps.Count - 1);
                }

                start ??= t;
                last = t;
            }
            else if (start is { } s)
            {
                gaps.Add((s, last));
                start = null;
            }
        }

        if (start is { } open)
            gaps.Add((open, last));
        return gaps;
    }

    /// The bridges over gaps that some road pieces' gaps (GapsOn) are part of: each its pieces' stretches in order from one end to the
    /// other, a gap that runs to a piece's end carried on through the node there into the next piece's (where only two meet), none
    /// shorter in all than TrackNetwork.BridgeLeast. (found: each piece's gaps, as they're worked out.)
    private List<List<(RoadSegment Segment, double From, double To)>> GapDecks(IEnumerable<RoadSegment> pieces, Func<double, double, double> groundAt,
        Dictionary<RoadSegment, List<(double From, double To)>> found)
    {
        List<(double From, double To)> Of(RoadSegment s) => found.TryGetValue(s, out var gaps) ? gaps : found[s] = GapsOn(s, groundAt);
        // (Within a metre of a piece's end: on to the next.)
        static double Near(RoadSegment s) => 1.0 / Math.Max(s.Part.Length, 1.0) + 1e-9;

        // (The gap on from a node into the piece past it that meets it there: that piece's stretch from the node, as from-to the way
        // away from it; none where more or fewer than two pieces meet there or the next's gap doesn't reach the node.)
        (RoadSegment Segment, double From, double To)? Past(RoadSegment from, RoadNode node)
        {
            if (node.Segments.Count != 2 || node.Segments.Find(s => s != from) is not { } next)
                return null;
            var gaps = Of(next);
            if (next.From == node && gaps.Count > 0 && gaps[0].From <= Near(next))
                return (next, 0.0, gaps[0].To);
            if (next.To == node && gaps.Count > 0 && gaps[^1].To >= 1.0 - Near(next))
                return (next, 1.0, gaps[^1].From);
            return null;
        }

        var decks = new List<List<(RoadSegment Segment, double From, double To)>>();
        var seen = new HashSet<(int, double)>();
        foreach (var piece in pieces)
            foreach (var (from, to) in Of(piece))
            {
                if (seen.Contains((piece.Id, Math.Min(from, to))))
                    continue;
                var deck = new List<(RoadSegment Segment, double From, double To)> { (piece, from, to) };
                // (On back through its start's node, and on through its end's, as far as the gaps run.)
                foreach (var forward in (ReadOnlySpan<bool>)[false, true])
                {
                    var (at, t) = forward ? (piece, to) : (piece, from);
                    var guard = 0;
                    while (guard++ < 64)
                    {
                        // (Its first piece only on the way it's going; each after, on through its far end.)
                        RoadNode? node = guard == 1 ? forward ? t >= 1.0 - Near(at) ? at.To : null : t <= Near(at) ? at.From : null
                            : t >= 1.0 - Near(at) ? at.To : t <= Near(at) ? at.From : null;
                        if (node is null || Past(at, node) is not { } next || deck.Exists(d => d.Segment == next.Segment))
                            break;
                        if (forward)
                            deck.Add(next);
                        else
                            deck.Insert(0, (next.Segment, next.To, next.From));
                        (at, t) = (next.Segment, next.To);
                    }
                }

                foreach (var (s, a, b) in deck)
                    seen.Add((s.Id, Math.Min(a, b)));
                var length = deck.Sum(d => Math.Abs(d.To - d.From) * d.Segment.Part.Length);
                if (length >= TrackNetwork.BridgeLeast)
                    decks.Add(deck);
            }

        return decks;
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
