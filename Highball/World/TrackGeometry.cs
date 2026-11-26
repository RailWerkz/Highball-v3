namespace Highball.World;

/// A segment's shape: a straight from From to To, or a curve round Centre at Radius from angle Start turning Sweep (radians, the
/// angle of x east, z south from the centre; signed the way it turns), Degrees of curvature. The route's metres: x east, z south
/// (minus north), from the projection's origin.
public sealed record TrackPart(bool Curve, (double X, double Z) From, (double X, double Z) To, (double X, double Z) Centre, double Radius,
    double Start, double Sweep, int Degrees)
{
    public static TrackPart Straight((double X, double Z) from, (double X, double Z) to) => new(false, from, to, default, 0.0, 0.0, 0.0, 0);

    /// Where it is a share t (0 to 1) of the way along.
    public (double X, double Z) At(double t)
    {
        if (!Curve)
            return (From.X + (To.X - From.X) * t, From.Z + (To.Z - From.Z) * t);
        var a = Start + Sweep * t;
        return (Centre.X + Radius * Math.Cos(a), Centre.Z + Radius * Math.Sin(a));
    }

    public double Length => Curve ? Math.Abs(Sweep) * Radius : Math.Sqrt((To.X - From.X) * (To.X - From.X) + (To.Z - From.Z) * (To.Z - From.Z));

    /// The way it's going at its end (a unit vector), if it's long enough to have one.
    public (double X, double Z)? EndDirection()
    {
        if (Curve)
        {
            var a = Start + Sweep;
            var s = Math.Sign(Sweep);
            return (-Math.Sin(a) * s, Math.Cos(a) * s);
        }

        var length = Length;
        return length < 1e-6 ? null : ((To.X - From.X) / length, (To.Z - From.Z) / length);
    }

    /// The way it's going at its start (a unit vector), if it's long enough to have one.
    public (double X, double Z)? StartDirection()
    {
        if (Curve)
        {
            var s = Math.Sign(Sweep);
            return (-Math.Sin(Start) * s, Math.Cos(Start) * s);
        }

        var length = Length;
        return length < 1e-6 ? null : ((To.X - From.X) / length, (To.Z - From.Z) / length);
    }

    /// How far along it a place is, as a share of the way: a straight's foot on its line, a curve's way round to the place from its
    /// centre (outside 0 to 1, off it).
    public double ShareOf((double X, double Z) p)
    {
        if (Curve)
        {
            var turned = Math.Atan2(p.Z - Centre.Z, p.X - Centre.X) - Start;
            turned = ((turned % Math.Tau) + Math.Tau) % Math.Tau;
            if (Sweep < 0.0)
                turned -= Math.Tau;
            return turned / Sweep;
        }

        var (dx, dz) = (To.X - From.X, To.Z - From.Z);
        return ((p.X - From.X) * dx + (p.Z - From.Z) * dz) / Math.Max(dx * dx + dz * dz, 1e-12);
    }

    /// The share of the way along it nearest a place (an end, where the place is past it).
    public double NearestShare((double X, double Z) p)
    {
        var t = ShareOf(p);
        if (t is >= 0.0 and <= 1.0)
            return t;
        static double Squared((double X, double Z) a, (double X, double Z) b) => (a.X - b.X) * (a.X - b.X) + (a.Z - b.Z) * (a.Z - b.Z);
        return Squared(p, From) <= Squared(p, To) ? 0.0 : 1.0;
    }

    /// How far a place is from it (its nearest point on it).
    public double DistanceTo((double X, double Z) p)
    {
        var (x, z) = At(NearestShare(p));
        return Math.Sqrt((p.X - x) * (p.X - x) + (p.Z - z) * (p.Z - z));
    }

    /// The way it's going a share t of the way along (a unit vector).
    public (double X, double Z) DirectionAt(double t)
    {
        if (Curve)
        {
            var angle = Start + Sweep * t;
            var s = Math.Sign(Sweep);
            return (-Math.Sin(angle) * s, Math.Cos(angle) * s);
        }

        var length = Math.Max(Length, 1e-9);
        return ((To.X - From.X) / length, (To.Z - From.Z) / length);
    }

    /// The part beside it, so far to its left (minus: to its right): a straight in line with it, a curve round the same centre.
    /// Null where a curve would turn tighter than nothing.
    public TrackPart? Beside(double offset)
    {
        (double X, double Z) Off((double X, double Z) p, double t)
        {
            var (x, z) = DirectionAt(t);
            return (p.X + z * offset, p.Z - x * offset);
        }

        if (!Curve)
            return Straight(Off(From, 0.0), Off(To, 1.0));
        var from = Off(From, 0.0);
        var radius = Math.Sqrt((from.X - Centre.X) * (from.X - Centre.X) + (from.Z - Centre.Z) * (from.Z - Centre.Z));
        // (Past the centre, it'd turn the other way.)
        if (radius < 1.0 || (from.X - Centre.X) * (From.X - Centre.X) + (from.Z - Centre.Z) * (From.Z - Centre.Z) <= 0.0)
            return null;
        var part = this with { From = from, Radius = radius, Degrees = (int)Math.Round(TrackGeometry.DegreesOf(radius)) };
        return part with { To = part.At(1.0) };
    }

    /// The same part, the other way round.
    public TrackPart Reversed() => Curve ? this with { From = To, To = From, Start = Start + Sweep, Sweep = -Sweep } : Straight(To, From);

    /// The part between two shares of the way along it.
    public TrackPart Between(double t0, double t1) => Curve
        ? this with { From = At(t0), To = At(t1), Start = Start + Sweep * t0, Sweep = Sweep * (t1 - t0) }
        : Straight(At(t0), At(t1));

    /// The part from one place through another to a third: a curve on the circle through all three, or a straight if they're in a
    /// line.
    public static TrackPart Through((double X, double Z) from, (double X, double Z) mid, (double X, double Z) to)
    {
        var (bx, bz) = (mid.X - from.X, mid.Z - from.Z);
        var (cx, cz) = (to.X - from.X, to.Z - from.Z);
        var d = 2.0 * (bx * cz - bz * cx);
        var chord = Math.Sqrt(cx * cx + cz * cz);
        if (Math.Abs(d) < 1e-9 * Math.Max(1.0, chord * chord))
            return Straight(from, to);
        var (b2, c2) = (bx * bx + bz * bz, cx * cx + cz * cz);
        var centre = (X: from.X + (cz * b2 - bz * c2) / d, Z: from.Z + (bx * c2 - cx * b2) / d);
        var radius = Math.Sqrt((from.X - centre.X) * (from.X - centre.X) + (from.Z - centre.Z) * (from.Z - centre.Z));
        var start = Math.Atan2(from.Z - centre.Z, from.X - centre.X);
        static double Round(double a) => ((a % Math.Tau) + Math.Tau) % Math.Tau;
        var toEnd = Round(Math.Atan2(to.Z - centre.Z, to.X - centre.X) - start);
        var toMid = Round(Math.Atan2(mid.Z - centre.Z, mid.X - centre.X) - start);
        // (The way round that passes the middle.)
        var sweep = toMid < toEnd ? toEnd : toEnd - Math.Tau;
        return new TrackPart(true, from, to, centre, radius, start, sweep, (int)Math.Round(TrackGeometry.DegreesOf(radius)));
    }
}

