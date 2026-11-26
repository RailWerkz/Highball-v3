namespace Highball.World;

/// A track circuit (a block): track that's detected as one, occupied while any of it has a train on it; everything reachable from a
/// segment without passing a joint, or running off the end of the track.
public sealed record TrackCircuit(IReadOnlyList<TrackSegment> Segments, IReadOnlyList<TrackNode> Joints, double Length)
{
    /// What it's told apart by: the lowest id of its segments.
    public int Key { get; } = Segments.Min(s => s.Id);
}

/// Track circuits on the route's track. Nothing's stored for them but a mark on the nodes they end at (TrackNode.CircuitJoint); each is
/// worked out when it's asked for, and kept until the track next changes. Junctions put their own joints down; the rest are placed
/// by hand, or a circuit's split into blocks of about a length.
public sealed partial class TrackNetwork
{
    /// The circuit worked out for each segment asked about, and the version of the track they were worked out on.
    private readonly Dictionary<TrackSegment, TrackCircuit> _circuits = [];
    private int _circuitsVersion = -1;

    /// A node made a joint or not, as part of the change being made.
    public void SetJoint(TrackNode node, bool joint)
    {
        if (node.CircuitJoint == joint)
            return;
        if (_change is { } change)
            change.Joints[node] = (change.Joints.TryGetValue(node, out var known) ? known.Before : node.CircuitJoint, joint);
        node.CircuitJoint = joint;
        Version++;
    }

    /// A joint put on track, as part of the change being made, where a segment's nearest a place: split there, or within a metre of
    /// an end, on the node there (just inside the segment, if that one's made). The node, or null where it won't go.
    public TrackNode? PlaceJoint(TrackSegment segment, (double X, double Z) near) => JointAt(segment, near, []);

    /// PlaceJoint, the segment followed into whichever half of it a joint before left the place on.
    private TrackNode? JointAt(TrackSegment segment, (double X, double Z) near, Dictionary<TrackSegment, (TrackSegment First, TrackSegment Second)> halves)
    {
        while (halves.TryGetValue(segment, out var h))
            segment = h.First.Part.ShareOf(near) < 1.0 ? h.First : h.Second;
        if (!_segments.ContainsKey(segment.Id))
            return null;
        var length = segment.Part.Length;
        var t = segment.Part.NearestShare(near);
        foreach (var (end, share) in (ReadOnlySpan<(TrackNode, double)>)[(segment.From, t * length), (segment.To, (1.0 - t) * length)])
        {
            if (share >= MinPiece)
                continue;
            if (!end.Made)
            {
                SetJoint(end, true);
                return end;
            }

            if (length < 2.0 * MinPiece + 0.2)
                return null;
            t = end == segment.From ? (MinPiece + 0.1) / length : 1.0 - (MinPiece + 0.1) / length;
        }

        var (node, first, second) = Split(segment, segment.Part.At(t));
        halves[segment] = (first, second);
        SetJoint(node, true);
        return node;
    }

    /// A joint moved along the track, as part of the change being made: put where a segment's nearest a place, then taken off where it
    /// was. The node it's on now, or null where it won't go (then it's left where it was).
    public TrackNode? MoveJoint(TrackNode joint, TrackSegment segment, (double X, double Z) near, Func<double, double, double> heightAt)
    {
        if (PlaceJoint(segment, near) is not { } moved)
            return null;
        if (moved != joint)
            RemoveJoint(joint, heightAt);
        return moved;
    }

    /// How far along the track from a place a share t of the way along a segment, one way (straight on through junctions: Walk), to
    /// the next joint (but one), and that joint; or to where the track ends (and no joint).
    public (double Distance, TrackNode? Joint) ToJoint(TrackSegment segment, double t, bool forward, TrackNode? but = null)
    {
        var distance = 0.0;
        foreach (var (s, part) in Walk(segment, t, forward))
        {
            distance += part.Length;
            var end = Math.Abs(part.To.X - s.To.X) + Math.Abs(part.To.Z - s.To.Z) < 1e-3 ? s.To : s.From;
            if (end.CircuitJoint && end != but && distance > 1e-6)
                return (distance, end);
        }

        return (distance, null);
    }

    // --- A junction's joints. ---

    /// How far apart two tracks' centres have to be for a car on one to be clear of the other (a junction's fouling point), metres;
    /// how far the toe side of points a joint goes; how near a joint already there has to be to count as the one wanted.
    private const double Fouling = 3.9624, ToeJoint = 10.0, SameSpot = 2.0;

