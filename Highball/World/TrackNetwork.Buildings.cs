namespace Highball.World;

/// A track a building brings with it, in the building's own axes: how far across it runs, and from where to where along it, and which of
/// its ends is closed (inside the building, at a stop: TrackNode.Closed). One that isn't straight along it: its parts from end to end
/// (Shape), across and along the building; one in concrete: how high its rails' tops are over the building's height (RailTop).
public readonly record struct BuildingTrack(double X, double Z0, double Z1, bool Closed0 = false, bool Closed1 = false)
{
    public IReadOnlyList<TrackPart>? Shape { get; init; }
    public double? RailTop { get; init; }

    public bool Paved => RailTop is not null;

    /// How high its nodes are over the building's height.
    public double Rise => RailTop is { } top ? top - Crossings.RailTop : 0.0;

    public IReadOnlyList<TrackPart> Parts => Shape ?? [TrackPart.Straight((X, Z0), (X, Z1))];

    /// Its first end or its last (across and along the building), and the way into it there.
    public ((double X, double Z) At, (double X, double Z) In) End(bool last)
    {
        var part = last ? Parts[^1].Reversed() : Parts[0];
        return (part.From, part.DirectionAt(0.0));
    }

    public bool Closed(bool last) => last ? Closed1 : Closed0;

    /// The parts as they lie with the building here, its front this way.
    public List<TrackPart> At((double X, double Z) at, (double X, double Z) front)
    {
        (double X, double Z) To((double X, double Z) p) => (at.X + front.Z * p.X + front.X * p.Z, at.Z - front.X * p.X + front.Z * p.Z);
        return [.. Parts.Select(p => p.Curve ? TrackPart.Through(To(p.From), To(p.At(0.5)), To(p.To)) : TrackPart.Straight(To(p.From), To(p.To)))];
    }
}

/// Buildings with their own tracks (Plans/Building-Tracks.md): a building made to stand over track (its model says where:
/// BuildingMeshes.TracksOf) brings it, real track laid with it, level at the height it stands at (or its rails level with its concrete:
/// BuildingTrack.Paved), a placed node at each end for track to be laid on from. Each piece says which building it's of (TrackSegment.Building). It's placed, moved, turned and
/// taken away with its building only: TakeUp, MoveNode, HoldNode, Split and Merge leave it be, and nothing's planned on it (IsFixed).
public sealed partial class TrackNetwork
{
    /// How near a free end one of a building's has to come to be joined to it (metres, across the ground; up or down).
    private const double JoinReach = 0.05, JoinHeight = 0.3;

    /// How far up or down a free end is brought to one of a building's in concrete (metres): its rails come down level with the ground.
    private const double JoinPaved = 2.0;

    /// Whether a segment's shape is something else's to change: a junction's leg, or a building's own track.
    public bool IsFixed(TrackSegment segment) => segment.Building != 0 || IsLeg(segment);

    /// Whether a node's at the end of (or on) a building's own track: held where the building has it.
    public static bool AtBuilding(TrackNode node) => node.Segments.Exists(s => s.Building != 0);

    /// Whether a building can be joined to a node: a free end, placed (not where track's cut at a tile's edge, its far side not read).
    public static bool TakesBuilding(TrackNode node) => TakesTrack(node) && node.Kind == NodeKind.Placed;

