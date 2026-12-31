using Highball.World;

namespace Highball.Sim;

/// A way along a segment: the segment, and whether it's travelled from its From node to its To (its part's own way) or back.
public readonly record struct Leg(TrackSegment Segment, bool Forward)
{
    /// The node it's travelled to, and from.
    public TrackNode End => Forward ? Segment.To : Segment.From;
    public TrackNode Start => Forward ? Segment.From : Segment.To;

    public double Length => Segment.Part.Length;

    public Leg Reversed => this with { Forward = !Forward };

    /// Its part's share at a distance along it the way it's travelled.
    public double ShareAt(double along) => Math.Clamp(Forward ? along / Length : 1.0 - along / Length, 0.0, 1.0);
}

/// The track as trains run on it: the route's track (TrackNetwork, as streamed) and how each turnout's set for them. Where a train
/// goes at a node: on along the one other segment there; at a turnout's points from its toe, the route it's set to, and from either
/// route to the toe (run through set against it, it's thrown over: a spring switch); anywhere else track meets, straightest on. Places
/// on it in the route's metres (x east, z south), heights the rail tops'.
public sealed class Railway(TrackNetwork network)
{
    public TrackNetwork Network { get; } = network;

    /// Where the mileposts are along its track.
    public Mileposts Mileposts { get; } = new(network);

    /// The route's line data (World.LineData: speed ranges, milepost anchors, locations, detectors), read again when its file changes
    /// (looked at every few seconds at most).
    public LineData Lines
    {
        get
        {
            var now = Environment.TickCount64;
            if (_lines is null || now - _linesLooked > 3000)
            {
                _linesLooked = now;
                var file = LineData.FileOf(Network.RouteFolder);
                var written = File.Exists(file) ? File.GetLastWriteTimeUtc(file) : DateTime.MinValue;
                // (Read as it's being written, or not readable at all: what was read last kept, and read again once it's written again.)
                if (_lines is null || written != _linesWritten)
                    (_lines, _linesWritten) = LineData.TryLoad(Network.RouteFolder) is { } read ? (read, written) : (_lines ?? new LineData(), _linesWritten);
            }

            return _lines;
        }
    }

    private LineData? _lines;
    private long _linesLooked;
    private DateTime _linesWritten;

    /// How far its track is from perfect at any place (TrackIrregularity).
    public TrackIrregularity Irregularity { get; } = new(network);

    /// How well wheels grip the rail at any place, as the weather and the trees beside the line have it (RailCondition).
    public RailCondition Condition => _condition ??= new RailCondition { Crossed = CrossedSpans };

    private RailCondition? _condition;

    /// Each segment's stretches under grade crossings' roads (metres along it from its From; the road's width and its shoulders, wider
    /// on the skew), and each crossing's road as it's laid, worked out as they're first wanted and again once the track's changed.
    private TrackCache<int, (double Lo, double Hi)[]>? _crossed;
    private TrackCache<int, (RouteObject Crossing, CrossingLayout? Layout)>? _crossingLayouts;

    /// How far off a segment a crossing's track may lie and still be it (metres).
    private const double CrossedReach = 2.0;

    /// A segment's stretches under grade crossings' roads, kept plowed by the roads' crews (metres along it from its From).
    public (double Lo, double Hi)[] CrossedSpans(TrackSegment segment)
    {
        _crossed ??= new TrackCache<int, (double Lo, double Hi)[]>(Network);
        if (_crossed.TryGetValue(segment.Id, out var known))
            return known;
        var stamp = _crossed.Stamp;
        var part = segment.Part;
        var length = part.Length;
        List<(double Lo, double Hi)>? spans = null;
        foreach (var o in Network.ObjectsAround(segment.Tile))
        {
            if (o.Kind != ObjectKind.Crossing || LayoutOf(o) is not { } layout)
                continue;
            foreach (var track in layout.Tracks)
            {
                // (Where its track crosses, off the segment's nearest point along it and across: past an end, it's along the way on.)
                var t = part.NearestShare(track.At);
                var (px, pz) = part.At(t);
                var (dx, dz) = part.DirectionAt(t);
                var (ox, oz) = (track.At.X - px, track.At.Z - pz);
                if (Math.Abs(ox * dz - oz * dx) > CrossedReach)
                    continue;
                var s = t * length + ox * dx + oz * dz;
                var half = (layout.HalfWidth + Crossings.Shoulder) / Crossings.Sine(layout.Way, track.Way);
                if (s + half >= 0.0 && s - half <= length)
                    (spans ??= []).Add((s - half, s + half));
            }
        }

        var found = spans?.ToArray() ?? [];
        // (From the crossings filed round its tile, each laid from the track round its own.)
        _crossed.Set(segment.Id, found, [segment.Tile], stamp);
        return found;
    }