    /// Where a junction's joints go, so it's a circuit of its own (an island, occupied as one whichever way it's set), worked out on
    /// the track as it is: a turnout's or wye's at the fouling point on each route past its frog (straight on, as far along as the
    /// other route's clear) and a little way the toe side of its points; a crossover's a little way short of its points and past
    /// them on each track; a diamond's on both tracks where they're clear of each other. None if it isn't whole.
    private List<(double X, double Z)> JunctionJointSpots(TrackJunction junction)
    {
        var spots = new List<(double X, double Z)>();
        if (!Whole(junction))
            return spots;

        // (So far on from a node a way, along the segment leaving it that way, but one.)
        void Ahead(TrackNode from, (double X, double Z) way, double distance, TrackSegment? but = null)
        {
            foreach (var segment in from.Segments)
            {
                var (x, z) = Leaving(segment, from);
                if (segment == but || x * way.X + z * way.Z < 0.99)
                    continue;
                if (Along(segment, segment.From == from ? 0.0 : 1.0, segment.From == from, distance) is { } place)
                    spots.Add(place.At);
                return;
            }
        }

        if (junction.Kind == JunctionKind.Diamond)
        {
            var reach = Math.Max(Fouling / Math.Sin(junction.Angle * Math.PI / 180.0), JunctionGeometry.CrossingReach(junction.Angle)) + 1.0;
            foreach (var segment in junction.Crossing.Select(id => _segments[id]))
                foreach (var forward in (ReadOnlySpan<bool>)[true, false])
                    if (Along(segment, segment.Part.ShareOf(junction.At), forward, reach) is { } place)
                        spots.Add(place.At);
            return spots;
        }

        if (FrameOf(junction) is not { } frame)
            return spots;
        var points = junction.Points.Select(id => _nodes[id]).ToList();
        var back = (-frame.Way.X, -frame.Way.Z);
        if (junction.Kind is JunctionKind.Crossover or JunctionKind.DoubleCrossover)
        {
            var along = (points[1].X - points[0].X) * frame.Way.X + (points[1].Z - points[0].Z) * frame.Way.Z;
            var legs = junction.Legs.ToHashSet();
            TrackSegment LegAt(TrackNode node) => node.Segments.First(s => legs.Contains(s.Id));
            Ahead(points[0], back, ToeJoint);
            Ahead(points[0], frame.Way, along + ToeJoint, LegAt(points[0]));
            Ahead(points[1], frame.Way, ToeJoint);
            Ahead(points[1], back, along + ToeJoint, LegAt(points[1]));
            return spots;
        }

        var clear = junction.Kind == JunctionKind.Wye ? Fouling * 0.5 : Fouling;
        var p = points[0];
        var left = JunctionGeometry.LeftOf(frame.Way);
        foreach (var route in RoutesOf(junction))
        {
            var found = false;
            foreach (var part in route)
            {
                var steps = Math.Max(1, (int)Math.Ceiling(part.Length / 0.5));
                for (var k = 1; k <= steps && !found; k++)
                {
                    var at = part.At(k / (double)steps);
                    if (Math.Abs((at.X - p.X) * left.X + (at.Z - p.Z) * left.Z) < clear)
                        continue;
                    if (junction.Kind == JunctionKind.Turnout)
                        Ahead(p, frame.Way, (at.X - p.X) * frame.Way.X + (at.Z - p.Z) * frame.Way.Z, _segments[junction.Legs[0]]);
                    spots.Add(at);
                    found = true;
                }

                if (found)
                    break;
            }
        }

        Ahead(p, back, ToeJoint);
        return spots;
    }

    /// A junction's joints put down, as part of the change being made (but where there's one there already).
    private void PlaceJunctionJoints(TrackJunction junction)
    {
        var halves = new Dictionary<TrackSegment, (TrackSegment, TrackSegment)>();
        foreach (var spot in JunctionJointSpots(junction))
            if (JointNear(spot) is null && SegmentAt(spot) is { } segment)
                JointAt(segment, spot, halves);
    }

    /// The joints at some places taken off, as part of the change being made.
    private void RemoveJointsAt(List<(double X, double Z)> spots, Func<double, double, double> heightAt)
    {
        foreach (var spot in spots)
            if (JointNear(spot) is { } joint)
                RemoveJoint(joint, heightAt);
    }

    /// A joint within SameSpot of a place, if one is.
    private TrackNode? JointNear((double X, double Z) at) =>
        _nodes.Values.FirstOrDefault(n => n.CircuitJoint && Math.Abs(n.X - at.X) + Math.Abs(n.Z - at.Z) < SameSpot);

    /// The segment a place is on (within a centimetre), if one in the tiles round it is.
    private TrackSegment? SegmentAt((double X, double Z) at) =>
        SegmentsNear(at, 0.01).MinBy(s => s.Part.DistanceTo(at));

    /// A joint taken off a node, as part of the change being made, and the straights either side made one again where they can be.
    public void RemoveJoint(TrackNode node, Func<double, double, double> heightAt)
    {
        SetJoint(node, false);
        Merge(node, heightAt);
    }

