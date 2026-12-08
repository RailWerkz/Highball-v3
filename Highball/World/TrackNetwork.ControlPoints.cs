namespace Highball.World;

/// Laying out signalling as a railroad's signal engineers would: a control point round a junction (MakeControlPoint), and the automatic
/// block signals on the track between control points (SignalStretch), spaced so a train can stop in the distance its signals give it.
public sealed partial class TrackNetwork
{
    /// How far out from a control point's switches its signals stand, past the last points or fouling point (metres); how far along the
    /// track from a junction another's taken as the same control point's (metres); how many junctions one has at most.
    public const double ControlPointClear = 30.0, ControlPointReach = 150.0;

    private const int MostInControlPoint = 16;

    /// The design train a stretch's blocks are spaced for: a loaded freight's full service rate on level track (m/s², about half a mph a
    /// second), and the time before its brakes take hold (seconds: the engineer's reaction and the brake pipe's propagation).
    private const double DesignBraking = 0.22, DesignReaction = 10.0;

    /// The speed a stretch with no speed limits set is spaced for (mph).
    private const double DesignSpeed = 40.0;

    /// A control point made round a junction, as part of the change being made: every junction within ControlPointReach of it along the
    /// track (a crossover's other end, a siding's switch beside it...) taken in with it; an insulated joint ControlPointClear out on
    /// each track leaving them (one already within that kept), so they're one circuit (the OS, the detector circuit); and at each joint a
    /// controlled signal governing into it, on the right of the track, its heads as its routes call for (SignalFor). The joints.
    public List<TrackNode> MakeControlPoint(TrackJunction start, SignalType type)
    {
        var cluster = new List<TrackJunction> { start };
        List<(TrackNode Node, TrackSegment Out)> exits;
        while (true)
        {
            var region = RegionOf(cluster);
            exits = Exits(region);
            var grew = false;
            foreach (var (node, leaving) in exits)
            {
                var gone = 0.0;
                foreach (var (segment, part) in Walk(leaving, leaving.From == node ? 0.0 : 1.0, leaving.From == node))
                {
                    if (JunctionOfLeg(segment) is { } leg && !cluster.Contains(leg) && cluster.Count < MostInControlPoint)
                    {
                        cluster.Add(leg);
                        grew = true;
                    }

                    gone += part.Length;
                    if (gone > ControlPointReach)
                        break;
                    var end = Math.Abs(part.To.X - segment.To.X) + Math.Abs(part.To.Z - segment.To.Z) < 1e-3 ? segment.To : segment.From;
                    if (JunctionAt(end) is { } points && !cluster.Contains(points) && cluster.Count < MostInControlPoint)
                    {
                        cluster.Add(points);
                        grew = true;
                    }

                    if (end.CircuitJoint)
                        break;
                }
            }

            if (!grew)
                break;
        }

        // (Where each joint goes, worked out before any's put down: putting one down splits the track.)
        var places = new List<((double X, double Z) At, (double X, double Z) Out, TrackNode? There)>();
        foreach (var (node, leaving) in exits)
        {
            var (gone, at, way) = (0.0, ((double X, double Z)?)null, (0.0, 0.0));
            TrackNode? there = null;
            foreach (var (segment, part) in Walk(leaving, leaving.From == node ? 0.0 : 1.0, leaving.From == node))
            {
                var end = Math.Abs(part.To.X - segment.To.X) + Math.Abs(part.To.Z - segment.To.Z) < 1e-3 ? segment.To : segment.From;
                if (gone + part.Length >= ControlPointClear)
                {
                    var t = (ControlPointClear - gone) / Math.Max(part.Length, 1e-9);
                    (at, way) = (part.At(t), part.DirectionAt(t));
                    break;
                }

                gone += part.Length;
                if (end.CircuitJoint)
                {
                    there = end;
                    way = part.EndDirection() ?? (0.0, 0.0);
                    break;
                }
            }

            if (there is not null)
                places.Add(((there.X, there.Z), way, there));
            else if (at is { } p)
                places.Add((p, way, null));
        }

        var joints = new List<TrackNode>();
        foreach (var (at, way, there) in places)
        {
            var joint = there ?? (SegmentsNear(at, 0.5).MinBy(s => s.Part.DistanceTo(at)) is { } on ? PlaceJoint(on, at) : null);
            if (joint is null)
                continue;
            joints.Add(joint);
            // (Governing into the control point: onto the track at the joint leading back the way the joint was walked out from.)
            var onto = joint.Segments.MaxBy(s => Leaving(s, joint) is var d ? -(d.X * way.Item1 + d.Z * way.Item2) : double.MinValue);
            if (onto is null || SignalsAt(joint).Any(s => FacingSegment(s) == onto))
                continue;
            var signal = PlaceSignal(joint, onto, Hand.Right, type);
            if (signal.Kind != SignalKind.Controlled)
                Replace(signal, signal with { Kind = SignalKind.Controlled });
        }

        return joints;
    }