    private CrossingLayout? LayoutOf(RouteObject crossing)
    {
        _crossingLayouts ??= new TrackCache<int, (RouteObject Crossing, CrossingLayout? Layout)>(Network);
        if (_crossingLayouts.TryGetValue(crossing.Id, out var known) && ReferenceEquals(known.Crossing, crossing))
            return known.Layout;
        var stamp = _crossingLayouts.Stamp;
        var layout = Crossings.Lay(crossing, Network.SegmentsNear, ProfileOf, (_, _) => 0.0);
        _crossingLayouts.Set(crossing.Id, (crossing, layout), [crossing.Tile], stamp);
        return layout;
    }

    /// The track wrecks have torn up (TrackDamage): trains running onto it come off.
    public TrackDamage Damage { get; } = new();

    /// The drawbridges and turntables, as they stand (MovingBridges).
    public MovingBridges Bridges { get; } = new(network);

    /// The derails on it, as they stand.
    public Derails Derails { get; } = new(network);

    /// The gates in the fences across it, as they stand.
    public Gates Gates { get; } = new(network);

    /// The men at work signs on it, as they stand.
    public WorkSigns WorkSigns { get; } = new(network);

    /// How each turnout's set for trains (by its junction's id): as it's laid (its Set) until a train or a driver throws it.
    private readonly Dictionary<int, int> _set = [];

    /// A turnout's points' three ways (its toe, normal and reverse routes' first segments), by junction and points node, as found.
    private readonly Dictionary<int, (TrackSegment Toe, TrackSegment Normal, TrackSegment Reverse)> _points = [];

    /// How high the rail tops stand over the track's grade (its formation): the ballast and ties under them, and the rail.
    public const double RailTop = TrackMesh.RailTop;

    public int SetOf(TrackJunction junction) => _set.TryGetValue(junction.Id, out var set) ? set : junction.Set;

    /// Which route a turnout's set to, by its junction's id (straight, where it isn't read in).
    public int SetOf(int junction) => _set.TryGetValue(junction, out var set) ? set : Network.Junctions.TryGetValue(junction, out var j) ? j.Set : 0;

    public void Throw(TrackJunction junction, int route)
    {
        if (_set.TryGetValue(junction.Id, out var was))
            ThrownHash = unchecked(ThrownHash - HashCode.Combine(junction.Id, was));
        _set[junction.Id] = route;
        ThrownHash = unchecked(ThrownHash + HashCode.Combine(junction.Id, route));
    }

    /// How turnouts are thrown, put as a save has them (each its junction's id and route), in place of how they were.
    public void TakeThrown(IReadOnlyDictionary<int, int> thrown)
    {
        _set.Clear();
        ThrownHash = 0;
        foreach (var (junction, route) in thrown)
        {
            _set[junction] = route;
            ThrownHash = unchecked(ThrownHash + HashCode.Combine(junction, route));
        }
    }

    /// Every turnout thrown since the route was opened (its junction's id, its route), for the host to tell its players.
    public IEnumerable<(int Junction, int Route)> Thrown => _set.Select(kv => (kv.Key, kv.Value));

    /// A hash of every turnout thrown and how (kept up as each is thrown), changing whenever any is: for Interlocking.Version.
    public int ThrownHash { get; private set; }

