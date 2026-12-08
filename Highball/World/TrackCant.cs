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

    /// The cant a curve segment's laid with (inches): what's set on it, or worked out for its speed, where it has a spiral into or out
    /// of it (a curve with none isn't canted unless it's set: there's nowhere to ramp it in); none on anything but a curve.
    public static double Of(TrackSegment segment)
    {
        if (!segment.Part.Curve)
            return 0.0;
        if (segment.Cant is { } set)
            return set;
        if (!Canted(segment.TrackType) || !Spiralled(segment))
            return 0.0;
        return Auto(segment.Part.Radius, DesignSpeed(segment.TrackType, segment.Part.Radius, segment.SpeedLimit));
    }

    /// The cant a share t of the way along a segment (inches; plus: its right rail raised, as it runs from its From; the outer rail's
    /// the one raised, so a curve turning right (plus curvature) has its left raised, minus): a curve's all the way along; a spiral's
    /// ramped in with its curvature to what's set on it (or worked out for its tightest end), so it's full where it meets its curve
    /// and none where it meets its straight; on a straight, the run-off of a canted curve it leads straight on to (RunOffAt).
    public static double At(TrackSegment segment, double t)
    {
        var part = segment.Part;
        if (part.Curve)
            return -Math.Sign(part.Sweep) * Of(segment);
        if (!part.Spiral)
            return RunOffAt(segment, t);
        var tight = Math.Max(Math.Abs(part.K0), Math.Abs(part.K1));
        if (tight < 1e-9)
            return 0.0;
        var full = segment.Cant ?? (Canted(segment.TrackType) ? Auto(1.0 / tight, DesignSpeed(segment.TrackType, 1.0 / tight, segment.SpeedLimit)) : 0.0);
        return -full * part.CurvatureAt(t) / tight;
    }

    /// A segment's cant along it as points to run evenly between (shares of the way along it, inches, as At), or none where it has
    /// none: its ends, and on a straight, where a run-off starts or ends along it.
    public static (double T, double Inches)[]? Along(TrackSegment segment)
    {
        var shares = new List<double> { 0.0, 1.0 };
        if (!segment.Part.Curve && !segment.Part.Spiral)
        {
            var length = segment.Part.Length;
            if (CurveBeyond(segment, false) is var (db, _, lb) && lb - db > 0.0 && lb - db < length)
                shares.Add((lb - db) / length);
            if (CurveBeyond(segment, true) is var (da, _, la) && la - da > 0.0 && la - da < length)
                shares.Add(1.0 - (la - da) / length);
            shares.Sort();
        }

        var points = shares.Select(t => (T: t, Inches: At(segment, t))).ToArray();
        return points.Any(p => p.Inches != 0.0) ? points : null;
    }

    /// How far a straight's walked along for the canted curves it leads on to (metres): past the longest run-off there can be.
    private const double RunOffReach = 400.0;

    /// The cant a share t of the way along a straight (inches, as At): where it leads straight on (through plain joints, over more
    /// straight track) to a canted curve with no spiral at that end, ramped evenly from none, so far back from the curve, to the curve's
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
        var v = DesignSpeed(curve.TrackType, curve.Part.Radius, curve.SpeedLimit);
        return Math.Max(62.0 * cant, 1.63 * cant * v) / FeetPerMetre;
    }

    /// The canted curve a straight leads straight on to from one end (ahead: its To; or its From), if there is one in reach: how far
    /// from that end it starts (metres), its cant there (inches, as At along the straight), and how long its run-off is.
    /// (Walked every time a straight's cant's asked for, a wheel at a time each frame, so without making anything.)
    private static (double Distance, double Cant, double Length)? CurveBeyond(TrackSegment straight, bool ahead)
    {
        var walk = new Walk(ahead ? straight.To : straight.From, straight);
        while (walk.Next() is { } next)
        {
            if (next.Part.Spiral)
                return null;
            if (!next.Part.Curve)
                continue;
            var cant = Of(next);
            if (cant <= 0.0)
                return null;
            var entered = walk.Node == next.From;
            // (Its cant as it runs, turned to the straight's way: the same way where, walking on from the straight, it's entered at
            // its From going ahead, or at its To going back.)
            return (walk.Walked, At(next, entered ? 0.0 : 1.0) * (entered == ahead ? 1.0 : -1.0), RunOff(next, cant));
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
                if (!next.Part.Curve && !next.Part.Spiral)
                    tiles.Add(next.Tile);
        }

        return tiles;
    }

    /// A walk on from a segment through one of its nodes: through plain joints (where only two meet), over straight track, up to the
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
                if (_last.Part.Curve || _last.Part.Spiral)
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

    /// Whether a curve has a spiral at either end (walking through the pieces of it cut at tiles' edges).
    private static bool Spiralled(TrackSegment curve)
    {
        foreach (var start in (ReadOnlySpan<TrackNode>)[curve.From, curve.To])
        {
            var (node, from) = (start, curve);
            for (var k = 0; k < 8 && node.Segments.Count == 2; k++)
            {
                var next = node.Segments[0] == from ? node.Segments[1] : node.Segments[0];
                if (next.Part.Spiral)
                    return true;
                if (!next.Part.Curve || node.Kind != NodeKind.TileEdge)
                    break;
                (node, from) = (TrackNetwork.Other(next, node), next);
            }
        }

        return false;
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
