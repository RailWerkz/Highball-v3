namespace Highball.World;

/// How much a curve's outer rail is raised (its cant, or superelevation, in inches), and the spirals that ease into it: from the
/// curve's degrees and the speed it's run at, as AREMA has it. Equilibrium cant is 0.0007 D V² (D degrees of curvature, V mph);
/// track's canted 3" less than that (the unbalance trains are allowed), never more than 6" or less than nothing, and none on yards,
/// sidings and industry track. A spiral's long enough to ramp its cant in at no more than 1" in 62 ft and no faster than 1.25" a
/// second at speed (1.63 E V ft), and to bring its unbalance in gently (1.22 Eu V ft). A curve with no spiral at an end has its cant run
/// off along the straight track beyond that end instead, over the same length (62 E and 1.63 E V ft), full where the curve starts.
public static class TrackCant
{
    /// The most cant laid and the unbalance allowed, inches.
    public const double MaxCant = 6.0, Unbalance = 3.0;

    /// Standard gauge, and the distance between the rails' centres that cant's measured over (4' 11"), metres.
    public const double Gauge = 1.4351, RailCentres = 1.4986;

    public const double MetresPerInch = 0.0254, FeetPerMetre = 1.0 / 0.3048;

    /// The fastest each kind of track's run (mph), where its speed limit isn't set.
    public static double TrackSpeed(string trackType) => trackType switch
    {
        "Main" => 70.0,
        "Branch" => 40.0,
        "Siding" => 20.0,
        _ => 10.0,
    };

    /// Whether a kind of track is canted at all (main and branch lines; not yards, sidings or industry track).
    public static bool Canted(string trackType) => trackType is "Main" or "Branch";

    /// The speed a curve's laid for (mph): its kind's own (or its speed limit, where set), no faster than it can be run at the most cant
    /// and unbalance.
    public static double DesignSpeed(string trackType, double radius, double? speedLimit = null)
    {
        var speed = speedLimit ?? TrackSpeed(trackType);
        if (radius <= 0.0 || double.IsInfinity(radius))
            return speed;
        return Math.Min(speed, Math.Sqrt((MaxCant + Unbalance) / (0.0007 * TrackGeometry.DegreesOf(radius))));
    }

    /// The cant that balances a curve of a radius at a speed (inches): a train there feels no sideways pull.
    public static double Equilibrium(double radius, double mph) =>
        radius <= 0.0 || double.IsInfinity(radius) ? 0.0 : 0.0007 * TrackGeometry.DegreesOf(radius) * mph * mph;

    /// The cant laid on a curve of a radius for a speed (inches): equilibrium less the unbalance allowed, 0 to 6".
    public static double Auto(double radius, double mph) => Math.Clamp(Equilibrium(radius, mph) - Unbalance, 0.0, MaxCant);

    /// The speed a curve balances at with so much cant (mph).
    public static double BalanceSpeed(double radius, double cant) =>
        radius <= 0.0 || double.IsInfinity(radius) ? double.PositiveInfinity : Math.Sqrt(Math.Max(cant, 0.0) / (0.0007 * TrackGeometry.DegreesOf(radius)));

    /// The cant a curve segment's laid with (inches): what's set on it, or worked out for its speed (spiral or none: with none, it's ramped
    /// in along the straight beyond, RunOffAt); none on anything but a curve.
    public static double Of(TrackSegment segment)
    {
        if (!segment.Part.Curve || segment.Paved != Paving.None)
            return 0.0;
        if (segment.Cant is { } set)
            return set;
        if (!Canted(segment.TrackType))
            return 0.0;
        return Auto(segment.Part.Radius, DesignSpeed(segment.TrackType, segment.Part.Radius, segment.SpeedLimit));
    }