    /// The track a control point's junctions are made of: their legs (a diamond's, the two segments it crosses).
    private HashSet<TrackSegment> RegionOf(List<TrackJunction> cluster)
    {
        var region = new HashSet<TrackSegment>();
        foreach (var junction in cluster)
            foreach (var id in junction.Legs.Concat(junction.Crossing))
                if (_segments.TryGetValue(id, out var segment))
                    region.Add(segment);
        return region;
    }

    /// Where track leaves some: each node of it with a segment not in it, and that segment.
    private static List<(TrackNode Node, TrackSegment Out)> Exits(HashSet<TrackSegment> region)
    {
        var exits = new List<(TrackNode, TrackSegment)>();
        foreach (var segment in region)
            foreach (var node in (ReadOnlySpan<TrackNode>)[segment.From, segment.To])
                foreach (var other in node.Segments)
                    if (!region.Contains(other) && !exits.Contains((node, other)))
                        exits.Add((node, other));
        return exits;
    }

    /// The stretch of plain track a segment's on, between control points: straight on both ways (Walk) to a junction's points or legs, a
    /// joint with a controlled signal, or the end of the track; in order from one end to the other, each segment with its part the way
    /// it's walked; and whether each end's a control point with a signal governing into the stretch (first, its start's; then its end's).
    public (List<(TrackSegment Segment, TrackPart Part)> Chain, bool FromStart, bool FromEnd) StretchOf(TrackSegment segment)
    {
        List<(TrackSegment, TrackPart)> Out(bool forward, out bool governed)
        {
            governed = false;
            var parts = new List<(TrackSegment, TrackPart)>();
            foreach (var (s, part) in Walk(segment, forward ? 0.0 : 1.0, forward))
            {
                if (s != segment && IsLeg(s))
                    break;
                parts.Add((s, part));
                var end = Math.Abs(part.To.X - s.To.X) + Math.Abs(part.To.Z - s.To.Z) < 1e-3 ? s.To : s.From;
                if (_atPoints.ContainsKey(end.Id))
                    break;
                if (end.CircuitJoint && SignalsAt(end).FirstOrDefault(g => g.Kind == SignalKind.Controlled && FacingSegment(g) == s) is not null)
                {
                    governed = true;
                    break;
                }

                if (end.CircuitJoint && SignalsAt(end).Any(g => g.Kind == SignalKind.Controlled))
                    break;
            }

            return parts;
        }

        var ahead = Out(true, out var fromEnd);
        var behind = Out(false, out var fromStart);
        // (Behind walked back from the segment: turned round to run from the stretch's start, the segment's own part once.)
        var chain = behind.Skip(1).Reverse().Select(p => (p.Item1, p.Item2.Reversed())).ToList();
        chain.AddRange(ahead);
        return (chain, fromStart, fromEnd);
    }