    /// Where a building goes to be joined to a track's free end: straight on from it, one of its tracks' ends on it, at its height (none
    /// for one in concrete: that's the ground's, and the track comes down to it); the end that has its front nearest the way given
    /// (never a closed one, where there's another), of the one of its tracks that brings the others' ends nearest free ends too (the
    /// first, where none's better).
    public ((double X, double Z) At, double? Y, double Heading) BuildingAtEnd(TrackNode end, IReadOnlyList<BuildingTrack> tracks, double facing)
    {
        var ((ex, ez), way) = EndOf(end);
        var set = WayOf(facing);
        (double X, double Z) FrontFor(BuildingTrack track, bool last) => track.End(last).In is var (x, z) ? (way.X * z - way.Z * x, way.X * x + way.Z * z) : default;
        static (double X, double Z) Turned((double X, double Z) p, (double X, double Z) front) => (front.Z * p.X + front.X * p.Z, front.Z * p.Z - front.X * p.X);
        (double X, double Z) AtFor(BuildingTrack track, bool last) => Turned(track.End(last).At, FrontFor(track, last)) is var (x, z) ? (ex - x, ez - z) : default;
        double Off(BuildingTrack track, bool last)
        {
            var (at, front) = (AtFor(track, last), FrontFor(track, last));
            // (To the millimetre: one no better than another, the first.)
            return Math.Round(tracks.Sum(o =>
            {
                var (x, z) = Turned(o.End(last).At, front);
                var p = (X: at.X + x, Z: at.Z + z);
                return SegmentsNear(p, 1.0).SelectMany(s => (TrackNode[])[s.From, s.To]).Where(TakesBuilding).Select(n => Math.Sqrt(Squared(p, n))).Append(1.0).Min();
            }), 3);
        }

        var (best, its) = tracks.SelectMany(t => ((BuildingTrack Track, bool Last)[])[(t, false), (t, true)]).OrderBy(e => e.Track.Closed(e.Last))
            .ThenByDescending(e => FrontFor(e.Track, e.Last) is var (x, z) ? Math.Round(x * set.X + z * set.Z, 6) : 0.0).ThenBy(e => Off(e.Track, e.Last)).First();
        return (AtFor(best, its), best.Paved ? null : NodeHeight(end) - best.Rise, BearingOf(FrontFor(best, its)));
    }

    /// How far off a building's track a guide can be at its ends and still be the one it's lined up with (metres).
    private const double GuideReach = 3.0;

    /// Where a building goes to have one of its tracks along a track guide near a place: straight along the guide as it runs from end to
    /// end of the building, its front the way along it nearer the way given; the one of its tracks that puts the others on guides too
    /// (the one nearest its middle, where none does better). nearest: the nearest point on a guide within a reach, and its way there.
    /// Null where no guide's in reach, or a track of its bends.
    public static ((double X, double Z) At, double Heading)? BuildingOnGuide(Func<(double X, double Z), double, ((double X, double Z) At, (double X, double Z) Way)?> nearest,
        (double X, double Z) p, double reach, IReadOnlyList<BuildingTrack> tracks, double facing)
    {
        if (tracks.Count == 0 || tracks.Any(t => t.Shape is not null) || nearest(p, reach) is not var (foot, d))
            return null;
        var half = tracks.Max(t => Math.Max(Math.Abs(t.Z0), Math.Abs(t.Z1)));
        var on = foot;
        // (Its line drawn between where the guide is at the building's ends, twice: the second time from the line itself.)
        for (var pass = 0; pass < 2; pass++)
        {
            var a = nearest((on.X - d.X * half, on.Z - d.Z * half), GuideReach)?.At;
            var b = nearest((on.X + d.X * half, on.Z + d.Z * half), GuideReach)?.At;
            var (from, to) = (a ?? foot, b ?? foot);
            var (dx, dz) = (to.X - from.X, to.Z - from.Z);
            var length = Math.Sqrt(dx * dx + dz * dz);
            if (length < half * 0.5)
                break;
            d = (dx / length, dz / length);
            // (Through the middle of the three, where they aren't quite in line; the pointer's foot on it.)
            var (mx, mz) = ((from.X + to.X + foot.X) / 3.0, (from.Z + to.Z + foot.Z) / 3.0);
            var along = (p.X - mx) * d.X + (p.Z - mz) * d.Z;
            on = (mx + d.X * along, mz + d.Z * along);
        }

        var way = WayOf(facing);
        var front = d.X * way.X + d.Z * way.Z < 0.0 ? (X: -d.X, Z: -d.Z) : d;
        var across = (X: front.Z, Z: -front.X);
        double Off(BuildingTrack track) => Math.Round(tracks.Sum(o =>
        {
            var q = (X: on.X + across.X * (o.X - track.X), Z: on.Z + across.Z * (o.X - track.X));
            return nearest(q, GuideReach) is var (g, _) ? Math.Abs((g.X - q.X) * across.X + (g.Z - q.Z) * across.Z) : GuideReach;
        }) * 2.0) / 2.0;
        var best = tracks.OrderBy(Off).ThenBy(t => Math.Abs(t.X)).First();
        return ((on.X - across.X * best.X, on.Z - across.Z * best.X), BearingOf(front));
    }