    /// The cant a share t of the way along a segment (inches; plus: its right rail raised, as it runs from its From; the outer rail's
    /// the one raised, so a curve turning right (plus curvature) has its left raised, minus): a curve's all the way along; a spiral's
    /// ramped in with its curvature to what's set on it (or worked out for its tightest end), so it's full where it meets its curve
    /// and none where it meets its straight; on a straight or a curve with no cant of its own, the run-off of a canted curve it leads on to (RunOffAt); and all of it
    /// run off to none where a junction's level track starts (Flattened), a junction's legs level.
    public static double At(TrackSegment segment, double t)
    {
        if (segment.Leg || segment.Paved != Paving.None)
            return 0.0;
        var cant = Unflattened(segment, t);
        return cant == 0.0 ? 0.0 : cant * Flattened(segment, t, cant);
    }

    /// The cant a share t of the way along a segment, as it's laid (At), before it's run off to a junction.
    private static double Unflattened(TrackSegment segment, double t)
    {
        var part = segment.Part;
        if (part.Curve && Of(segment) is var own && own > 0.0)
            return MetCant(segment, t, -Math.Sign(part.Sweep) * own);
        if (!part.Spiral)
            return RunOffAt(segment, t);
        var (tight, curve) = WholeSpiral(segment);
        if (tight < 1e-9)
            return 0.0;
        // (Full where it meets its curve: that curve's own cant, so they meet without a step; with none, what's set on it or worked out.)
        var full = curve is not null && Of(curve) is var met && met > 0.0 ? met
            : segment.Cant ?? (Canted(segment.TrackType) ? Auto(1.0 / tight, DesignSpeed(segment.TrackType, 1.0 / tight, segment.SpeedLimit)) : 0.0);
        return -full * part.CurvatureAt(t) / tight;
    }

    /// The tightest curvature of the whole spiral a piece of spiral's part of (walking on over the pieces it's cut into, where they meet
    /// at the same curvature), so every piece ramps the same; and the curve it eases into at that end, if it meets one there.
    private static (double Tight, TrackSegment? Curve) WholeSpiral(TrackSegment spiral)
    {
        var tight = Math.Max(Math.Abs(spiral.Part.K0), Math.Abs(spiral.Part.K1));
        TrackSegment? curve = null;
        foreach (var ahead in (ReadOnlySpan<bool>)[true, false])
        {
            var (node, from) = (ahead ? spiral.To : spiral.From, spiral);
            for (var k = 0; k < 16 && node.Segments.Count == 2; k++)
            {
                var here = Math.Abs(from.From == node ? from.Part.K0 : from.Part.K1);
                var next = node.Segments[0] == from ? node.Segments[1] : node.Segments[0];
                if (next.Part.Curve && Math.Abs(1.0 / next.Part.Radius - here) < 1e-6 + here * 1e-3)
                {
                    curve = next;
                    break;
                }

                // (Pieces of one spiral meet at the same curvature, never none: two spirals meeting at none are two.)
                if (!next.Part.Spiral || here < 1e-9 || Math.Abs(Math.Abs(next.From == node ? next.Part.K0 : next.Part.K1) - here) > 1e-6 + here * 1e-3)
                    break;
                tight = Math.Max(tight, Math.Max(Math.Abs(next.Part.K0), Math.Abs(next.Part.K1)));
                (node, from) = (TrackNetwork.Other(next, node), next);
            }
        }

        return (tight, curve);
    }

    /// A canted curve's cant (its own, signed as Unflattened) where it meets another canted curve straight on with a different cant (a
    /// compound or reverse curve, no spiral between): ramped evenly to half way between the two at the joint, over half as long as the
    /// difference would run off (RunOff), so there's no step; its own where there's none in reach.
    private static double MetCant(TrackSegment curve, double t, double own)
    {
        var cant = own;
        var length = curve.Part.Length;
        foreach (var ahead in (ReadOnlySpan<bool>)[true, false])
            if (CurveMet(curve, ahead, own) is var (walked, other))
            {
                var reach = Math.Max(RunOff(curve, Math.Abs(other - own)) * 0.5, 1.0);
                var away = walked + (ahead ? 1.0 - t : t) * length;
                cant += ((own + other) * 0.5 - own) * Math.Max(0.0, 1.0 - away / reach);
            }

        return cant;
    }