    /// The automatic block signals on a stretch of plain track between control points (StretchOf), laid out afresh as part of the change
    /// being made: its automatic signals and the joints they stood at taken away; then joints spaced evenly along it, each block at least
    /// the design train's stopping distance at the stretch's speed (its highest limit, else DesignSpeed) on its steepest falling grade
    /// either way (three-aspect); where two such blocks won't fit, half that (four-aspect, so two blocks give the distance); and at each
    /// joint an automatic signal each way the stretch is signalled (towards each end that's a control point governing into it; both, where
    /// neither is), on the right of the track. How many blocks it's in now, and whether it's four-aspect.
    public (int Blocks, bool FourAspect) SignalStretch(TrackSegment segment, SignalType type, Func<double, double, double> heightAt)
    {
        var (chain, fromStart, fromEnd) = StretchOf(segment);
        if (chain.Count == 0)
            return (1, false);
        var length = chain.Sum(c => c.Part.Length);

        // (The old automatics and their joints inside it taken away first.)
        var inside = new List<TrackNode>();
        for (var k = 0; k + 1 < chain.Count; k++)
        {
            var (s, part) = chain[k];
            var end = Math.Abs(part.To.X - s.To.X) + Math.Abs(part.To.Z - s.To.Z) < 1e-3 ? s.To : s.From;
            if (end.CircuitJoint && SignalsAt(end).All(g => g.Kind == SignalKind.Automatic))
                inside.Add(end);
        }

        // (The speed and grade it's spaced for, and so the stopping distance.)
        var mph = chain.Max(c => c.Segment.SpeedLimit ?? 0.0) is var most and > 0.0 ? most : DesignSpeed;
        var v = mph * 0.44704;
        var falling = 0.0;
        foreach (var (s, part) in chain)
        {
            var profile = ProfileOf(s);
            var grade = (profile.HeightAt(1.0) - profile.HeightAt(0.0)) / Math.Max(s.Part.Length, 1e-6);
            falling = Math.Max(falling, Math.Abs(grade));
        }

        var braking = Math.Max(DesignBraking - 9.81 * falling, 0.05);
        var stopping = v * v / (2.0 * braking) + v * DesignReaction;
        var blocks = (int)Math.Floor(length / stopping);
        var four = false;
        if (blocks < 2)
        {
            blocks = (int)Math.Floor(length / (stopping * 0.5));
            four = blocks >= 2;
        }

        blocks = Math.Max(blocks, 1);

        // (Where the joints go, before any's taken away or put down.)
        var places = new List<((double X, double Z) At, (double X, double Z) Way)>();
        var (next, walked) = (1, 0.0);
        foreach (var (_, part) in chain)
        {
            for (; next < blocks && next * length / blocks <= walked + part.Length; next++)
            {
                var t = (next * length / blocks - walked) / Math.Max(part.Length, 1e-9);
                places.Add((part.At(t), part.DirectionAt(t)));
            }

            walked += part.Length;
        }

        foreach (var node in inside)
        {
            foreach (var signal in SignalsAt(node).ToList())
                RemoveSignal(signal);
            if (_nodes.ContainsKey(node.Id))
                RemoveJoint(node, heightAt);
        }

        // (Signalled towards each end that's a control point governing in, both where neither is.)
        var (forward, backward) = fromStart || fromEnd ? (fromStart, fromEnd) : (true, true);
        foreach (var (at, way) in places)
        {
            if (SegmentsNear(at, 0.5).MinBy(s => s.Part.DistanceTo(at)) is not { } on || PlaceJoint(on, at) is not { } joint)
                continue;
            foreach (var (wanted, sign) in (ReadOnlySpan<(bool, double)>)[(forward, 1.0), (backward, -1.0)])
            {
                if (!wanted)
                    continue;
                var onto = joint.Segments.MaxBy(s => Leaving(s, joint) is var d ? sign * (d.X * way.X + d.Z * way.Z) : double.MinValue);
                if (onto is null || SignalsAt(joint).Any(s => FacingSegment(s) == onto))
                    continue;
                var signal = PlaceSignal(joint, onto, Hand.Right, type);
                Replace(signal, signal with { Kind = SignalKind.Automatic, Aspects = four ? 4 : 3 });
            }
        }

        return (blocks, four);
    }
}
