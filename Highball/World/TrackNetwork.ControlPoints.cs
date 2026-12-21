namespace Highball.World;

/// Laying out signalling as a railroad's signal engineers would: a control point round a junction (MakeControlPoint), and the automatic
/// block signals on the track between control points (SignalStretch), spaced so a train can stop in the distance its signals give it.
public sealed partial class TrackNetwork
{
    /// How far out from a control point's switches its signals stand, past the last points or fouling point (metres); how far along the
    /// track from a junction another's taken as the same control point's (metres); how many junctions one has at most.
    public const double ControlPointClear = 30.0, ControlPointReach = 150.0;

    private const int MostInControlPoint = 16;

    /// The design train a stretch's blocks are spaced for: a heavy loaded freight's full service rate on level track (m/s², about a
    /// quarter of a mph a second), and the time before its brakes take hold (seconds: the engineer's reaction and the brake pipe's
    /// propagation).
    private const double DesignBraking = 0.12, DesignReaction = 10.0;

    /// The speed a stretch with no speed limits set is spaced for (mph: an ordinary main line's).
    private const double DesignSpeed = 50.0;

    /// A control point made round a junction, as part of the change being made: every junction within ControlPointReach of it along the
    /// track (a crossover's other end, a siding's switch beside it...) taken in with it; an insulated joint ControlPointClear out on
    /// each track leaving them (one already within that kept), so they're one circuit (the OS, the detector circuit); and at each joint a
    /// controlled signal governing into it, on the track's field side (FieldSide), its heads as its routes call for (SignalFor). Plain
    /// track between its own junctions is inside it (no joint or signal there). Tracks side by side leaving it the same way have their
    /// joints abreast (the main's brought to the siding's), their two signals on one signal bridge (BridgeOver; not a dwarf). The joints.
    /// With the ground's height (heightAt), its signal house too (PlaceHouse: house_8x12 beside its first junction, unless one's near).
    public List<TrackNode> MakeControlPoint(TrackJunction start, SignalType type, Func<double, double, double>? heightAt = null)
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

        // (Track running from one of its junctions to another's, plain track between their switches, is inside it too: the same circuit,
        // no joint or signal in it.)
        {
            var region = RegionOf(cluster);
            var ends = region.SelectMany(x => (TrackNode[])[x.From, x.To]).ToHashSet();
            foreach (var (node, leaving) in exits)
            {
                var (walked, gone) = (new List<TrackSegment>(), 0.0);
                foreach (var (segment, part) in Walk(leaving, leaving.From == node ? 0.0 : 1.0, leaving.From == node))
                {
                    if (region.Contains(segment))
                        break;
                    walked.Add(segment);
                    gone += part.Length;
                    var end = Math.Abs(part.To.X - segment.To.X) + Math.Abs(part.To.Z - segment.To.Z) < 1e-3 ? segment.To : segment.From;
                    if (ends.Contains(end))
                    {
                        region.UnionWith(walked);
                        break;
                    }

                    if (end.CircuitJoint || gone > ControlPointReach)
                        break;
                }
            }

            exits = Exits(region);
        }