    /// The leg on from the end of one: none where the track ends (or isn't read in yet), or a drawbridge there isn't shut and locked;
    /// over a turntable's edge, onto the track it's locked in line with (MovingBridges.OverRim). Only looking (look), a turnout run through
    /// from a route it's set against isn't thrown.
    public Leg? Onward(Leg leg, bool look = false)
    {
        var node = leg.End;
        var from = leg.Segment;
        var segments = node.Segments;
        if (segments.Count <= 1)
            return Bridges.OverRim(leg);
        if (segments.Count == 2)
        {
            var on = segments[0] == from ? segments[1] : segments[0];
            return Bridges.Parted(from, on) ? null : LegFrom(on, node);
        }
        if (Network.JunctionAt(node) is { } junction && PointsOf(junction, node) is var (toe, normal, reverse))
        {
            if (from == toe)
                return LegFrom(SetOf(junction) == 1 ? reverse : normal, node);
            if (from == normal || from == reverse)
            {
                var route = from == reverse ? 1 : 0;
                if (SetOf(junction) != route && !look)
                    Throw(junction, route);
                return LegFrom(toe, node);
            }
        }

        // (Anywhere else track meets: the way on nearest straight ahead.)
        var arriving = TrackNetwork.Leaving(from, node);
        var best = segments.Where(s => s != from).MaxBy(s =>
        {
            var (x, z) = TrackNetwork.Leaving(s, node);
            return -(x * arriving.X + z * arriving.Z);
        });
        return best is null ? null : LegFrom(best, node);
    }

    private static Leg LegFrom(TrackSegment segment, TrackNode node) => new(segment, segment.From == node);

    /// Every leg on from the end of one, however its turnouts are set, throwing none: from a turnout's toe both its routes, from either
    /// route its toe; the one way on anywhere else (as Onward: the other segment, or the way nearest straight ahead).
    public List<Leg> Branches(Leg leg)
    {
        var node = leg.End;
        var from = leg.Segment;
        var segments = node.Segments;
        if (segments.Count <= 1)
            return Bridges.OverRim(leg) is { } over ? [over] : [];
        if (segments.Count == 2)
        {
            var on = segments[0] == from ? segments[1] : segments[0];
            return Bridges.Parted(from, on) ? [] : [LegFrom(on, node)];
        }
        if (Network.JunctionAt(node) is { } junction && PointsOf(junction, node) is var (toe, normal, reverse))
        {
            if (from == toe)
                return [LegFrom(normal, node), LegFrom(reverse, node)];
            if (from == normal || from == reverse)
                return [LegFrom(toe, node)];
        }

        var arriving = TrackNetwork.Leaving(from, node);
        var best = segments.Where(s => s != from).MaxBy(s =>
        {
            var (x, z) = TrackNetwork.Leaving(s, node);
            return -(x * arriving.X + z * arriving.Z);
        });
        return best is null ? [] : [LegFrom(best, node)];
    }

    /// A turnout's three ways at its points node, if it's one there (a crossover's each points apart). Kept once found while its three
    /// segments are still those at the node; not kept while it isn't whole (a crossover's other end, or its legs, not read in yet: the
    /// track's streamed a tile at a time, so it's looked for again till it is).
    private (TrackSegment Toe, TrackSegment Normal, TrackSegment Reverse)? PointsOf(TrackJunction junction, TrackNode node)
    {
        var key = HashCode.Combine(junction.Id, node.Id);
        if (_points.TryGetValue(key, out var known) && node.Segments.Contains(known.Toe) && node.Segments.Contains(known.Normal) && node.Segments.Contains(known.Reverse))
            return known;
        (TrackSegment, TrackSegment, TrackSegment)? found = null;
        foreach (var (points, normalRoute, reverseRoute, _) in Network.TurnoutEnds(junction))
        {
            if (points != node || normalRoute.Count == 0 || reverseRoute.Count == 0)
                continue;
            var (normal, reverse) = (normalRoute[0], reverseRoute[0]);
            if (node.Segments.FirstOrDefault(s => s != normal && s != reverse) is { } toe)
                found = (toe, normal, reverse);
        }

        if (found is { } ways)
            _points[key] = ways;
        else
            _points.Remove(key);
        return found;
    }

    /// Each segment's grade (TrackNetwork.ProfileOf, which walks its whole run), kept till the track's changed or graded again, or a
    /// tile round its run's read in or let go.
    private TrackCache<TrackSegment, SegmentProfile>? _profiles;

    public SegmentProfile ProfileOf(TrackSegment segment)
    {
        _profiles ??= new TrackCache<TrackSegment, SegmentProfile>(Network);
        if (_profiles.TryGetValue(segment, out var profile, Network.GradeVersion))
            return profile;
        var stamp = _profiles.Stamp;
        profile = Network.ProfileOf(segment);
        _profiles.Set(segment, profile, Network.ProfileTiles(segment), stamp);
        return profile;
    }