/// The shapes track's laid in: curves at whole degrees, the smooth join between two places and ways (a biarc), an arc through a point,
/// and cutting a part where it crosses a tile's edge. The route's metres: x east, z south (minus north).
public static class TrackGeometry
{
    /// Radius in metres of a curve of so many degrees (arc definition: 5729.58 ft over the degrees).
    public static double RadiusOf(double degrees) => ArcRadius / degrees;

    /// Degrees of curvature of a radius in metres (arc definition).
    public static double DegreesOf(double radius) => ArcRadius / radius;

    /// The radius of a 1-degree curve, metres: a 100 ft arc turning 1 degree, so 5729.58 ft.
    private const double ArcRadius = 1746.375;

    /// A curve's degrees and radius as it's shown: "6°  R 955 ft".
    public static string CurveLabel(double radius) =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{DegreesOf(radius):0.#}°  R ") + RailWerkz.Core.Settings.Units.Radius(radius);

    public const int MinDegrees = 1, MaxDegrees = 12;

    /// The curve leaving a place along a way (a unit vector) and bending round towards a point: the circle through both at the
    /// nearest whole degree of curvature, ending where the point is seen from its centre.
    public static TrackPart CurveTo((double X, double Z) from, (double X, double Z) t, (double X, double Z) to)
    {
        var (dx, dz) = (to.X - from.X, to.Z - from.Z);
        var (nx, nz) = (-t.Z, t.X);
        var h = dx * nx + dz * nz;
        // (Straight ahead it'd be a radius past any degree: the gentlest, bending towards whichever side it's on.)
        var radius = Math.Abs(h) < 1e-6 ? double.MaxValue : (dx * dx + dz * dz) / (2.0 * Math.Abs(h));
        var degrees = Math.Clamp((int)Math.Round(DegreesOf(radius)), MinDegrees, MaxDegrees);
        radius = RadiusOf(degrees);
        var side = h >= 0 ? 1.0 : -1.0;
        var centre = (X: from.X + nx * side * radius, Z: from.Z + nz * side * radius);
        var start = Math.Atan2(from.Z - centre.Z, from.X - centre.X);
        var end = Math.Atan2(to.Z - centre.Z, to.X - centre.X);
        // (The way round it turns: the way the line was going.)
        var turn = Math.Sign(t.X * -Math.Sin(start) + t.Z * Math.Cos(start));
        var sweep = end - start;
        if (turn >= 0)
            while (sweep <= 0) sweep += Math.Tau;
        else
            while (sweep >= 0) sweep -= Math.Tau;
        sweep = Math.Clamp(sweep, -Math.Tau * 0.98, Math.Tau * 0.98);
        var part = new TrackPart(true, from, default, centre, radius, start, sweep, degrees);
        return part with { To = part.At(1.0) };
    }

    /// Two arcs from one place and way to another place and way, meeting smoothly half way (equal tangent lengths); either is a straight
    /// where it would be too gentle to tell. Where both are gentler than a twentieth of a degree (shown as 0°), one straight from place
    /// to place instead.
    public static List<TrackPart> Biarc((double X, double Z) p1, (double X, double Z) t1, (double X, double Z) p2, (double X, double Z) t2)
    {
        var (vx, vz) = (p2.X - p1.X, p2.Z - p1.Z);
        var (tx, tz) = (t1.X + t2.X, t1.Z + t2.Z);
        var vt = vx * tx + vz * tz;
        var vv = vx * vx + vz * vz;
        var a = 2.0 * (1.0 - (t1.X * t2.X + t1.Z * t2.Z));
        double d;
        if (Math.Abs(a) < 1e-9)
        {
            var vt2 = vx * t2.X + vz * t2.Z;
            d = Math.Abs(vt2) < 1e-9 ? Math.Sqrt(vv) * 0.5 : vv / (4.0 * vt2);
        }
        else
            d = (-vt + Math.Sqrt(vt * vt + a * vv)) / a;

        var middle = ((p1.X + d * t1.X + p2.X - d * t2.X) * 0.5, (p1.Z + d * t1.Z + p2.Z - d * t2.Z) * 0.5);
        var first = ArcTo(p1, t1, middle);
        var second = ArcTo(p2, (-t2.X, -t2.Z), middle).Reversed();
        static bool Flat(TrackPart part) => !part.Curve || DegreesOf(part.Radius) < 0.05;
        return Flat(first) && Flat(second) ? [TrackPart.Straight(p1, p2)] : [first, second];
    }

    /// The arc leaving a place along a way and passing through a point (or the straight to it, if it's straight ahead), any radius.
    public static TrackPart ArcTo((double X, double Z) from, (double X, double Z) t, (double X, double Z) to)
    {
        var (dx, dz) = (to.X - from.X, to.Z - from.Z);
        var (nx, nz) = (-t.Z, t.X);
        var h = dx * nx + dz * nz;
        var lengthSquared = dx * dx + dz * dz;
        if (Math.Abs(h) < 1e-4 * Math.Sqrt(lengthSquared) || lengthSquared < 1e-8)
            return TrackPart.Straight(from, to);
        var radius = lengthSquared / (2.0 * Math.Abs(h));
        var side = h >= 0 ? 1.0 : -1.0;
        var centre = (X: from.X + nx * side * radius, Z: from.Z + nz * side * radius);
        var start = Math.Atan2(from.Z - centre.Z, from.X - centre.X);
        var end = Math.Atan2(to.Z - centre.Z, to.X - centre.X);
        var turn = Math.Sign(t.X * -Math.Sin(start) + t.Z * Math.Cos(start));
        var sweep = end - start;
        if (turn >= 0)
            while (sweep <= 0) sweep += Math.Tau;
        else
            while (sweep >= 0) sweep -= Math.Tau;
        var degrees = (int)Math.Round(DegreesOf(radius));
        return new TrackPart(true, from, to, centre, radius, start, sweep, degrees);
    }

    /// Parts one after another with those that carry straight on into each other made one: straights in line, and curves round the
    /// same centre at the same radius turning the same way (a part cut at tiles' edges, put back together).
    public static List<TrackPart> Merged(List<TrackPart> parts)
    {
        var merged = new List<TrackPart>();
        foreach (var part in parts)
        {
            if (merged.Count > 0 && merged[^1] is var last && Close(last.To, part.From))
            {
                if (!last.Curve && !part.Curve && last.DirectionAt(0.0) is var a && part.DirectionAt(0.0) is var b && a.X * b.X + a.Z * b.Z > 0.999999)
                {
                    merged[^1] = TrackPart.Straight(last.From, part.To);
                    continue;
                }

                if (last.Curve && part.Curve && Close(last.Centre, part.Centre) && Math.Abs(last.Radius - part.Radius) < 1e-3 &&
                    Math.Sign(last.Sweep) == Math.Sign(part.Sweep))
                {
                    merged[^1] = last with { To = part.To, Sweep = last.Sweep + part.Sweep };
                    continue;
                }
            }

            merged.Add(part);
        }

        return merged;
    }

    private static bool Close((double X, double Z) a, (double X, double Z) b) => Math.Abs(a.X - b.X) + Math.Abs(a.Z - b.Z) < 1e-3;

    /// A part cut where it crosses from one tile into another: found walking along it a metre at a time, then narrowed down.
    public static List<TrackPart> SplitAtTiles(TrackPart part)
    {
        var length = part.Length;
        var steps = Math.Max(1, (int)Math.Ceiling(length));
        var cuts = new List<double> { 0.0 };
        var last = Tiles.Under(part.At(0.0));
        for (var k = 1; k <= steps; k++)
        {
            var t = k / (double)steps;
            var tile = Tiles.Under(part.At(t));
            if (tile == last)
                continue;
            var (lo, hi) = ((k - 1) / (double)steps, t);
            for (var n = 0; n < 40; n++)
            {
                var mid = (lo + hi) * 0.5;
                if (Tiles.Under(part.At(mid)) == last)
                    lo = mid;
                else
                    hi = mid;
            }

            cuts.Add(hi);
            last = tile;
        }

        cuts.Add(1.0);
        var pieces = new List<TrackPart>();
        for (var k = 0; k + 1 < cuts.Count; k++)
            if (cuts[k + 1] - cuts[k] > 1e-9)
                pieces.Add(part.Between(cuts[k], cuts[k + 1]));
        return pieces;
    }
}