    /// The circuit a segment's in. (One taken off the track since, held on to by something, is a circuit of its own, and nothing's
    /// kept of it: worked out through its old ends it'd join the track either side of where it was into one.)
    public TrackCircuit CircuitOf(TrackSegment segment)
    {
        if (!_segments.TryGetValue(segment.Id, out var held) || held != segment)
            return new TrackCircuit([segment], [], segment.Part.Length);
        if (_circuitsVersion != Version)
        {
            _circuits.Clear();
            _circuitsVersion = Version;
        }

        if (_circuits.TryGetValue(segment, out var known))
            return known;

        // (Out from it through every node but a joint.)
        var segments = new List<TrackSegment> { segment };
        var seen = new HashSet<TrackSegment> { segment };
        for (var k = 0; k < segments.Count; k++)
            foreach (var node in (ReadOnlySpan<TrackNode>)[segments[k].From, segments[k].To])
            {
                if (node.CircuitJoint)
                    continue;
                foreach (var next in node.Segments)
                    if (seen.Add(next))
                        segments.Add(next);
            }

        var joints = segments.SelectMany(s => (TrackNode[])[s.From, s.To]).Where(n => n.CircuitJoint).Distinct().ToList();
        var circuit = new TrackCircuit(segments, joints, segments.Sum(s => s.Part.Length));
        foreach (var s in segments)
            _circuits[s] = circuit;
        return circuit;
    }

    // --- Blocks. ---

    /// A circuit as it runs through tiles not read yet, read: where it stops at a tile's edge with nothing beyond (a tile-edge node
    /// with one segment), the tiles round there read, until it doesn't. The circuit then.
    public TrackCircuit WholeCircuit(TrackSegment segment)
    {
        while (true)
        {
            var read = false;
            foreach (var node in CircuitOf(segment).Segments.SelectMany(s => (TrackNode[])[s.From, s.To]).Distinct().ToList())
            {
                if (node.Kind != NodeKind.TileEdge || node.Segments.Count != 1)
                    continue;
                for (var dj = -1; dj <= 1; dj += 2)
                    for (var di = -1; di <= 1; di += 2)
                    {
                        var tile = Tiles.Under((node.X + di * 0.5, node.Z + dj * 0.5));
                        if (!IsLoaded(tile) && !_unreadable.Contains(tile))
                        {
                            EnsureLoaded(tile);
                            read = true;
                        }
                    }
            }

            if (!read)
                return CircuitOf(segment);
        }
    }

    /// How many blocks of about a length a circuit would be split into (its length over it, rounded), or 0 if it can't be: it has a
    /// junction's points in it, or branches, or runs round in a ring, or wouldn't be two blocks.
    public int Blocks(TrackCircuit circuit, double length)
    {
        var blocks = (int)Math.Round(circuit.Length / length);
        return blocks >= 2 && Chain(circuit) is not null ? blocks : 0;
    }

    /// A circuit split into blocks of about a length, as part of the change being made: all of it (WholeCircuit), cut into as many equal
    /// blocks as its length over that rounds to, a joint between each. How many blocks it's in now (1, if it couldn't be split).
    public int SplitIntoBlocks(TrackSegment segment, double length)
    {
        var circuit = WholeCircuit(segment);
        var blocks = Blocks(circuit, length);
        if (blocks == 0 || Chain(circuit) is not { } chain)
            return 1;
        var halves = new Dictionary<TrackSegment, (TrackSegment, TrackSegment)>();
        var (k, walked) = (1, 0.0);
        foreach (var (s, part) in chain)
        {
            for (; k < blocks && k * circuit.Length / blocks <= walked + part.Length; k++)
                JointAt(s, part.At((k * circuit.Length / blocks - walked) / Math.Max(part.Length, 1e-9)), halves);
            walked += part.Length;
        }

        return blocks;
    }

    /// A circuit's segments in order from one end to the other, each with its part the way it's walked; null if it has a junction's
    /// points in it, or branches, or runs round in a ring.
    private List<(TrackSegment Segment, TrackPart Part)>? Chain(TrackCircuit circuit)
    {
        var inCircuit = circuit.Segments.ToHashSet();
        int Inside(TrackNode node) => node.Segments.Count(inCircuit.Contains);
        var nodes = circuit.Segments.SelectMany(s => (TrackNode[])[s.From, s.To]).Distinct().ToList();
        if (nodes.Any(n => _atPoints.ContainsKey(n.Id) || Inside(n) > 2) || nodes.FirstOrDefault(n => Inside(n) == 1) is not { } at)
            return null;
        var chain = new List<(TrackSegment, TrackPart)>();
        TrackSegment? last = null;
        while (at.Segments.FirstOrDefault(s => s != last && inCircuit.Contains(s)) is { } next)
        {
            chain.Add((next, next.From == at ? next.Part : next.Part.Reversed()));
            (at, last) = (Other(next, at), next);
        }

        return chain.Count == circuit.Segments.Count ? chain : null;
    }
}
