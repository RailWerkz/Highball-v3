namespace Highball.World;

/// A track circuit (a block): track that's detected as one, occupied while any of it has a train on it; everything reachable from a
/// segment without passing a joint, or running off the end of the track. A controlled crossover has a joint in its middle of its own (each
/// of the tracks it joins a circuit apart), with none put there.
/// Yard track is dark: on no circuit, nothing detected on it (trains move there under yard rules), its own circuit kept apart from the
/// circuited track it meets, there as if at a joint. A controlled yard's isn't: it's detected, signalled and on the board as any track.
public sealed record TrackCircuit(IReadOnlyList<TrackSegment> Segments, IReadOnlyList<TrackNode> Joints, double Length)
{
    /// What it's told apart by: the lowest id of its segments.
    public int Key { get; } = Segments.Min(s => s.Id);

    /// Whether it's dark track (a yard's), not detected.
    public bool Dark { get; } = IsDark(Segments[0]);

    /// Whether a segment's dark track.
    public static bool IsDark(TrackSegment segment) => segment.TrackType == "Yard";
}

/// Track circuits on the route's track. Nothing's stored for them but a mark on the nodes they end at (TrackNode.CircuitJoint); each is
/// worked out when it's asked for, and kept until the track next changes. Joints are placed by hand, or a circuit's split into
/// blocks of about a length.
public sealed partial class TrackNetwork
{
    /// The circuit worked out for each segment asked about: all dropped at an edit, only those round a tile read in or let go.
    private TrackCache<TrackSegment, TrackCircuit>? _circuits;

    /// A node made a joint or not, as part of the change being made.
    public void SetJoint(TrackNode node, bool joint)
    {
        if (node.CircuitJoint == joint)
            return;
        if (_change is { } change)
            change.Joints[node] = (change.Joints.TryGetValue(node, out var known) ? known.Before : node.CircuitJoint, joint);
        node.CircuitJoint = joint;
        TouchNode(node);
        Bump();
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

        // (Not on a building's own track, but at its ends.)
        if (segment.Building != 0)
            return null;
        var (node, first, second) = Split(segment, segment.Part.At(t));
        halves[segment] = (first, second);
        SetJoint(node, true);
        return node;
    }

    /// A joint moved along the track, as part of the change being made: put where a segment's nearest a place, its signals moved to it,
    /// then taken off where it was. The node it's on now, or null where it won't go (then it's left where it was).
    public TrackNode? MoveJoint(TrackNode joint, TrackSegment segment, (double X, double Z) near, Func<double, double, double> heightAt)
    {
        if (PlaceJoint(segment, near) is not { } moved)
            return null;
        if (moved != joint)
        {
            MoveSignals(joint, moved);
            RemoveJoint(joint, heightAt);
        }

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
        _circuits ??= new TrackCache<TrackSegment, TrackCircuit>(this);
        if (_circuits.TryGetValue(segment, out var known))
            return known;
        var stamp = _circuits.Stamp;

        // (Out from it through every node but a joint.)
        var segments = new List<TrackSegment> { segment };
        var seen = new HashSet<TrackSegment> { segment };
        for (var k = 0; k < segments.Count; k++)
            foreach (var node in (ReadOnlySpan<TrackNode>)[segments[k].From, segments[k].To])
            {
                if (EndsCircuit(node))
                    continue;
                foreach (var next in node.Segments)
                    if (TrackCircuit.IsDark(next) == TrackCircuit.IsDark(segment) && seen.Add(next))
                        segments.Add(next);
            }

        var joints = segments.SelectMany(s => (TrackNode[])[s.From, s.To]).Where(EndsCircuit).Distinct().ToList();
        var circuit = new TrackCircuit(segments, joints, segments.Sum(s => s.Part.Length));
        _circuits.SetAll(segments, circuit, segments.Select(s => s.Tile), stamp);
        return circuit;
    }

    /// Whether circuits end at a node: a joint, or the middle of a controlled crossover.
    private bool EndsCircuit(TrackNode node)
    {
        if (node.CircuitJoint)
            return true;
        if (node.Segments.Count != 2 || JunctionOfLeg(node.Segments[0]) is not { Kind: JunctionKind.Crossover, Controlled: true } junction)
            return false;
        var middle = junction.Legs.Length / 2;
        var (a, b) = (Array.IndexOf(junction.Legs, node.Segments[0].Id), Array.IndexOf(junction.Legs, node.Segments[1].Id));
        return Math.Min(a, b) == middle - 1 && Math.Max(a, b) == middle;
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

    /// Whether a circuit can be split into blocks at all: no junction's points in it, no branch, no ring.
    public bool Splittable(TrackCircuit circuit) => Chain(circuit) is not null;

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