    /// The canted curve a canted curve meets straight on from one end (ahead: its To; or its From) with a different cant: how far from
    /// that end (walking on over the pieces of it cut at tiles' edges, the same cant), and its cant there (inches, signed the curve's way).
    private static (double Walked, double Cant)? CurveMet(TrackSegment curve, bool ahead, double own)
    {
        var (node, from, walked) = (ahead ? curve.To : curve.From, curve, 0.0);
        while (walked < RunOffReach && node.Segments.Count == 2)
        {
            var next = node.Segments[0] == from ? node.Segments[1] : node.Segments[0];
            if (next.Leg || !next.Part.Curve || Of(next) is not (var cant and > 0.0))
                return null;
            var entered = node == next.From;
            var signed = -Math.Sign(next.Part.Sweep) * cant * (entered == ahead ? 1.0 : -1.0);
            if (Math.Abs(signed - own) > 1e-3)
                return (walked, signed);
            (walked, node, from) = (walked + next.Part.Length, TrackNetwork.Other(next, node), next);
        }

        return null;
    }

    /// How much of a canted place's cant's kept (0 to 1) for a junction ahead or behind: a turnout's laid level, so the cant's run off
    /// to none where its own track starts (its points, or past them where its long ties end): kept under a ramp rising from there as
    /// steeply as cant's ramped in (Ramp, at the speed of the track that meets the junction), so it's one ramp, unbroken, whatever
    /// the pieces of track it's over (inside a curve where it must be: a curve leading straight into a turnout); all of it, with none in reach.
    private static double Flattened(TrackSegment segment, double t, double cant)
    {
        var length = segment.Part.Length;
        var most = Math.Abs(cant) / Ramp(FastestRamp);
        var kept = 1.0;
        if (JunctionBeyond(segment, true, most) is var (ahead, va))
            kept = Math.Min(kept, (ahead + (1.0 - t) * length) * Ramp(va) / Math.Abs(cant));
        if (JunctionBeyond(segment, false, most) is var (behind, vb))
            kept = Math.Min(kept, (behind + t * length) * Ramp(vb) / Math.Abs(cant));
        return Math.Clamp(kept, 0.0, 1.0);
    }

    /// How steeply cant's ramped at a speed (inches a metre): no steeper than 1" in 62 ft, and no faster than 1.25" a second (1.63 V ft
    /// an inch).
    private static double Ramp(double mph) => FeetPerMetre / Math.Max(62.0, 1.63 * mph);

    /// The fastest a ramp to a junction's worked out for (mph): how far to look for one.
    private const double FastestRamp = 110.0;

    /// Whether a segment only has a canted curve's run-off on it, if any cant (RunOffAt): a straight, or a curve with no cant of its own.
    private static bool RunsOff(TrackSegment segment) => !segment.Part.Spiral && (!segment.Part.Curve || Of(segment) <= 0.0);

    /// How far beyond an end of a segment (ahead: its To; or its From) a junction's level track starts (metres: its points, where more
    /// than two segments meet, or the end of one of its legs; less, or below nothing, inside the segment, as far as a turnout's own
    /// track reaches this way past that), walking on through plain joints over any track; none within so far, or the track ending first.
    private static (double Distance, double Speed)? JunctionBeyond(TrackSegment segment, bool ahead, double reach)
    {
        var (node, from, walked) = (ahead ? segment.To : segment.From, segment, 0.0);
        while (walked < reach + LevelMost)
        {
            // (The speed of the track met at the junction: the same for every piece walked to it this way, so the ramp's one.)
            var speed = DesignSpeed(from.TrackType, double.PositiveInfinity, from.SpeedLimit);
            if (node.Segments.Count > 2)
                return (walked - LevelPast(node, from), speed);
            if (node.Segments.Count < 2)
                return null;
            var next = node.Segments[0] == from ? node.Segments[1] : node.Segments[0];
            if (next.Leg)
                return (walked - LevelPastLeg(node, next), speed);
            (walked, node, from) = (walked + next.Part.Length, TrackNetwork.Other(next, node), next);
        }

        return null;
    }