    /// A building put down with its tracks, as part of the change being made: each joined to a free end already where one of its ends
    /// comes, in line with it. The building.
    public RouteObject PlaceBuilding(RouteObject building, IReadOnlyList<BuildingTrack> tracks)
    {
        var placed = PlaceObject(building);
        var front = WayOf(placed.Heading);
        // (The ends joined found first, then laid: none's joined to another of its own.)
        var lines = tracks.Select(t => t.At((placed.X, placed.Z), front)).ToList();
        TrackNode? Joined(BuildingTrack track, TrackPart first, bool last)
        {
            var (x, z) = first.DirectionAt(0.0);
            return track.Closed(last) ? null : EndThere(first.From, (-x, -z), placed.Y + track.Rise, track.Paved);
        }

        var joined = lines.Select((l, k) => (A: Joined(tracks[k], l[0], false), B: Joined(tracks[k], l[^1].Reversed(), true))).ToList();
        // (A drawbridge's is the line's it carries: signalled as the track it's joined to is, a main track where it's joined to none.)
        var drawn = MovingModels.Of(placed) is { Turntable: false };
        for (var k = 0; k < lines.Count; k++)
            LayOwn(placed, lines[k], placed.Y + tracks[k].Rise, tracks[k].Paved ? Paving.Concrete : Paving.None, joined[k].A, joined[k].B, null, tracks[k].Closed0, tracks[k].Closed1,
                drawn ? joined[k].A?.Segments[0] ?? joined[k].B?.Segments[0] : null, drawn ? "Main" : "Yard");
        return placed;
    }

    /// The free end at one of a building's ends, if one's there facing it (out: the way out of the building there) and near its height
    /// (paved: or near enough to be brought to it, where it isn't another building's).
    private TrackNode? EndThere((double X, double Z) p, (double X, double Z) out_, double y, bool paved) =>
        SegmentsNear(p, 1.0).SelectMany(s => (TrackNode[])[s.From, s.To]).Distinct()
            .Where(n => TakesBuilding(n) && Squared(p, n) <= JoinReach * JoinReach && Math.Abs(NodeHeight(n) - y) <= (paved && !AtBuilding(n) ? JoinPaved : JoinHeight) &&
                        EndOf(n).Out is var (x, z) && x * out_.X + z * out_.Z < -0.9999)
            .MinBy(n => Squared(p, n));

    /// One of a building's tracks laid, from one end to the other (or to the nodes there), its nodes held at a height, in concrete or
    /// not; as another was (kind, name, limit...), where it's one moved. closedA, closedB: its ends that are closed. on: track it carries
    /// on, whose kind, name and limit it has; type: its kind, with none.
    private void LayOwn(RouteObject building, List<TrackPart> parts, double y, Paving paved, TrackNode? from, TrackNode? to, TrackSegment? like, bool closedA, bool closedB,
        TrackSegment? on = null, string type = "Yard")
    {
        if (from is not null)
            SetBufferStop(from, false);
        if (to is not null)
            SetBufferStop(to, false);
        var its = like ?? on;
        var laid = LayChain((_, _) => y, parts, from, to, its?.TrackType ?? type, [.. parts.Select((_, k) => k < parts.Count - 1)], its?.SpeedLimit, its?.Name,
            its?.RuleSet, its?.Number);
        (laid[0].From.Closed, laid[^1].To.Closed) = (closedA, closedB);
        foreach (var segment in laid)
        {
            SetPaved(segment, paved);
            segment.Building = building.Id;
            if (like is not null)
                SetRide(segment, new SegmentRide(like.Cant, like.Rail, like.Ties, like.Look));
            foreach (var node in (ReadOnlySpan<TrackNode>)[segment.From, segment.To])
                Hold(node, true, y);
        }
    }