        // (Where each joint goes, worked out before any's put down: putting one down splits the track.)
        var places = new List<((double X, double Z) At, (double X, double Z) Out, TrackNode? There, TrackNode From, TrackSegment Leaving)>();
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
                places.Add(((there.X, there.Z), way, there, node, leaving));
            else if (at is { } p)
                places.Add((p, way, null, node, leaving));
        }

        // (A diamond's: out each way along both its tracks, as far as a train fouls the other and ControlPointClear on, or a joint before.)
        var crossings = places.Count;
        foreach (var diamond in cluster.Where(j => j.Kind == JunctionKind.Diamond && j.Crossing.Length == 2))
            foreach (var id in diamond.Crossing)
            {
                if (!_segments.TryGetValue(id, out var on))
                    continue;
                var t = on.Part.NearestShare(diamond.At);
                var reach = DiamondFouls(diamond) + ControlPointClear;
                foreach (var forward in (ReadOnlySpan<bool>)[true, false])
                {
                    var gone = 0.0;
                    foreach (var (segment, part) in Walk(on, t, forward))
                    {
                        if (gone + part.Length >= reach)
                        {
                            var s = (reach - gone) / Math.Max(part.Length, 1e-9);
                            places.Add((part.At(s), part.DirectionAt(s), null, segment.From, segment));
                            break;
                        }

                        gone += part.Length;
                        var end = Math.Abs(part.To.X - segment.To.X) + Math.Abs(part.To.Z - segment.To.Z) < 1e-3 ? segment.To : segment.From;
                        if (end.CircuitJoint)
                        {
                            places.Add(((end.X, end.Z), part.EndDirection() ?? (0.0, 0.0), end, segment.From, segment));
                            break;
                        }
                    }
                }
            }

        // (Tracks side by side leaving it the same way, a siding's beside the main's: their joints, and so their signals, abreast, the
        // main's (the track leaving from a junction's points) brought to where the siding's is, or both to the nearer in; on one bridge.)
        var abreast = new List<(int Kept, int Moved)>();
        var paired = new HashSet<int>();
        for (var i = 0; i < places.Count; i++)
            for (var j = i + 1; j < places.Count; j++)
            {
                var (a, b) = (places[i], places[j]);
                if (i >= crossings || j >= crossings || paired.Contains(i) || paired.Contains(j) || a.There is not null || b.There is not null ||
                    a.Out.X * b.Out.X + a.Out.Z * b.Out.Z < 0.995)
                    continue;
                var (dx, dz) = (b.At.X - a.At.X, b.At.Z - a.At.Z);
                var (along, across) = (dx * a.Out.X + dz * a.Out.Z, Math.Abs(dx * a.Out.Z - dz * a.Out.X));
                if (across < AbreastNearest || across > AbreastFarthest || Math.Abs(along) > AbreastReach)
                    continue;
                var (trunkA, trunkB) = (JunctionAt(a.From) is not null, JunctionAt(b.From) is not null);
                var (kept, moved) = trunkA != trunkB ? (trunkA ? (j, i) : (i, j)) : along > 0.0 ? (i, j) : (j, i);
                if (AbreastOf(places[moved].From, places[moved].Leaving, places[kept].At, places[kept].Out) is not var (at, way))
                    continue;
                places[moved] = (at, way, null, places[moved].From, places[moved].Leaving);
                abreast.Add((kept, moved));
                paired.Add(i);
                paired.Add(j);
            }

        var joints = new List<TrackNode>();
        var signals = new Dictionary<int, int>();
        for (var k = 0; k < places.Count; k++)
        {
            var (at, way, there, _, _) = places[k];
            var joint = there ?? (SegmentsNear(at, 0.5).MinBy(s => s.Part.DistanceTo(at)) is { } on ? PlaceJoint(on, at) : null);
            if (joint is null)
                continue;
            joints.Add(joint);
            // (Governing into the control point: onto the track at the joint leading back the way the joint was walked out from.)
            var onto = joint.Segments.MaxBy(s => Leaving(s, joint) is var d ? -(d.X * way.Item1 + d.Z * way.Item2) : double.MinValue);
            if (onto is null || SignalsAt(joint).Any(s => FacingSegment(s) == onto))
                continue;
            var signal = PlaceSignal(joint, onto, FieldSide(joint, onto), type);
            if (signal.Kind != SignalKind.Controlled)
                Replace(signal, signal with { Kind = SignalKind.Controlled });
            signals[k] = signal.Id;
        }

        foreach (var (kept, moved) in abreast)
            if (signals.TryGetValue(kept, out var keptId) && signals.TryGetValue(moved, out var movedId))
                BridgeOver(_signals[movedId], _signals[keptId]);

        if (heightAt is not null && joints.Count > 0 && places.Count > 0)
            PlaceHouse("house_8x12", start.At, places[0].Out, Hand.Right, heightAt, ControlHouseNear);

        return joints;
    }

    /// How far either way of a diamond's crossing a train fouls the other track: till the tracks' middles are DiamondClear apart (about
    /// 13 ft), MostFouling at most however shallow the angle.
    public static double DiamondFouls(TrackJunction diamond) =>
        Math.Min(MostFouling, DiamondClear / Math.Max(Math.Sin(diamond.Angle * Math.PI / 180.0), 0.05));

    private const double DiamondClear = 4.0, MostFouling = 60.0;

    /// How far apart side by side tracks leaving a control point the same way can be and their signals still be put abreast (metres:
    /// those a signal bridge reaches over), and how far apart along the track their joints can be to start with.
    private const double AbreastNearest = 3.5, AbreastFarthest = 5.5, AbreastReach = 150.0;

    /// How near a control point's switches a joint brought abreast of another's can be (metres, along its track from where it leaves).
    private const double AbreastClear = 3.0;

    /// Where on track leaving a control point (from a node, on a segment) it's abreast of a place on another (square to the way that
    /// one leaves, outward), and the way it runs there: none nearer than AbreastClear, past a joint, or not within reach.
    private ((double X, double Z) At, (double X, double Z) Way)? AbreastOf(TrackNode from, TrackSegment leaving, (double X, double Z) target,
        (double X, double Z) way)
    {
        var gone = 0.0;
        double Ahead(TrackPart part, double t) => part.At(t) is var p ? (p.X - target.X) * way.X + (p.Z - target.Z) * way.Z : 0.0;
        foreach (var (segment, part) in Walk(leaving, leaving.From == from ? 0.0 : 1.0, leaving.From == from))
        {
            if (Ahead(part, 0.0) <= 0.0 && Ahead(part, 1.0) >= 0.0)
            {
                var (lo, hi) = (0.0, 1.0);
                for (var n = 0; n < 40; n++)
                {
                    var mid = (lo + hi) * 0.5;
                    (lo, hi) = Ahead(part, mid) < 0.0 ? (mid, hi) : (lo, mid);
                }

                return gone + lo * part.Length < AbreastClear ? null : (part.At(lo), part.DirectionAt(lo));
            }

            gone += part.Length;
            var end = Math.Abs(part.To.X - segment.To.X) + Math.Abs(part.To.Z - segment.To.Z) < 1e-3 ? segment.To : segment.From;
            if (end.CircuitJoint || gone > ControlPointClear + AbreastReach)
                return null;
        }

        return null;
    }

    /// A signal bridge's ends out from the track it's started on: its leg's and its arm's (the gantry's: its first track 2.286 m from
    /// its middle, its arm reaching over a second beside it).
    public const double BridgeLegPast = 8.85 - 2.286, BridgeArmPast = 2.96 + 2.286;

    /// Two signals abreast on side by side tracks put up on one signal bridge, as part of the change being made, as the editor puts one
    /// down: started on the first's track, its leg out past it, its arm over the second's; its front (where the heads hang) the way they
    /// face. None if either's a dwarf or on a bridge already.
    private void BridgeOver(TrackSignal first, TrackSignal second)
    {
        if (first.Dwarf || second.Dwarf || first.Bridge != 0 || second.Bridge != 0 || !_nodes.TryGetValue(first.Joint, out var a) ||
            !_nodes.TryGetValue(second.Joint, out var b) || FacingSegment(first) is not { } onto)
            return;
        var way = Leaving(onto, a);
        var across = (X: way.Z, Z: -way.X);
        var reach = (b.X - a.X) * across.X + (b.Z - a.Z) * across.Z;
        var leg = reach >= 0.0 ? -1 : 1;
        var (from, to) = leg > 0 ? (-BridgeArmPast, BridgeLegPast) : (-BridgeLegPast, BridgeArmPast);
        var middle = (from + to) * 0.5;
        var bridge = new RouteObject
        {
            Kind = ObjectKind.SignalBridge, Model = "bridge", X = a.X + across.X * middle, Y = a.Y, Z = a.Z + across.Z * middle,
            Heading = BearingOf(way), Span = to - from, Leg = leg,
        };
        if (MastOf(first) is { } mast && mast.Way.X * WayOf(bridge.Heading).X + mast.Way.Z * WayOf(bridge.Heading).Z > 0.0)
            bridge = bridge with { Heading = (bridge.Heading + 180.0) % 360.0, Leg = -bridge.Leg };
        var placed = PlaceObject(bridge);
        Replace(first, first with { Bridge = placed.Id });
        Replace(second, second with { Bridge = placed.Id });
    }

    /// The track a control point's junctions are made of: their legs. (Not a diamond's: the tracks it crosses run on through it, often a
    /// long way; its joints are put out from the crossing itself: CrossingPlaces.)
    private HashSet<TrackSegment> RegionOf(List<TrackJunction> cluster)
    {
        var region = new HashSet<TrackSegment>();
        foreach (var junction in cluster)
            foreach (var id in junction.Legs)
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
    /// it's walked.
    public List<(TrackSegment Segment, TrackPart Part)> StretchOf(TrackSegment segment)
    {
        List<(TrackSegment, TrackPart)> Out(bool forward)
        {
            var parts = new List<(TrackSegment, TrackPart)>();
            foreach (var (s, part) in Walk(segment, forward ? 0.0 : 1.0, forward))
            {
                if (s != segment && IsLeg(s))
                    break;
                parts.Add((s, part));
                var end = Math.Abs(part.To.X - s.To.X) + Math.Abs(part.To.Z - s.To.Z) < 1e-3 ? s.To : s.From;
                if (_atPoints.ContainsKey(end.Id))
                    break;
                if (end.CircuitJoint && SignalsAt(end).Any(g => g.Kind == SignalKind.Controlled))
                    break;
            }

            return parts;
        }

        var ahead = Out(true);
        var behind = Out(false);
        // (Behind walked back from the segment: turned round to run from the stretch's start, the segment's own part once.)
        var chain = behind.Skip(1).Reverse().Select(p => (p.Item1, p.Item2.Reversed())).ToList();
        chain.AddRange(ahead);
        return chain;
    }

    /// The automatic block signals on a stretch of plain track between control points (StretchOf), laid out afresh as part of the change
    /// being made: its automatic signals and the joints they stood at taken away; then joints spaced evenly along it, each block as long
    /// as wanted (metres: the editor's block length) but never shorter than the design train's stopping distance at the stretch's speed
    /// (its highest limit, else DesignSpeed) on its steepest falling grade either way (three-aspect); where two blocks that long won't
    /// fit, at least half that (four-aspect, so two blocks give the distance); and at each
    /// joint an automatic signal each way, on the track's field side (FieldSide): every stretch is signalled both ways, and which way trains go on it
    /// is set by the dispatcher clearing a control point's signal into it (Interlocking's traffic). How many blocks it's in now, and
    /// whether it's four-aspect.
    public (int Blocks, bool FourAspect) SignalStretch(TrackSegment segment, SignalType type, Func<double, double, double> heightAt, double wanted = 0.0)
    {
        var chain = StretchOf(segment);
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
        var blocks = (int)Math.Floor(length / Math.Max(stopping, wanted));
        var four = false;
        if (length < stopping * 2.0)
        {
            blocks = (int)Math.Floor(length / Math.Max(stopping * 0.5, wanted));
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
            RemoveCasesBy(node);
            foreach (var signal in SignalsAt(node).ToList())
                RemoveSignal(signal);
            if (_nodes.ContainsKey(node.Id))
                RemoveJoint(node, heightAt);
        }

        var placed = new List<int>();
        foreach (var (at, way) in places)
        {
            if (SegmentsNear(at, 0.5).MinBy(s => s.Part.DistanceTo(at)) is not { } on || PlaceJoint(on, at) is not { } joint)
                continue;
            Hand? caseSide = null;
            foreach (var sign in (ReadOnlySpan<double>)[1.0, -1.0])
            {
                var onto = joint.Segments.MaxBy(s => Leaving(s, joint) is var d ? sign * (d.X * way.X + d.Z * way.Z) : double.MinValue);
                if (onto is null || SignalsAt(joint).Any(s => FacingSegment(s) == onto))
                    continue;
                var hand = FieldSide(joint, onto);
                var signal = PlaceSignal(joint, onto, hand, type);
                Replace(signal, signal with { Kind = SignalKind.Automatic, Aspects = four ? 4 : 3 });
                placed.Add(signal.Id);
                // (The case on the first's side, as the track's way runs: its hand turned for the way it faces.)
                caseSide ??= sign > 0.0 ? hand : hand == Hand.Right ? Hand.Left : Hand.Right;
            }

            // (The pair's relay case beside them.)
            if (caseSide is { } caseHand)
                PlaceCase(joint, way, caseHand, heightAt);
        }

        // (Once they're all in, each given the heads its aspects take (HeadsOf: four-aspect's Advance Approach, a route to the end of the
        // track's Restricting), and so the control point signals at the stretch's ends governing into it, their own type kept.)
        var into = new HashSet<int>(placed);
        var ends = chain.SelectMany(c => (TrackNode[])[c.Segment.From, c.Segment.To]).ToHashSet();
        var stretch = chain.Select(c => c.Segment).ToHashSet();
        foreach (var node in ends)
            foreach (var signal in SignalsAt(node))
                if (signal.Kind == SignalKind.Controlled && FacingSegment(signal) is { } onto && stretch.Contains(onto))
                    into.Add(signal.Id);
        foreach (var id in into)
            if (_signals.TryGetValue(id, out var signal) && FacingSegment(signal) is { } onto && signal.Heads.Length > 0 && !signal.Dwarf)
                if (HeadsOf(signal, onto, signal.Heads[0]) is var heads && !heads.SequenceEqual(signal.Heads))
                    Replace(signal, signal with { Heads = heads });

        return (blocks, four);
    }
}