    /// The furthest a turnout's own track reaches from its points (metres), and a little.
    private const double LevelMost = 100.0;

    /// How far past a turnout's points its own track (its long ties, laid level) reaches along a segment out of them: straight on; none
    /// the other way from the points, or where none of what meets there's a leg.
    private static double LevelPast(TrackNode points, TrackSegment segment)
    {
        var way = TrackNetwork.Leaving(segment, points);
        var most = 0.0;
        foreach (var leg in points.Segments)
            if (leg.Leg && leg.Part.Curve && TrackNetwork.Leaving(leg, points) is var out_ && out_.X * way.X + out_.Z * way.Z > 0.0)
                most = Math.Max(most, Parting(points, leg, way).Along);
        return most;
    }

    /// How far past a leg's end (a node) its turnout's own track reaches: where the leg's only its curve, ending before its ties do.
    private static double LevelPastLeg(TrackNode end, TrackSegment leg)
    {
        var (node, length) = (TrackNetwork.Other(leg, end), leg.Part.Length);
        while (node.Segments.Count == 2 && TrackNetwork.Beyond(node, leg) is { Leg: true } next && length < LevelMost)
            (leg, node, length) = (next, TrackNetwork.Other(next, node), length + next.Part.Length);
        if (node.Segments.Count < 3 || !leg.Part.Curve)
            return 0.0;
        var out_ = TrackNetwork.Leaving(leg, node);
        foreach (var straight in node.Segments)
            if (!straight.Leg && TrackNetwork.Leaving(straight, node) is var way && out_.X * way.X + out_.Z * way.Z > 0.0)
                return Math.Max(0.0, Parting(node, leg, way).Off - length);
        return 0.0;
    }

    /// Where a turnout's two routes have parted enough for ties of their own (TurnoutMesh.Apart): how far along the straight (the way
    /// it leaves the points), and how far along the leg and the track on from it.
    private static (double Along, double Off) Parting(TrackNode points, TrackSegment leg, (double X, double Z) way)
    {
        double Out((double X, double Z) p) => Math.Abs((p.X - points.X) * -way.Z + (p.Z - points.Z) * way.X);
        double Along((double X, double Z) p) => (p.X - points.X) * way.X + (p.Z - points.Z) * way.Z;
        var (node, gone) = (points, 0.0);
        while (true)
        {
            var (end, length) = (TrackNetwork.Other(leg, node), leg.Part.Length);
            if (Out((end.X, end.Z)) >= TurnoutMesh.Apart)
            {
                var (near, far) = (0.0, 1.0);
                for (var k = 0; k < 12; k++)
                {
                    var mid = (near + far) * 0.5;
                    if (Out(leg.Part.At(leg.From == node ? mid : 1.0 - mid)) >= TurnoutMesh.Apart)
                        far = mid;
                    else
                        near = mid;
                }

                return (Along(leg.Part.At(leg.From == node ? far : 1.0 - far)), gone + far * length);
            }

            gone += length;
            if (gone > LevelMost || end.Segments.Count != 2)
                return (Along((end.X, end.Z)), gone);
            (leg, node) = (TrackNetwork.Beyond(end, leg), end);
        }
    }

