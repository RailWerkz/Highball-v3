namespace Highball.World;

/// A segment's shape: a straight from From to To, a curve round Centre at Radius from angle Start turning Sweep (radians, the
/// angle of x east, z south from the centre; signed the way it turns), Degrees of curvature, or a spiral (Spiral: a clothoid, an
/// easement between a straight and a curve, its curvature changing evenly along it from K0 to K1 over SpiralLength, leaving From
/// at Heading). The route's metres: x east, z south (minus north), from the projection's origin.
public sealed record TrackPart(bool Curve, (double X, double Z) From, (double X, double Z) To, (double X, double Z) Centre, double Radius,
    double Start, double Sweep, int Degrees)
{
    public static TrackPart Straight((double X, double Z) from, (double X, double Z) to) => new(false, from, to, default, 0.0, 0.0, 0.0, 0);

    /// A spiral's way at its start (radians: the angle of x east, z south, so plus turns from east towards south), its curvature at
    /// each end (1 / metres; plus turning right, towards plus angles), and its length (none on anything but a spiral).
    public double Heading { get; private init; }
    public double K0 { get; private init; }
    public double K1 { get; private init; }
    public double SpiralLength { get; private init; }

    /// Where its own shape (from its heading and curvatures alone) ends, from From: what At adds to it is put right along it, so it
    /// ends exactly at To wherever its nodes were rounded to.
    private (double X, double Z) RawEnd { get; init; }

    public bool Spiral => SpiralLength > 0.0;

    /// Whether it bends at all (a curve or a spiral), and whether it's a straight.
    public bool Bends => Curve || Spiral;
    public bool IsStraight => !Curve && !Spiral;

    /// The spiral leaving a place at a heading, its curvature going from k0 to k1 over a length.
    public static TrackPart Clothoid((double X, double Z) from, double heading, double k0, double k1, double length)
    {
        var raw = Integrate(heading, k0, k1, length, length);
        return new TrackPart(false, from, (from.X + raw.X, from.Z + raw.Z), default, 0.0, 0.0, 0.0, 0)
        {
            Heading = heading, K0 = k0, K1 = k1, SpiralLength = length, RawEnd = raw,
        };
    }

    /// A spiral's way a distance s along it (radians).
    private double Theta(double s) => Theta(Heading, K0, K1, SpiralLength, s);

    /// The way a distance s along a spiral of a heading and curvatures (its length l) takes (radians): its curvature's even, so its way's
    /// a quadratic.
    private static double Theta(double heading, double k0, double k1, double l, double s) => heading + k0 * s + (k1 - k0) * s * s / (2.0 * l);

    /// How far along a spiral of a heading and curvatures its way takes it in a distance s (its length l): its curvature's even, so its
    /// way's a quadratic, integrated by Gauss-Legendre over pieces of 10 m or less (to well under a millimetre).
    internal static (double X, double Z) Integrate(double heading, double k0, double k1, double l, double s)
    {
        ReadOnlySpan<double> nodes = [-0.9061798459386640, -0.5384693101056831, 0.0, 0.5384693101056831, 0.9061798459386640];
        ReadOnlySpan<double> weights = [0.2369268850561891, 0.4786286704993665, 0.5688888888888889, 0.4786286704993665, 0.2369268850561891];
        var n = Math.Max(1, (int)Math.Ceiling(Math.Abs(s) / 10.0));
        var h = s / n;
        var (x, z) = (0.0, 0.0);
        for (var i = 0; i < n; i++)
            for (var j = 0; j < 5; j++)
            {
                var u = h * (i + 0.5 + 0.5 * nodes[j]);
                var theta = Theta(heading, k0, k1, l, u);
                x += weights[j] * Math.Cos(theta);
                z += weights[j] * Math.Sin(theta);
            }

        return (x * h * 0.5, z * h * 0.5);
    }

    /// How sharply it curves a share t of the way along (1 / metres; plus turning right, x towards z), none on a straight.
    public double CurvatureAt(double t) => Curve ? Math.Sign(Sweep) / Radius : Spiral ? K0 + (K1 - K0) * Math.Clamp(t, 0.0, 1.0) : 0.0;

    /// Where it is a share t (0 to 1) of the way along.
    public (double X, double Z) At(double t)
    {
        if (Spiral)
        {
            var raw = Integrate(Heading, K0, K1, SpiralLength, SpiralLength * t);
            var (ex, ez) = (To.X - From.X - RawEnd.X, To.Z - From.Z - RawEnd.Z);
            return (From.X + raw.X + ex * t, From.Z + raw.Z + ez * t);
        }

        if (!Curve)
            return (From.X + (To.X - From.X) * t, From.Z + (To.Z - From.Z) * t);
        var a = Start + Sweep * t;
        return (Centre.X + Radius * Math.Cos(a), Centre.Z + Radius * Math.Sin(a));
    }

    public double Length => Spiral ? SpiralLength : Curve ? Math.Abs(Sweep) * Radius : Math.Sqrt((To.X - From.X) * (To.X - From.X) + (To.Z - From.Z) * (To.Z - From.Z));

    /// The way it's going at its end (a unit vector), if it's long enough to have one.
    public (double X, double Z)? EndDirection()
    {
        if (Spiral)
            return (Math.Cos(Theta(SpiralLength)), Math.Sin(Theta(SpiralLength)));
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
        if (Spiral)
            return (Math.Cos(Heading), Math.Sin(Heading));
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
        if (Spiral)
            return SpiralShareOf(p);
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

    /// What a place is from it at the least, from its ends and its length alone: never more than it is, and quick, so track far off can be
    /// passed over without its nearest point being found. (Half a metre given, for a spiral's being put to its end.)
    public double AtLeast((double X, double Z) p)
    {
        var (ax, az, bx, bz) = (p.X - From.X, p.Z - From.Z, p.X - To.X, p.Z - To.Z);
        return (Math.Sqrt(ax * ax + az * az) + Math.Sqrt(bx * bx + bz * bz) - Length) * 0.5 - 0.5;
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
        if (Spiral)
        {
            var theta = Theta(SpiralLength * t);
            return (Math.Cos(theta), Math.Sin(theta));
        }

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

        if (Spiral)
        {
            // (An offset clothoid isn't one, but near enough is: the same way at its start, each end's curvature as the offset's
            // (1 / (radius + offset)), as long as turns it the same; ends put exactly where the offset puts them.)
            var (s0, s1) = (1.0 + K0 * offset, 1.0 + K1 * offset);
            if (s0 < 0.05 || s1 < 0.05)
                return null;
            var length = SpiralLength + offset * (K0 + K1) * 0.5 * SpiralLength;
            return Clothoid(Off(From, 0.0), Heading, K0 / s0, K1 / s1, length) with { To = Off(To, 1.0) };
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
    public TrackPart Reversed() => Spiral ? Clothoid(To, Theta(SpiralLength) + Math.PI, -K1, -K0, SpiralLength) with { To = From }
        : Curve ? this with { From = To, To = From, Start = Start + Sweep, Sweep = -Sweep } : Straight(To, From);

    /// The part between two shares of the way along it.
    public TrackPart Between(double t0, double t1) => Spiral
        ? Clothoid(At(t0), Theta(SpiralLength * t0), CurvatureAt(t0), CurvatureAt(t1), SpiralLength * (t1 - t0)) with { To = At(t1) }
        : Curve
        ? this with { From = At(t0), To = At(t1), Start = Start + Sweep * t0, Sweep = Sweep * (t1 - t0) }
        : Straight(At(t0), At(t1));

    /// How far along a spiral a place is, as a share of the way: its foot on it (the nearest of points along it, then Newton's on
    /// where the way's square to the place); before its start or past its end, along the way it leaves there (outside 0 to 1).
    private double SpiralShareOf((double X, double Z) p)
    {
        const int samples = 24;
        var (best, bestSquared) = (0.0, double.MaxValue);
        var (x, z) = From;
        var h = SpiralLength / samples;
        for (var k = 0; k <= samples; k++)
        {
            if (k > 0)
            {
                var step = Integrate(Theta(h * (k - 1)), CurvatureAt((k - 1) / (double)samples), CurvatureAt(k / (double)samples), h, h);
                (x, z) = (x + step.X, z + step.Z);
            }

            var squared = (p.X - x) * (p.X - x) + (p.Z - z) * (p.Z - z);
            if (squared < bestSquared)
                (best, bestSquared) = (h * k, squared);
        }

        var s = best;
        for (var n = 0; n < 6; n++)
        {
            var (px, pz) = At(s / SpiralLength);
            var theta = Theta(s);
            var (cos, sin) = (Math.Cos(theta), Math.Sin(theta));
            var f = (px - p.X) * cos + (pz - p.Z) * sin;
            var df = 1.0 + (K0 + (K1 - K0) * s / SpiralLength) * ((px - p.X) * -sin + (pz - p.Z) * cos);
            var next = s - f / (Math.Abs(df) < 0.1 ? 1.0 : df);
            // (Off either end, along the way it leaves there.)
            if (next < 0.0 || next > SpiralLength)
            {
                var end = next < 0.0 ? 0.0 : SpiralLength;
                var (ex, ez) = At(end / SpiralLength);
                var (wx, wz) = (Math.Cos(Theta(end)), Math.Sin(Theta(end)));
                return (end + (p.X - ex) * wx + (p.Z - ez) * wz) / SpiralLength;
            }

            s = next;
            if (Math.Abs(f) < 1e-6)
                break;
        }

        return s / SpiralLength;
    }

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

/// The shapes track's laid in: the smooth join between two places and ways (a biarc), an arc through a point,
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

    public const int MaxDegrees = 12;

    /// Two arcs from one place and way to another place and way, meeting smoothly where the sharper of them is gentlest (the turn shared
    /// out between them, never sharper than meeting half way, equal tangent lengths, would make them); either is a straight
    /// where it would be too gentle to tell. Where both are gentler than a twentieth of a degree (shown as 0°), one straight from place
    /// to place instead (not with flatten off: then the ways are kept exactly, however gentle).
    public static List<TrackPart> Biarc((double X, double Z) p1, (double X, double Z) t1, (double X, double Z) p2, (double X, double Z) t2, bool flatten = true)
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
        var (first, second) = (ArcTo(p1, t1, middle), ArcTo(p2, (-t2.X, -t2.Z), middle).Reversed());

        // (The two equally far along their ways, above, is one of many pairs that join them; the one whose sharper is gentlest's
        // laid, so the turn's shared out between them, not one sharp and one gentle. Looked for over how far along the first way
        // they part, from a fiftieth of the way between them to five times it, then closer round the best.)
        var best = Sharper(first, second);
        var span = Math.Sqrt(vv);
        // (Bending the way that pair does: a C stays a C, both one way, never made an S; an S keeps each arc's way.)
        static int Way(TrackPart part) => part.Curve ? Math.Sign(part.Sweep) : 0;
        var (s1, s2) = (Way(first), Way(second));
        var oneWay = !(s1 != 0 && s2 != 0 && s1 != s2);
        var (w1, w2) = oneWay ? (s1 != 0 ? s1 : s2, s1 != 0 ? s1 : s2) : (s1, s2);
        if (span > 1e-6)
        {
            var (low, high) = (Math.Log(span * 0.02), Math.Log(span * 5.0));
            var bestLog = double.NaN;
            for (var pass = 0; pass < 3; pass++)
            {
                const int Steps = 24;
                for (var k = 0; k <= Steps; k++)
                {
                    var log = low + (high - low) * k / Steps;
                    if (Pair(Math.Exp(log)) is not var (a1, a2) || Sharper(a1, a2) is var sharp && sharp >= best - 1e-12)
                        continue;
                    (best, first, second, bestLog) = (sharp, a1, a2, log);
                }

                if (double.IsNaN(bestLog))
                    break;
                var step = (high - low) / Steps;
                (low, high) = (bestLog - step, bestLog + step);
            }
        }

        static bool Flat(TrackPart part) => !part.Curve || DegreesOf(part.Radius) < 0.05;
        return flatten && Flat(first) && Flat(second) ? [TrackPart.Straight(p1, p2)] : [first, second];

        // (The pair that parts d1 along the first way: the second's distance along its way so they meet smoothly, and where they meet.
        // None where there's no such pair, or either turns round on itself.)
        (TrackPart, TrackPart)? Pair(double d1)
        {
            var below = 2.0 * (vx * t2.X + vz * t2.Z) + d1 * a;
            if (Math.Abs(below) < 1e-12)
                return null;
            var d2 = (vv - 2.0 * d1 * (vx * t1.X + vz * t1.Z)) / below;
            if (!(d2 > 1e-6) || double.IsInfinity(d2))
                return null;
            var joint = ((d2 * (p1.X + d1 * t1.X) + d1 * (p2.X - d2 * t2.X)) / (d1 + d2), (d2 * (p1.Z + d1 * t1.Z) + d1 * (p2.Z - d2 * t2.Z)) / (d1 + d2));
            var (one, two) = (ArcTo(p1, t1, joint), ArcTo(p2, (-t2.X, -t2.Z), joint).Reversed());
            static bool Bends(TrackPart part, int way) => way == 0 || Way(part) is var w && (w == 0 || w == way);
            return Math.Abs(one.Sweep) > Math.PI || Math.Abs(two.Sweep) > Math.PI || !Bends(one, w1) || !Bends(two, w2) ? null : (one, two);
        }

        static double Sharper(TrackPart one, TrackPart two) => Math.Max(one.Curve ? 1.0 / one.Radius : 0.0, two.Curve ? 1.0 / two.Radius : 0.0);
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

    /// Parts one after another made the simplest thing that runs from one place and way to another, where they start and end (an end
    /// that's free, any way): the same parts put together where they carry straight on, one straight, one curve, one spiral bending one
    /// way, or two curves meeting (inner). The first of those that keeps within so far of the parts, else the nearest (Moved: how far
    /// off them it goes at most, metres); none bends sharper than they did, or 12 degrees. Null where none will do.
    public static (List<TrackPart> Parts, bool[] Inner, double Moved)? Simplified(List<TrackPart> parts, (double X, double Z) p1, (double X, double Z) t1, (double X, double Z) p2,
        (double X, double Z) t2, bool freeStart, bool freeEnd, double most)
    {
        var sharpest = Math.Max(1.0 / RadiusOf(MaxDegrees), parts.Max(Sharpness) * 1.1);
        (List<TrackPart>, bool[], double)? nearest = null;
        foreach (var tried in Tries())
        {
            if (tried.Exists(p => p.Length < 0.5 || Sharpness(p) > sharpest))
                continue;
            var moved = Apart(parts, tried);
            if (moved <= most)
                return (tried, [.. tried.Select((_, k) => k < tried.Count - 1)], moved);
            if (nearest is not var (_, _, least) || moved < least)
                nearest = (tried, [.. tried.Select((_, k) => k < tried.Count - 1)], moved);
        }

        return nearest;

        static double Sharpness(TrackPart part) => Math.Max(Math.Abs(part.CurvatureAt(0.0)), Math.Abs(part.CurvatureAt(1.0)));

        // (Within a tenth of a degree.)
        static bool Along((double X, double Z)? a, (double X, double Z) b) => a is var (x, z) && x * b.X + z * b.Z > 0.9999985;

        bool Meets(TrackPart part) => (freeStart || Along(part.StartDirection(), t1)) && (freeEnd || Along(part.EndDirection(), t2));

        IEnumerable<List<TrackPart>> Tries()
        {
            if (Merged(parts) is { Count: 1 } whole && Meets(whole[0]))
                yield return whole;
            var straight = TrackPart.Straight(p1, p2);
            if (Meets(straight))
                yield return [straight];
            foreach (var arc in new[] { ArcTo(p1, t1, p2), ArcTo(p2, (-t2.X, -t2.Z), p1).Reversed() })
                if (arc.Curve && Meets(arc))
                    yield return [arc];
            if (SpiralTo(p1, t1, p2, t2) is { } spiral)
                yield return [spiral];
            yield return Biarc(p1, t1, p2, t2, false);
        }
    }

    /// The spiral from one place and way to another place and way, bending one way only: null where there's none.
    private static TrackPart? SpiralTo((double X, double Z) p1, (double X, double Z) t1, (double X, double Z) p2, (double X, double Z) t2)
    {
        var heading = Math.Atan2(t1.Z, t1.X);
        var turn = Math.IEEERemainder(Math.Atan2(t2.Z, t2.X) - heading, Math.Tau);
        var (dx, dz) = (p2.X - p1.X, p2.Z - p1.Z);
        // (Its length and its curvature at the start found by Newton's: what's at the end follows, as it has to turn so far.)
        var length = Math.Sqrt(dx * dx + dz * dz);
        var k0 = turn / Math.Max(length, 1.0);
        (double X, double Z) Off(double k, double l)
        {
            var (x, z) = TrackPart.Integrate(heading, k, 2.0 * turn / l - k, l, l);
            return (x - dx, z - dz);
        }

        for (var n = 0; n < 20; n++)
        {
            var (x, z) = Off(k0, length);
            if (Math.Abs(x) + Math.Abs(z) < 1e-7)
            {
                var k1 = 2.0 * turn / length - k0;
                return k0 * k1 < 0.0 ? null : TrackPart.Clothoid(p1, heading, k0, k1, length) with { To = p2 };
            }

            var (hk, hl) = (1e-7, 1e-4);
            var (kx, kz) = Off(k0 + hk, length);
            var (lx, lz) = Off(k0, length + hl);
            var (a, b, c, d) = ((kx - x) / hk, (lx - x) / hl, (kz - z) / hk, (lz - z) / hl);
            var det = a * d - b * c;
            if (Math.Abs(det) < 1e-12)
                return null;
            k0 -= (x * d - z * b) / det;
            length -= (z * a - x * c) / det;
            if (length is not (> 0.5 and < 1e5))
                return null;
        }

        return null;
    }

    /// Parts as a line of points: a straight's ends, and every 2 m along a curve or spiral.
    private static List<(double X, double Z)> Outline(IEnumerable<TrackPart> parts)
    {
        var points = new List<(double X, double Z)>();
        foreach (var part in parts)
        {
            var steps = part.IsStraight ? 1 : Math.Max(2, (int)Math.Ceiling(part.Length / 2.0));
            for (var k = points.Count > 0 ? 1 : 0; k <= steps; k++)
                points.Add(part.At(k / (double)steps));
        }

        return points;
    }

    /// How far the furthest of some points is from a line of points (from the nearest piece of it), metres.
    private static double Farthest(List<(double X, double Z)> points, List<(double X, double Z)> line)
    {
        var most = 0.0;
        foreach (var (px, pz) in points)
        {
            var nearest = double.PositiveInfinity;
            for (var k = 0; k + 1 < line.Count; k++)
            {
                var (ax, az) = line[k];
                var (ux, uz) = (line[k + 1].X - ax, line[k + 1].Z - az);
                var t = Math.Clamp(((px - ax) * ux + (pz - az) * uz) / Math.Max(ux * ux + uz * uz, 1e-12), 0.0, 1.0);
                var (dx, dz) = (px - ax - ux * t, pz - az - uz * t);
                nearest = Math.Min(nearest, dx * dx + dz * dz);
            }

            most = Math.Max(most, nearest);
        }

        return Math.Sqrt(most);
    }

    /// How far two lines of parts are apart at most, metres: every 2 m along either, to the nearest of the other.
    private static double Apart(List<TrackPart> a, List<TrackPart> b)
    {
        static double OneWay(List<TrackPart> from, List<TrackPart> to)
        {
            var most = 0.0;
            foreach (var part in from)
            {
                var steps = Math.Max(2, (int)Math.Ceiling(part.Length / 2.0));
                for (var k = 0; k <= steps; k++)
                {
                    var p = part.At(k / (double)steps);
                    most = Math.Max(most, to.Min(q => q.DistanceTo(p)));
                }
            }

            return most;
        }

        return Math.Max(OneWay(a, b), OneWay(b, a));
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
                if (last.IsStraight && part.IsStraight && last.DirectionAt(0.0) is var a && part.DirectionAt(0.0) is var b && a.X * b.X + a.Z * b.Z > 0.999999)
                {
                    merged[^1] = TrackPart.Straight(last.From, part.To);
                    continue;
                }

                // (Two pieces of one spiral: its curvature carrying on at the same rate.)
                if (last.Spiral && part.Spiral && Math.Abs(last.K1 - part.K0) < 1e-7 &&
                    Math.Abs((last.K1 - last.K0) / last.SpiralLength - (part.K1 - part.K0) / part.SpiralLength) < 1e-9)
                {
                    merged[^1] = TrackPart.Clothoid(last.From, last.Heading, last.K0, part.K1, last.SpiralLength + part.SpiralLength) with { To = part.To };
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

    /// Parts one after another (as laid: straights and curves, each leaving the last along its way) with spirals put in where a curve
    /// between two straights calls for them (spiralLength: how long its spirals should be, none for none), and which joints between
    /// them are inner (made, not placed: from a spiral into its curve and out of its curve into the next spiral; the rest as given).
    ///
    /// Done as a surveyor lays a spiralled curve: the two straights stay on their lines and meet at the same point (the PI) as before;
    /// the curve keeps its radius and moves in by the spirals' shift, so each straight's cut back to where its spiral starts (the TS,
    /// and the ST at the far end). Spirals too long for the curve (more than nine-tenths of its turn) or for the straights either side
    /// are shortened till they fit, and left out if that's under SpiralShortest.
    public static (List<TrackPart> Parts, bool[] Inner) WithSpirals(List<TrackPart> parts, Func<TrackPart, double> spiralLength, bool[]? inner = null)
    {
        var list = new List<TrackPart>(parts);
        var joints = parts.Select((_, k) => inner is not null && k < inner.Length && inner[k]).ToList();
        static bool InLine((double X, double Z)? a, (double X, double Z)? b) => a is { } u && b is { } v && u.X * v.X + u.Z * v.Z > 0.99999;
        for (var i = 1; i + 1 < list.Count; i++)
        {
            var (before, curve, after) = (list[i - 1], list[i], list[i + 1]);
            if (!curve.Curve || !before.IsStraight || !after.IsStraight || !InLine(before.EndDirection(), curve.StartDirection()) ||
                !InLine(curve.EndDirection(), after.StartDirection()) || Spiralled(before, curve, after, spiralLength(curve)) is not { } done)
                continue;
            list.RemoveRange(i - 1, 3);
            list.InsertRange(i - 1, done);
            var last = joints[i + 1];
            joints.RemoveRange(i - 1, 3);
            joints.InsertRange(i - 1, [false, true, true, false, last]);
            i += 3;
        }

        return (list, [.. joints]);
    }

    /// The shortest spiral worth laying, metres.
    public const double SpiralShortest = 9.0;

    /// A curve between two straights laid again with a spiral of a length at each end (shortened to fit): the straight before cut back
    /// to the TS, the spiral in, the curve moved in, the spiral out, and the straight after from the ST. Null where none fits.
    private static TrackPart[]? Spiralled(TrackPart before, TrackPart curve, TrackPart after, double length)
    {
        var delta = Math.Abs(curve.Sweep);
        if (length < SpiralShortest || delta >= Math.PI * 0.95)
            return null;
        var (r, sign) = (curve.Radius, (double)Math.Sign(curve.Sweep));
        var t1 = curve.StartDirection()!.Value;
        var t2 = curve.EndDirection()!.Value;
        var tangent = r * Math.Tan(delta * 0.5);
        var pi = (X: curve.From.X + t1.X * tangent, Z: curve.From.Z + t1.Z * tangent);
        var (roomBefore, roomAfter) = (before.Length + tangent, after.Length + tangent);
        length = Math.Min(length, 0.9 * delta * r);
        for (; length >= SpiralShortest; length *= 0.8)
        {
            var ts = SpiralTangent(r, delta, length);
            if (ts > roomBefore - 1.0 || ts > roomAfter - 1.0)
                continue;
            var (start, end, middle) = SpiralCurve(pi, t1, t2, r, delta, sign, length, curve.Degrees);
            return [TrackPart.Straight(before.From, start), .. middle, TrackPart.Straight(end, after.To)];
        }

        return null;
    }

    /// How far back from the PI a curve of a radius turning so far (radians) with spirals of a length each end starts its spiral in
    /// (the TS; the ST as far on). The spiral's end from its start, along the straight's line (x) and across it (y); the curve's shift
    /// in (p) and how far back of the old tangent point the spiral starts (k), for the tangent length from the PI to the TS.
    private static double SpiralTangent(double r, double delta, double length)
    {
        var (x, y) = TrackPart.Integrate(0.0, 0.0, 1.0 / r, length, length);
        var thetaS = length / (2.0 * r);
        var (shift, back) = (y - r * (1.0 - Math.Cos(thetaS)), x - r * Math.Sin(thetaS));
        return (r + shift) * Math.Tan(delta * 0.5) + back;
    }

    /// A spiralled curve laid round a PI from one way to another (sign: plus turning to the left of the first): where its spiral in
    /// starts (TS) and its spiral out ends (ST), and its spiral in, curve and spiral out.
    private static ((double X, double Z) Start, (double X, double Z) End, TrackPart[] Middle) SpiralCurve((double X, double Z) pi,
        (double X, double Z) t1, (double X, double Z) t2, double r, double delta, double sign, double length, int degrees)
    {
        var ts = SpiralTangent(r, delta, length);
        var thetaS = length / (2.0 * r);
        var start = (X: pi.X - t1.X * ts, Z: pi.Z - t1.Z * ts);
        var end = (X: pi.X + t2.X * ts, Z: pi.Z + t2.Z * ts);
        var heading = Math.Atan2(t1.Z, t1.X);
        var spiralIn = TrackPart.Clothoid(start, heading, 0.0, sign / r, length);
        var (cx, cz) = spiralIn.EndDirection()!.Value;
        var centre = (X: spiralIn.To.X + sign * r * -cz, Z: spiralIn.To.Z + sign * r * cx);
        var arc = new TrackPart(true, spiralIn.To, default, centre, r, Math.Atan2(spiralIn.To.Z - centre.Z, spiralIn.To.X - centre.X),
            sign * (delta - 2.0 * thetaS), degrees);
        arc = arc with { To = arc.At(1.0) };
        var (ox, oz) = arc.EndDirection()!.Value;
        var spiralOut = TrackPart.Clothoid(arc.To, Math.Atan2(oz, ox), sign / r, 0.0, length) with { To = end };
        return (start, end, [spiralIn, arc, spiralOut]);
    }

    /// Where the line on from one place along a way meets the line back from another along the way it's come in on, ahead of the first
    /// and behind the second: that point (the PI), how far it is from each, how far the way turns there (radians) and which way (plus to
    /// the left of the first). Null where they're in line, turn back on themselves, or meet behind either.
    private static ((double X, double Z) Pi, double A, double B, double Delta, double Sign)? Meeting((double X, double Z) p1, (double X, double Z) t1,
        (double X, double Z) p2, (double X, double Z) t2)
    {
        var cross = t1.X * t2.Z - t1.Z * t2.X;
        var delta = Math.Abs(Math.Atan2(cross, t1.X * t2.X + t1.Z * t2.Z));
        if (delta < 1e-3 || delta >= Math.PI * 0.95)
            return null;
        var (dx, dz) = (p2.X - p1.X, p2.Z - p1.Z);
        var (a, b) = ((dx * t2.Z - dz * t2.X) / cross, (t1.X * dz - t1.Z * dx) / cross);
        return a <= 0.0 || b <= 0.0 ? null : ((p1.X + t1.X * a, p1.Z + t1.Z * a), a, b, delta, Math.Sign(cross));
    }

    /// Two curves turning the same way between two straights (as a join lays them) made one, to be spiralled: the straights kept on
    /// their lines and the point they meet at, the curve the one round it that, spiralled (WithSpirals, spiralLength), keeps nearest
    /// the old line (tried every 2% of the way between the two's tangent lengths), no sharper than the sharper of them. The straight
    /// before, the curve and the straight after; null where it won't do.
    public static TrackPart[]? OneCurve(TrackPart before, TrackPart first, TrackPart last, TrackPart after, Func<TrackPart, double> spiralLength)
    {
        if (before.EndDirection() is not { } t1 || after.StartDirection() is not { } t2 || Math.Sign(first.Sweep) != Math.Sign(last.Sweep) ||
            Meeting(before.From, t1, after.To, t2) is not var (pi, a, b, delta, _))
            return null;
        var d1 = (pi.X - first.From.X) * t1.X + (pi.Z - first.From.Z) * t1.Z;
        var d2 = (last.To.X - pi.X) * t2.X + (last.To.Z - pi.Z) * t2.Z;
        if (d1 <= 0.0 || d2 <= 0.0)
            return null;
        var (tan, sharpest) = (Math.Tan(delta * 0.5), Math.Min(first.Radius, last.Radius) - 1e-6);
        var (old, oldLine) = (Outline([first, last]), Outline([before, first, last, after]));
        TrackPart[]? best = null;
        var least = double.PositiveInfinity;
        for (var k = 0; k <= 50; k++)
        {
            var tangent = Math.Min(d1, d2) + Math.Abs(d1 - d2) * k / 50.0;
            if (tangent >= a - 1.0 || tangent >= b - 1.0 || tangent / tan < sharpest)
                continue;
            var (s, e) = ((pi.X - t1.X * tangent, pi.Z - t1.Z * tangent), (pi.X + t2.X * tangent, pi.Z + t2.Z * tangent));
            TrackPart[] tried = [TrackPart.Straight(before.From, s), ArcTo(s, t1, e), TrackPart.Straight(e, after.To)];
            var made = WithSpirals([.. tried], spiralLength).Parts;
            var off = Math.Max(Farthest(old, Outline(made)), Farthest(Outline(made.Where(p => !p.IsStraight)), oldLine));
            if (off < least)
                (best, least) = (tried, off);
        }

        return best;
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
