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

    /// How each turnout's set for trains (by its junction's id): as it's laid (its Set) until a train or a driver throws it.
    private readonly Dictionary<int, int> _set = [];

    /// A turnout's points' three ways (its toe, normal and reverse routes' first segments), by junction and points node, as found.
    private readonly Dictionary<int, (TrackSegment Toe, TrackSegment Normal, TrackSegment Reverse)> _points = [];

    /// How high the rail tops stand over the track's grade (its formation): the ballast and ties under them, and the rail.
    public const double RailTop = TrackMesh.RailTop;

    public int SetOf(TrackJunction junction) => _set.TryGetValue(junction.Id, out var set) ? set : junction.Set;

    /// Which route a turnout's set to, by its junction's id (straight, where it isn't read in).
    public int SetOf(int junction) => _set.TryGetValue(junction, out var set) ? set : Network.Junctions.TryGetValue(junction, out var j) ? j.Set : 0;

    public void Throw(TrackJunction junction, int route) => _set[junction.Id] = route;

    /// Every turnout thrown since the route was opened (its junction's id, its route), for the host to tell its players.
    public IEnumerable<(int Junction, int Route)> Thrown => _set.Select(kv => (kv.Key, kv.Value));

    /// The leg on from the end of one: none where the track ends (or isn't read in yet). Only looking (look), a turnout run through
    /// from a route it's set against isn't thrown.
    public Leg? Onward(Leg leg, bool look = false)
    {
        var node = leg.End;
        var from = leg.Segment;
        var segments = node.Segments;
        if (segments.Count <= 1)
            return null;
        if (segments.Count == 2)
            return LegFrom(segments[0] == from ? segments[1] : segments[0], node);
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
            return [];
        if (segments.Count == 2)
            return [LegFrom(segments[0] == from ? segments[1] : segments[0], node)];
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

    /// Each segment's grade (TrackNetwork.ProfileOf, which walks its whole run), kept for the network's version and its grading's.
    private readonly Dictionary<TrackSegment, SegmentProfile> _profiles = [];
    private (int Version, int Grade) _profilesOf = (-1, -1);

    public SegmentProfile ProfileOf(TrackSegment segment)
    {
        if (_profilesOf != (Network.Version, Network.GradeVersion))
        {
            _profiles.Clear();
            _profilesOf = (Network.Version, Network.GradeVersion);
        }

        if (!_profiles.TryGetValue(segment, out var profile))
            _profiles[segment] = profile = Network.ProfileOf(segment);
        return profile;
    }

    /// Where a place along a leg is (the route's metres; rail tops' height), and the way the leg runs there (a unit vector, its rise
    /// with it).
    public ((double X, double Y, double Z) At, (double X, double Y, double Z) Way) Place(Leg leg, double along)
    {
        var part = leg.Segment.Part;
        var t = leg.ShareAt(along);
        var (x, z) = part.At(t);
        var profile = ProfileOf(leg.Segment);
        var y = profile.HeightAt(t) + RailTop;
        var (dx, dz) = part.DirectionAt(t);
        if (!leg.Forward)
            (dx, dz) = (-dx, -dz);
        // (Its slope over a few metres either way, as the train's wheels feel it.)
        var step = Math.Min(2.0, part.Length * 0.5) / Math.Max(part.Length, 1e-9);
        var (t0, t1) = (Math.Max(0.0, t - step), Math.Min(1.0, t + step));
        var rise = t1 > t0 ? (profile.HeightAt(t1) - profile.HeightAt(t0)) / ((t1 - t0) * part.Length) * (leg.Forward ? 1.0 : -1.0) : 0.0;
        var length = Math.Sqrt(1.0 + rise * rise);
        return ((x, y, z), (dx / length, rise / length, dz / length));
    }

    /// How sharply a leg curves at a place along it, 1 / radius (metres; none on a straight).
    public static double Curvature(Leg leg) => leg.Segment.Part is { Curve: true, Radius: > 0.0 } part ? 1.0 / part.Radius : 0.0;

    /// The place on the track nearest a point (the route's metres) within reach, as a leg run the way nearest a heading (a unit
    /// vector), and how far along it.
    public (Leg Leg, double Along)? Nearest((double X, double Z) at, (double X, double Z) heading, double reach)
    {
        (Leg, double)? best = null;
        var bestDistance = reach;
        foreach (var segment in Network.SegmentsNear(at, reach))
        {
            var distance = segment.Part.DistanceTo(at);
            if (distance >= bestDistance)
                continue;
            var t = segment.Part.NearestShare(at);
            var (dx, dz) = segment.Part.DirectionAt(t);
            var forward = dx * heading.X + dz * heading.Z >= 0.0;
            best = (new Leg(segment, forward), (forward ? t : 1.0 - t) * segment.Part.Length);
            bestDistance = distance;
        }

        return best;
    }
}