    /// A segment's cant along it as points to run evenly between (shares of the way along it, inches, as At), or none where it has
    /// none: its ends, and on a straight, where a run-off starts or ends along it.
    public static (double T, double Inches)[]? Along(TrackSegment segment)
    {
        var shares = new List<double> { 0.0, 1.0 };
        var length = segment.Part.Length;
        if (RunsOff(segment))
        {
            if (CurveBeyond(segment, false) is var (db, _, lb) && lb - db > 0.0 && lb - db < length)
                shares.Add((lb - db) / length);
            if (CurveBeyond(segment, true) is var (da, _, la) && la - da > 0.0 && la - da < length)
                shares.Add(1.0 - (la - da) / length);
        }
        else if (segment.Part.Curve && Of(segment) is var own && own > 0.0)
        {
            // (Where its ramp to a canted curve it meets starts along it, MetCant.)
            var signed = -Math.Sign(segment.Part.Sweep) * own;
            foreach (var ahead in (ReadOnlySpan<bool>)[true, false])
                if (CurveMet(segment, ahead, signed) is var (walked, other) && Math.Max(RunOff(segment, Math.Abs(other - signed)) * 0.5, 1.0) - walked is var inside &&
                    inside > 0.0 && inside < length)
                    shares.Add(ahead ? 1.0 - inside / length : inside / length);
        }

        // (Where it's run off to a junction: from where that starts, in steps (on a straight its run-off's own ramp's over it too).)
        var most = shares.Select(t => Math.Abs(Unflattened(segment, t))).Max();
        if (most > 0.0)
        {
            foreach (var ahead in (ReadOnlySpan<bool>)[true, false])
                if (JunctionBeyond(segment, ahead, most / Ramp(FastestRamp)) is var (beyond, speed) && most / Ramp(speed) is var reach && reach - beyond > 0.0)
                {
                    var from = Math.Clamp((reach - beyond) / length, 0.0, 1.0);
                    if (Math.Clamp(-beyond / length, 0.0, 1.0) is var level and > 0.0)
                        shares.Add(ahead ? 1.0 - level : level);
                    for (var k = 0; k <= RunOffSteps; k++)
                    {
                        var share = from * k / RunOffSteps;
                        shares.Add(ahead ? 1.0 - share : share);
                    }
                }
        }

        shares = [.. shares.Distinct().Order()];

        var points = shares.Select(t => (T: t, Inches: At(segment, t))).ToArray();
        return points.Any(p => p.Inches != 0.0) ? points : null;
    }

    /// How many steps a run-off to a junction's drawn in along a segment.
    private const int RunOffSteps = 6;

    /// How far a straight's walked along for the canted curves it leads on to (metres): past the longest run-off there can be.
    private const double RunOffReach = 400.0;

    /// The cant a share t of the way along a straight, or a curve with no cant of its own (inches, as At): where it leads on (through
    /// plain joints, over more such track) to a canted curve with no spiral at that end, ramped evenly from none, so far back from the curve, to the curve's
    /// cant where it starts (RunOff); from both ends where there's one each way. Where two such curves are too close for each run-off
    /// to have its whole length (reverse curves, or two the same way, a short straight between), evenly from one's cant to the other's.
    private static double RunOffAt(TrackSegment straight, double t)
    {
        var behind = CurveBeyond(straight, false);
        var ahead = CurveBeyond(straight, true);
        if (behind is null && ahead is null)
            return 0.0;
        var length = straight.Part.Length;
        var s = Math.Clamp(t, 0.0, 1.0) * length;
        if (behind is var (db, cb, lb) && ahead is var (da, ca, la) && lb + la > db + length + da)
            return cb + (ca - cb) * (db + s) / (db + length + da);
        var cant = 0.0;
        if (behind is var (d0, c0, l0))
            cant += c0 * Math.Max(0.0, 1.0 - (d0 + s) / l0);
        if (ahead is var (d1, c1, l1))
            cant += c1 * Math.Max(0.0, 1.0 - (d1 + length - s) / l1);
        return cant;
    }

    /// How long a curve's cant's run off over along the straight beyond an end of it with no spiral (metres): as long as a spiral
    /// would ramp it in, no steeper than 1" in 62 ft and no faster than 1.25" a second at the speed it's laid for.
    public static double RunOff(TrackSegment curve, double cant)
    {
        var v = DesignSpeed(curve.TrackType, curve.Part.Curve ? curve.Part.Radius : double.PositiveInfinity, curve.SpeedLimit);
        return Math.Max(62.0 * cant, 1.63 * cant * v) / FeetPerMetre;
    }