    /// Where a place along a leg is (the route's metres; rail tops' height, the middle between them: raised half the cant where it's
    /// canted, its low rail where the formation has it), and the way the leg runs there (a unit vector, its rise with it).
    public ((double X, double Y, double Z) At, (double X, double Y, double Z) Way) Place(Leg leg, double along)
    {
        var part = leg.Segment.Part;
        var t = leg.ShareAt(along);
        var (x, z) = part.At(t);
        var profile = ProfileOf(leg.Segment);
        var y = profile.HeightAt(t) + RailTop + Math.Abs(Math.Sin(RollAt(leg.Segment, t))) * TrackCant.RailCentres * 0.5;
        var (dx, dz) = part.DirectionAt(t);
        if (!leg.Forward)
            (dx, dz) = (-dx, -dz);
        // (A turntable's, where it's turned to.)
        if (Bridges.TurnOf(leg.Segment) is var (mx, mz, turned))
        {
            var (ox, oz) = MovingBridges.Turn((x - mx, z - mz), turned);
            (x, z) = (mx + ox, mz + oz);
            (dx, dz) = MovingBridges.Turn((dx, dz), turned);
        }

        // (Its slope over a few metres either way, as the train's wheels feel it.)
        var step = Math.Min(2.0, part.Length * 0.5) / Math.Max(part.Length, 1e-9);
        var (t0, t1) = (Math.Max(0.0, t - step), Math.Min(1.0, t + step));
        var rise = t1 > t0 ? (profile.HeightAt(t1) - profile.HeightAt(t0)) / ((t1 - t0) * part.Length) * (leg.Forward ? 1.0 : -1.0) : 0.0;
        var length = Math.Sqrt(1.0 + rise * rise);
        return ((x, y, z), (dx / length, rise / length, dz / length));
    }

    /// How far the track's rolled by its cant at a place along a leg (radians; plus: its right rail up, the way the leg's travelled).
    public static double Roll(Leg leg, double along) => RollAt(leg.Segment, leg.ShareAt(along)) * (leg.Forward ? 1.0 : -1.0);

    /// How far a segment's rolled a share t of the way along (radians; plus: its right rail up, as its part runs).
    private static double RollAt(TrackSegment segment, double t) =>
        Math.Asin(Math.Clamp(TrackCant.At(segment, t) * TrackCant.MetresPerInch / TrackCant.RailCentres, -1.0, 1.0));

    /// How sharply a leg curves at a place along it, 1 / radius (metres; none on a straight; a spiral's as far into it as the place).
    public static double Curvature(Leg leg, double along) => Math.Abs(leg.Segment.Part.CurvatureAt(leg.ShareAt(along)));

    /// The place on the track nearest a point (the route's metres) within reach, as a leg run the way nearest a heading (a unit
    /// vector), and how far along it.
    public (Leg Leg, double Along)? Nearest((double X, double Z) at, (double X, double Z) heading, double reach)
    {
        (Leg, double)? best = null;
        var bestDistance = reach;
        foreach (var segment in Network.SegmentsNear(at, reach))
        {
            var distance = segment.Part.DistanceTo(at);
            if (distance >= bestDistance || Bridges.TurnOf(segment) is not null)
                continue;
            var t = segment.Part.NearestShare(at);
            var (dx, dz) = segment.Part.DirectionAt(t);
            var forward = dx * heading.X + dz * heading.Z >= 0.0;
            best = (new Leg(segment, forward), (forward ? t : 1.0 - t) * segment.Part.Length);
            bestDistance = distance;
        }

        // (A turntable's track, where it's turned to: looked for as if the place were turned back with it.)
        foreach (var table in Bridges.TurnedNear(at, reach))
            foreach (var segment in Network.TrackOf(table))
            {
                if (Bridges.TurnOf(segment) is not var (mx, mz, turned))
                    continue;
                var (ox, oz) = MovingBridges.Turn((at.X - mx, at.Z - mz), -turned);
                var from = (mx + ox, mz + oz);
                var distance = segment.Part.DistanceTo(from);
                if (distance >= bestDistance)
                    continue;
                var t = segment.Part.NearestShare(from);
                var (dx, dz) = MovingBridges.Turn(segment.Part.DirectionAt(t), turned);
                var forward = dx * heading.X + dz * heading.Z >= 0.0;
                best = (new Leg(segment, forward), (forward ? t : 1.0 - t) * segment.Part.Length);
                bestDistance = distance;
            }

        return best;
    }
}