    /// A building's own track (the pieces read in round it).
    public List<TrackSegment> TrackOf(RouteObject building) =>
        building.Kind == ObjectKind.Structure ? SegmentsNear(building.Tile).FindAll(s => s.Building == building.Id) : [];

    /// Whether track that isn't a building's own is joined to its: it stays where it is till that's taken away.
    public bool IsJoined(RouteObject building) => TrackOf(building).Exists(s => s.From.Segments.Exists(o => o.Building != building.Id) || s.To.Segments.Exists(o => o.Building != building.Id));

    /// A building's own track taken up, as part of the change being made: its nodes too, but any other track's on, which is let go.
    private void TakeUpOwn(List<TrackSegment> own)
    {
        var nodes = own.SelectMany(s => (TrackNode[])[s.From, s.To]).Distinct().ToList();
        foreach (var segment in own)
            RemoveSegment(segment);
        foreach (var node in nodes)
            if (node.Segments.Count == 0)
                RemoveNode(node);
            else if (!AtBuilding(node))
                Hold(node, false, node.Y);
    }

    /// A building's own track laid again where the building's gone (moved, turned, raised), as part of the change being made.
    private void Follow(RouteObject was, RouteObject now)
    {
        if ((was.X, was.Y, was.Z, was.Heading) == (now.X, now.Y, now.Z, now.Heading) || TrackOf(was) is not { Count: > 0 } own)
            return;
        var (f0, f1) = (WayOf(was.Heading), WayOf(now.Heading));
        (double X, double Z) Moved((double X, double Z) p)
        {
            var (dx, dz) = (p.X - was.X, p.Z - was.Z);
            var (x, z) = (dx * f0.Z - dz * f0.X, dx * f0.X + dz * f0.Z);
            return (now.X + f1.Z * x + f1.X * z, now.Z - f1.X * x + f1.Z * z);
        }

        var lines = own.Select(s => RunOf(s)).DistinctBy(r => r.Segments.Min(s => s.Id)).Select(r => (Parts: WholeParts(r.Segments, r.A, Moved), Like: r.Segments[0],
            Paved: r.Segments[0].Paved, Rise: r.Segments[0].Paved == Paving.None ? 0.0 : r.A.Y - was.Y, ClosedA: r.A.Closed, ClosedB: r.B.Closed)).ToList();
        TakeUpOwn(own);
        foreach (var (parts, like, paved, rise, closedA, closedB) in lines)
            LayOwn(now, parts, now.Y + rise, paved, null, null, like, closedA, closedB);
    }

    /// A run's parts from its one end as they were laid, those cut at tiles' edges whole again, each where it's moved to.
    private static List<TrackPart> WholeParts(List<TrackSegment> run, TrackNode from, Func<(double X, double Z), (double X, double Z)> moved)
    {
        var (whole, cut) = (new List<TrackPart>(), new List<TrackPart>());
        for (var (k, at) = (0, from); k < run.Count; k++)
        {
            cut.Add(run[k].From == at ? run[k].Part : run[k].Part.Reversed());
            at = Other(run[k], at);
            if (k + 1 < run.Count && at.Kind == NodeKind.TileEdge)
                continue;
            var (a, b) = (moved(cut[0].From), moved(cut[^1].To));
            // (A curve by its longest piece's middle: it's on the same circle.)
            whole.Add(cut.Exists(p => p.Curve) ? TrackPart.Through(a, moved(cut.Where(p => p.Curve).MaxBy(p => p.Length)!.At(0.5)), b) : TrackPart.Straight(a, b));
            cut.Clear();
        }

        return whole;
    }
}