    /// The canted curve (or spiral canted at its near end) a straight (or a curve with no cant of its own) leads on to from one end (ahead: its To; or its From), if there is one in reach: how far
    /// from that end it starts (metres), its cant there (inches, as At along the straight), and how long its run-off is.
    /// (Walked every time a straight's cant's asked for, a wheel at a time each frame, so without making anything.)
    private static (double Distance, double Cant, double Length)? CurveBeyond(TrackSegment straight, bool ahead)
    {
        var walk = new Walk(ahead ? straight.To : straight.From, straight);
        while (walk.Next() is { } next)
        {
            if (RunsOff(next))
                continue;
            var entered = walk.Node == next.From;
            // (A spiral that's still canted at this end (one between two curves) runs off as a curve does; one that's eased to none, nothing to.)
            var cant = next.Part.Spiral ? Math.Abs(Unflattened(next, entered ? 0.0 : 1.0)) : Of(next);
            if (cant < 1e-3)
                return null;
            // (Its cant as it runs, turned to the straight's way: the same way where, walking on from the straight, it's entered at
            // its From going ahead, or at its To going back.)
            return (walk.Walked, Unflattened(next, entered ? 0.0 : 1.0) * (entered == ahead ? 1.0 : -1.0), RunOff(next, cant));
        }

        return null;
    }

    /// The tiles of the straights whose run-off a segment's change can change (those it leads straight on to from either end, as
    /// CurveBeyond walks), so they're built again with it.
    public static IEnumerable<Tile> RunOffTiles(TrackSegment segment)
    {
        var tiles = new List<Tile>();
        foreach (var start in (TrackNode[])[segment.From, segment.To])
        {
            var walk = new Walk(start, segment);
            while (walk.Next() is { } next)
                if (RunsOff(next))
                    tiles.Add(next.Tile);

            // (And the track on from it every way as far as a run-off to a junction can reach (out from a junction's points too): its
            // cant's run off to that junction's points.)
            foreach (var first in start.Segments)
            {
                if (first == segment)
                    continue;
                tiles.Add(first.Tile);
                var (node, from, walked) = (TrackNetwork.Other(first, start), first, first.Part.Length);
                while (walked < RunOffReach && node.Segments.Count == 2)
                {
                    var next = node.Segments[0] == from ? node.Segments[1] : node.Segments[0];
                    tiles.Add(next.Tile);
                    (walked, node, from) = (walked + next.Part.Length, TrackNetwork.Other(next, node), next);
                }
            }
        }

        return tiles;
    }

    /// A walk on from a segment through one of its nodes: through plain joints (where only two meet), over straight track and curves with no cant of their own, up to the
    /// first segment that isn't straight and no further than RunOffReach. Node: the node the last segment given was entered at;
    /// Walked: how far that is from the start (metres).
    private struct Walk(TrackNode node, TrackSegment from)
    {
        public TrackNode Node = node;
        public double Walked;
        private TrackSegment _from = from;
        private TrackSegment? _last;

        /// The next segment along, or none at the walk's end.
        public TrackSegment? Next()
        {
            if (_last is not null)
            {
                if (!RunsOff(_last))
                    return null;
                (Walked, Node, _from) = (Walked + _last.Part.Length, TrackNetwork.Other(_last, Node), _last);
            }

            if (Node is null || Walked > RunOffReach || Node.Segments.Count > 2)
                return null;
            _last = null;
            foreach (var segment in Node.Segments)
                if (segment != _from)
                    _last = segment;
            return _last;
        }
    }

    /// How long the spirals into and out of a curve of a radius should be (metres) on a kind of track at a speed: none under 25 mph or
    /// on track that isn't canted.
    public static double SpiralLength(string trackType, double radius, double? speedLimit = null)
    {
        if (!Canted(trackType))
            return 0.0;
        var v = DesignSpeed(trackType, radius, speedLimit);
        if (v < 25.0)
            return 0.0;
        var e = Auto(radius, v);
        var eu = Math.Clamp(Equilibrium(radius, v) - e, 0.0, Unbalance);
        var feet = Math.Max(Math.Max(1.63 * e * v, 1.22 * eu * v), 62.0 * e);
        return feet / FeetPerMetre;
    }
}
