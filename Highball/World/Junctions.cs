namespace Highball.World;

public enum JunctionKind { Turnout, Wye, Crossover, Diamond }

public enum Hand { Left, Right }

/// A junction: where track divides or crosses, kept with the track (TrackNetwork) by the ids of what it's made of, so it streams and
/// undoes with it.
///
/// A turnout's points are a node with three segments: the track in (the toe), the track straight on (the normal route) and the
/// track it laid curving off (its legs, the reverse route), of the size its frog number gives, its hand the way the reverse route
/// goes (looking from the points). Its reverse route either keeps the frog's angle, or (Spacing, more than nothing) bends back the
/// other way to run beside the track it left, so far from it: a siding's, a passing loop's, a yard track's. At a free end it lays
/// the track straight on too (its legs: the reverse route, then straight on).
/// Its stand (the switch stand or machine that throws the points: a power switch machine where it's Controlled, a hand throw where
/// it isn't) is beside its points, on one side looking from them the way the track divides; a crossover's every points the same way, so Left or Right puts them all between its tracks or all outside.
/// A wye is at a free end, both its routes curving off (its legs: the left
/// route, then the right). A crossover is two turnouts' points, one on each of two tracks side by side, and the track it laid
/// between them. A diamond is two segments crossing with no node between them: which, where and at what angle (Crossing, At, Angle).
/// Set is the route it's set to: 0 straight on (a wye's left), 1 the reverse route (a wye's right).
///
/// It goes when what it's made of does (its points, a leg, a crossing segment), or a points node no longer has three segments.
public sealed record TrackJunction
{
    public int Id { get; init; }
    public JunctionKind Kind { get; init; }

    /// The tile it's filed under: its first points' (a diamond's, where it crosses).
    public Tile Tile { get; init; }

    public int[] Points { get; init; } = [];
    public int[] Legs { get; init; } = [];
    public int Number { get; init; }

    /// How far beside the track a turnout's reverse route ends, running alongside it, metres; nothing, if it keeps the frog's angle.
    public double Spacing { get; init; }

    public Hand Hand { get; init; }
    public Hand Stand { get; init; }

    /// Whether its points are thrown from afar, by a power switch machine (controlled), or on the spot, by a hand throw (manual).
    public bool Controlled { get; init; }

    /// Whether its hand throw's the high stand (its targets up on a mast) and not the low one.
    public bool HighStand { get; init; }
    public int Set { get; init; }

    /// The control point's name it's given (the dispatch board's: N SACO, KERN JCT), if it has one.
    public string? Name { get; init; }

    public int[] Crossing { get; init; } = [];
    public (double X, double Z) At { get; init; }
    public double Angle { get; init; }

    /// How many routes it can be set to.
    public int Routes => Kind == JunctionKind.Diamond ? 0 : 2;
}

/// A junction worked out, not yet placed (TrackNetwork.Place): the segments to split for its points (where), or the free end its
/// points are at (a wye's), and the chains of parts to lay, each from one of its points (the splits in order, then the free end) to
/// another or to a new free end (-1), which of their joints are inner; for a diamond the two segments that cross, where and at what
/// angle; for a turnout, how far beside the track its reverse route's brought (or nothing).
public sealed record JunctionPlan(JunctionKind Kind, int Number, Hand Hand, Hand Stand, string TrackType,
    List<(TrackSegment Segment, (double X, double Z) At)> Splits, TrackNode? End,
    List<(List<TrackPart> Parts, bool[] Inner, int From, int To)> Chains,
    (TrackSegment A, TrackSegment B)? Crossing, (double X, double Z) At, double Angle, double Spacing = 0.0, bool Controlled = false, bool HighStand = false);

/// A connection worked out, not yet placed (TrackNetwork.PlaceConnection): a turnout on each track (each its leg just its curve), and
/// the curve between their legs' ends, laid as plain track.
public sealed record ConnectionPlan(JunctionPlan First, JunctionPlan Second, TrackPart Middle);

/// A turnout brought to a track's free end, worked out, not yet placed (TrackNetwork.PlaceToTrack): the turnout (its leg just its
/// curve), the track from its leg's end to the free end (straight on, if it's needed, then the curve that meets the track in line with
/// it), the free end, and that curve's radius (infinite where it's straight on all the way).
public sealed record ToTrackPlan(JunctionPlan Turnout, List<TrackPart> Closure, TrackNode End, double Radius);

/// The shapes of junctions (the route's metres: x east, z south). A turnout's reverse route leaves the points as a curve of the
/// radius its frog number gives (about 7.8 N² ft, as standard turnouts have), turning through the frog's angle (2 atan(1 / 2N)), then
/// runs straight on until it's Clearance metres out from the straight track, where it ends for track to be laid on from.
public static class JunctionGeometry
{
    public static readonly int[] Numbers = [6, 8, 9, 10, 11, 12, 15, 20];

    /// How far beside the track a turnout's reverse route can be brought alongside, metres (12 ft, about the closest tracks are laid,
    /// to 50 ft, room for a platform or a road between).
    public const double MinSpacing = 3.6576, MaxSpacing = 15.24;

    /// A track's gauge and the length of its ties, metres.
    public const double Gauge = 1.435, TieLength = 2.59;

    /// How far along a track a diamond reaches either side of where it crosses, at an angle (degrees): its ties (across the track
    /// crossing it), and its rails' crossing pieces (the crossing track's rails, with room for the flanges).
    public static double CrossingReach(double angle) => TieLength * 0.5 / Math.Sin(angle * Math.PI / 180.0);

    public static double FrogReach(double angle) => (Gauge * 0.5 + 0.3) / Math.Sin(angle * Math.PI / 180.0);

    /// How far out from the straight a turnout's reverse route runs before it ends, metres (a track's spacing from the next).
    public const double Clearance = 4.0;

    public static double RadiusOf(int number) => 2.3774 * number * number;

    /// The tightest a connection's curve between its turnouts goes, metres (about a 17.5 degree curve: tighter than a turnout's own,
    /// as connecting tracks at a crossing often are).
    public const double ConnectionRadius = 100.0;

    public static double FrogAngle(int number) => 2.0 * Math.Atan(1.0 / (2.0 * number));

    /// The way to the left of a way (a unit vector), looking along it.
    public static (double X, double Z) LeftOf((double X, double Z) d) => (d.Z, -d.X);

    /// The side of a way a hand's on.
    public static (double X, double Z) SideOf((double X, double Z) d, Hand hand)
    {
        var left = LeftOf(d);
        return hand == Hand.Left ? left : (-left.X, -left.Z);
    }

    private static (double X, double Z) Add((double X, double Z) p, (double X, double Z) d, double k) => (p.X + d.X * k, p.Z + d.Z * k);

    private static (double X, double Z) Turned((double X, double Z) d, (double X, double Z) side, double angle) =>
        (d.X * Math.Cos(angle) + side.X * Math.Sin(angle), d.Z * Math.Cos(angle) + side.Z * Math.Sin(angle));

    /// A curve leaving a place along a way, of a radius, turning through an angle towards a side; and where it ends, and the way it's
    /// going there.
    private static (TrackPart Arc, (double X, double Z) End, (double X, double Z) Way) Arc((double X, double Z) from, (double X, double Z) d,
        (double X, double Z) side, double radius, double angle)
    {
        var end = Add(Add(from, d, radius * Math.Sin(angle)), side, radius * (1.0 - Math.Cos(angle)));
        return (TrackGeometry.ArcTo(from, d, end), end, Turned(d, side, angle));
    }

    /// A turnout's reverse route from its points, the straight going a way: the curve, then straight to Clearance out; or, brought
    /// alongside (a spacing), the curve, straight on, and a curve as tight back the other way, ending in line with the straight so
    /// far beside it (the straight between left out where the curves alone reach that far).
    public static List<TrackPart> TurnoutLeg((double X, double Z) points, (double X, double Z) d, int number, Hand hand, double spacing = 0.0)
    {
        var (radius, angle) = (RadiusOf(number), FrogAngle(number));
        var side = SideOf(d, hand);
        var out_ = radius * (1.0 - Math.Cos(angle));
        if (spacing <= 0.0)
        {
            var (arc, end, way) = Arc(points, d, side, radius, angle);
            var length = Math.Max((Clearance - out_) / Math.Sin(angle), 1.0);
            return [arc, TrackPart.Straight(end, Add(end, way, length))];
        }

        // (Too close for both curves whole: each turns only as far as reaches half the spacing.)
        if (spacing < 2.0 * out_)
            angle = Math.Acos(1.0 - spacing * 0.5 / radius);
        var (first, a1, turned) = Arc(points, d, side, radius, angle);
        var across = Math.Max(spacing - 2.0 * radius * (1.0 - Math.Cos(angle)), 0.0) / Math.Sin(angle);
        var a2 = Add(a1, turned, across);
        var to = Add(Add(a2, d, radius * Math.Sin(angle)), side, radius * (1.0 - Math.Cos(angle)));
        var last = TrackGeometry.ArcTo(to, (-d.X, -d.Z), a2).Reversed();
        return across > 0.01 ? [first, TrackPart.Straight(a1, a2), last] : [first, last];
    }

    /// How much a curve bends toward a hand's side at a place on it, looking a way along it (1 / metres; plus: toward that side, minus:
    /// away; none on a straight).
    public static double BendToward(TrackPart part, (double X, double Z) at, (double X, double Z) d, Hand hand)
    {
        if (!part.Curve || part.Radius <= 0.0)
            return 0.0;
        var side = SideOf(d, hand);
        return (part.Centre.X - at.X) * side.X + (part.Centre.Z - at.Z) * side.Z >= 0.0 ? 1.0 / part.Radius : -1.0 / part.Radius;
    }

    /// Where a curve of a curvature (plus: toward a hand's side) takes a place going a way, in a distance; and the way it's going there.
    private static ((double X, double Z) At, (double X, double Z) Way) Go((double X, double Z) p, (double X, double Z) w, Hand hand, double k, double s)
    {
        if (Math.Abs(k) < 1e-9)
            return (Add(p, w, s), w);
        var side = SideOf(w, hand);
        var phi = k * s;
        var at = Add(Add(p, w, Math.Sin(phi) / k), side, (1.0 - Math.Cos(phi)) / k);
        return (at, (w.X * Math.Cos(phi) + side.X * Math.Sin(phi), w.Z * Math.Cos(phi) + side.Z * Math.Sin(phi)));
    }

    /// That curve as track: a straight where it doesn't bend.
    private static TrackPart PartBy((double X, double Z) p, (double X, double Z) w, Hand hand, double k, double s) =>
        Math.Abs(k) < 1e-9 ? TrackPart.Straight(p, Add(p, w, s)) : TrackGeometry.ArcTo(p, w, Go(p, w, hand, k, s).At);

    /// A turnout's curve from its points on a curve bending so (bend, toward its hand): its own curve added to the track's, as long as
    /// a straight turnout's, so it parts from the track by the frog's angle; where it ends, and the way it's going there.
    public static (TrackPart Leg, (double X, double Z) End, (double X, double Z) Way) LegOn((double X, double Z) points, (double X, double Z) d,
        int number, Hand hand, double bend)
    {
        var (radius, angle) = (RadiusOf(number), FrogAngle(number));
        if (bend == 0.0)
            return Arc(points, d, SideOf(d, hand), radius, angle);
        var k = bend + 1.0 / radius;
        var (end, way) = Go(points, d, hand, k, radius * angle);
        return (PartBy(points, d, hand, k, radius * angle), end, way);
    }

    /// A turnout's reverse route from its points on a curve bending so (bend, toward its hand; TurnoutLeg on a straight): its curve, then
    /// on round as the track bends (keeping its angle to it: a straight on the inside of a curve would come back to it) till it's
    /// Clearance out from the track; or, brought alongside (a spacing), its curve (as far as needed), on round as the track bends, and
    /// a curve back the other way that ends going round with the track, so far beside it. Null where it can't be brought alongside.
    public static List<TrackPart>? TurnoutLegOn((double X, double Z) points, (double X, double Z) d, int number, Hand hand, double spacing, double bend)
    {
        if (bend == 0.0)
            return TurnoutLeg(points, d, number, hand, spacing);
        var (radius, angle) = (RadiusOf(number), FrogAngle(number));
        var centre = Add(points, SideOf(d, hand), 1.0 / bend);
        var trackRadius = 1.0 / Math.Abs(bend);
        // (How far out from the track toward its side a place is.)
        double Out((double X, double Z) p)
        {
            var r = Math.Sqrt((p.X - centre.X) * (p.X - centre.X) + (p.Z - centre.Z) * (p.Z - centre.Z));
            return bend > 0.0 ? trackRadius - r : r - trackRadius;
        }

        var (k1, whole) = (bend + 1.0 / radius, radius * angle);
        if (spacing <= 0.0)
        {
            var (end, way) = Go(points, d, hand, k1, whole);
            var length = 0.0;
            for (var l = 0.5; l <= 600.0 && length == 0.0; l += 0.5)
                if (Out(Go(end, way, hand, bend, l).At) >= Clearance)
                    length = l;
            if (length == 0.0)
                return null;
            var (lo, hi) = (length - 0.5, length);
            for (var i = 0; i < 30; i++)
                if (Out(Go(end, way, hand, bend, (lo + hi) * 0.5).At) >= Clearance)
                    hi = (lo + hi) * 0.5;
                else
                    lo = (lo + hi) * 0.5;
            return [PartBy(points, d, hand, k1, whole), PartBy(end, way, hand, bend, Math.Max(hi, 0.5))];
        }

        if (bend > 0.0 && trackRadius - spacing < radius * 0.5)
            return null;
        var kt = bend > 0.0 ? 1.0 / (trackRadius - spacing) : -1.0 / (trackRadius + spacing);
        var k2 = kt - 1.0 / radius;
        if (Math.Abs(k2) < 1e-6)
            k2 = -1e-6;

        // (Its curve so far, straight on so far, and the curve back till it goes round with the track: how far out it ends, and the parts.)
        (double Out, List<TrackPart> Parts)? Leg(double l1, double m)
        {
            var (a, aw0) = Go(points, d, hand, k1, l1);
            var (b, aw) = Go(a, aw0, hand, bend, m);
            double Across(double s)
            {
                var (x, w) = Go(b, aw, hand, k2, s);
                return w.X * (x.X - centre.X) + w.Z * (x.Z - centre.Z);
            }

            var parts = new List<TrackPart>();
            if (l1 > 0.01)
                parts.Add(PartBy(points, d, hand, k1, l1));
            if (m > 0.01)
                parts.Add(PartBy(a, aw0, hand, bend, m));
            var g0 = Across(0.0);
            if (Math.Abs(g0) < 1e-9)
                return (Out(b), parts);
            const double step = 0.25;
            var most = Math.Min(2.0 * Math.PI / Math.Abs(k2), 600.0);
            for (var s = step; s <= most; s += step)
            {
                if (Math.Sign(Across(s)) == Math.Sign(g0))
                    continue;
                var (lo, hi) = (s - step, s);
                for (var i = 0; i < 40; i++)
                {
                    var mid = (lo + hi) * 0.5;
                    if (Math.Sign(Across(mid)) == Math.Sign(g0))
                        lo = mid;
                    else
                        hi = mid;
                }

                parts.Add(PartBy(b, aw, hand, k2, hi));
                return (Out(Go(b, aw, hand, k2, hi).At), parts);
            }

            return null;
        }

        // (As far round its curve as brings it alongside, else all of it and as far straight on as does.)
        // (Straight on: as far again each time till it's far enough out, round a curve no further than it keeps heading away from it.)
        (double Lo, double Hi, bool OnCurve) range = (0.0, whole, true);
        if (Leg(whole, 0.0) is not { } all || all.Out < spacing)
        {
            var far = 5.0;
            while (Leg(whole, far) is { } leg && leg.Out < spacing && far < 600.0)
                far *= 2.0;
            if (Leg(whole, far) is not { } reached || reached.Out < spacing)
                return null;
            range = (far > 5.0 ? far * 0.5 : 0.0, far, false);
        }
        for (var i = 0; i < 50; i++)
        {
            var mid = (range.Lo + range.Hi) * 0.5;
            if ((range.OnCurve ? Leg(mid, 0.0) : Leg(whole, mid)) is { } leg && leg.Out < spacing)
                range = (mid, range.Hi, range.OnCurve);
            else
                range = (range.Lo, mid, range.OnCurve);
        }

        return (range.OnCurve ? Leg(range.Hi, 0.0) : Leg(whole, range.Hi))?.Parts;
    }

    /// A turnout's reverse route brought to a track's free end (a yard track, off a ladder): from its points, the straight going a way,
    /// out along its curve to the frog; then straight on as far as suits, and two curves joined in line with each other (Join: turning
    /// one way then the other where the end's off to one side of the frog's line and heading back across it, or both the same way) that
    /// end exactly at the free end going the way the track runs from it (into), so it always meets it in line, whatever the angle. Of
    /// every run on straight (none to as far as the end's along the frog's way), the one whose tightest curve is widest: as gentle as
    /// the room allows. Its leg (the turnout's curve), the track from there to the end, and its tightest curve's radius (infinite where
    /// it's straight on all the way); or null where it can't: the end's behind the frog, it'd turn more than a right angle, or every
    /// way would have a curve tighter than ConnectionRadius.
    public static (TrackPart Leg, List<TrackPart> Closure, double Radius)? ToTrack((double X, double Z) points, (double X, double Z) d, int number, Hand hand,
        (double X, double Z) end, (double X, double Z) into, double bend = 0.0)
    {
        var (leg, a, e) = LegOn(points, d, number, hand, bend);
        var v = (X: end.X - a.X, Z: end.Z - a.Z);
        var reach = v.X * e.X + v.Z * e.Z;
        var turn = Math.Acos(Math.Clamp(e.X * into.X + e.Z * into.Z, -1.0, 1.0));
        if (reach <= 0.01 || turn > Math.PI * 0.5)
            return null;

        (List<TrackPart> Parts, double Radius)? best = null;
        void Consider(double straight)
        {
            var start = Add(a, e, straight);
            if (Join(start, e, end, into) is not { } join || join.Radius < ConnectionRadius || best is { } held && join.Radius <= held.Radius + 1e-6)
                return;
            best = (straight > 0.01 ? [TrackPart.Straight(a, start), .. join.Parts] : join.Parts, join.Radius);
        }

        // (The one curve after a straight, where the frog's line and the track's meet so it fits (a + e s = end - into t, the curve
        // reaching back t along each from there); then every run on straight, in steps.)
        var det = e.X * into.Z - e.Z * into.X;
        if (Math.Abs(det) > 1e-4)
        {
            var s = (v.X * into.Z - v.Z * into.X) / det;
            var t = (e.X * v.Z - e.Z * v.X) / det;
            if (t > 0.0 && s >= t)
                Consider(s - t);
        }

        var step = Math.Max(reach / 96.0, 0.5);
        for (var straight = 0.0; straight < reach; straight += step)
            Consider(straight);
        return best is { } chosen ? (leg, chosen.Parts, chosen.Radius) : null;
    }

    /// Two curves from a place going a way (p0, t0) to a place going a way (p1, t1), joined in line with each other halfway (a biarc:
    /// each as far from its end to where their lines' corners are), each no more than a right angle round; a straight where it's in line
    /// already. Its parts and its tightest curve's radius (infinite where it's straight); null where it can't (it'd have to go back).
    public static (List<TrackPart> Parts, double Radius)? Join((double X, double Z) p0, (double X, double Z) t0, (double X, double Z) p1, (double X, double Z) t1)
    {
        var v = (X: p1.X - p0.X, Z: p1.Z - p0.Z);
        var length = Math.Sqrt(v.X * v.X + v.Z * v.Z);
        if (length < 0.01)
            return null;
        if (Math.Abs(t0.X * v.Z - t0.Z * v.X) < 1e-4 * length && t0.X * t1.X + t0.Z * t1.Z > 0.99999 && v.X * t0.X + v.Z * t0.Z > 0.0)
            return ([TrackPart.Straight(p0, p1)], double.PositiveInfinity);

        // (How far out along each way the corners are, d, so the corners are 2d apart: |v - d (t0 + t1)| = 2d.)
        var t = (X: t0.X + t1.X, Z: t0.Z + t1.Z);
        var (qa, qb, qc) = (t.X * t.X + t.Z * t.Z - 4.0, v.X * t.X + v.Z * t.Z, v.X * v.X + v.Z * v.Z);
        var d = Math.Abs(qa) < 1e-9 ? (qb > 1e-9 ? qc / (2.0 * qb) : -1.0) : (qb - Math.Sqrt(Math.Max(qb * qb - qa * qc, 0.0))) / qa;
        if (d <= 1e-6)
            return null;
        var (c0, c1) = (Add(p0, t0, d), Add(p1, t1, -d));
        var joint = ((c0.X + c1.X) * 0.5, (c0.Z + c1.Z) * 0.5);
        var (wx, wz) = (c1.X - c0.X, c1.Z - c0.Z);
        var w = Math.Sqrt(wx * wx + wz * wz);
        var through = w > 1e-9 ? (wx / w, wz / w) : t0;
        var first = TrackGeometry.ArcTo(p0, t0, joint);
        var second = TrackGeometry.ArcTo(joint, through, p1);
        if (first.Curve && Math.Abs(first.Sweep) > Math.PI * 0.5 || second.Curve && Math.Abs(second.Sweep) > Math.PI * 0.5)
            return null;
        var radius = Math.Min(first.Curve ? first.Radius : double.PositiveInfinity, second.Curve ? second.Radius : double.PositiveInfinity);
        return ([first, second], radius);
    }

    /// Which joints along parts laid one after another are inner: all of them, the end not.
    public static bool[] Inner(List<TrackPart> parts) => [.. parts.Select((_, k) => k < parts.Count - 1)];

    /// One of a wye's two routes from its points: half the frog's angle at twice the radius, then straight to half Clearance out.
    public static List<TrackPart> WyeLeg((double X, double Z) points, (double X, double Z) d, int number, Hand hand)
    {
        var (radius, angle) = (RadiusOf(number) * 2.0, FrogAngle(number) * 0.5);
        var (arc, end, way) = Arc(points, d, SideOf(d, hand), radius, angle);
        var length = Math.Max((Clearance * 0.5 - radius * (1.0 - Math.Cos(angle))) / Math.Sin(angle), 1.0);
        return [arc, TrackPart.Straight(end, Add(end, way, length))];
    }

    /// A crossover from one track to the next: from its points on the first, going a way, across to a parallel track spacing metres
    /// to a side. Out along a turnout's curve, straight across at the frog's angle, back in along the other turnout's curve. Its
    /// parts, how far along it reaches the second track, and where its points there are; or null if the tracks are too close for it.
    public static (List<TrackPart> Parts, double Along, (double X, double Z) To)? Crossover((double X, double Z) points, (double X, double Z) d,
        (double X, double Z) side, double spacing, int number)
    {
        var (radius, angle) = (RadiusOf(number), FrogAngle(number));
        var out_ = radius * (1.0 - Math.Cos(angle));
        var across = spacing - 2.0 * out_;
        if (across < 0.0)
            return null;
        var (first, a1, way) = Arc(points, d, side, radius, angle);
        var straight = across / Math.Sin(angle);
        var a2 = Add(a1, way, straight);
        var along = 2.0 * radius * Math.Sin(angle) + straight * Math.Cos(angle);
        var to = Add(Add(points, d, along), side, spacing);
        var last = TrackGeometry.ArcTo(to, (-d.X, -d.Z), a2).Reversed();
        return ([first, TrackPart.Straight(a1, a2), last], along, to);
    }

    /// A connection (a connecting track) from one straight to another crossing it: a turnout on the first, its points going a way
    /// toward where they cross, out along its curve; round one curve; and in along a turnout's curve on the second, its points going
    /// a way toward where they cross too (each its own number); no straight between. Each turnout's points no further from where the
    /// tracks cross than so far, the curve between as wide as that allows (no tighter than ConnectionRadius). The first turnout's leg
    /// (its curve) from its points, the curve between from that leg's end to the other's, the second's leg from its points, both points
    /// and the side the first turns off to (the second's the other); or null if the tracks are too near in line, or it can't turn so far
    /// within reach.
    public static ((double X, double Z) First, TrackPart FirstLeg, TrackPart Middle, (double X, double Z) Second, TrackPart SecondLeg, Hand Hand)? Connection(
        (double X, double Z) cross, (double X, double Z) toCrossFirst, double reachFirst, int numberFirst,
        (double X, double Z) toCrossSecond, double reachSecond, int numberSecond)
    {
        var (radiusFirst, angleFirst) = (RadiusOf(numberFirst), FrogAngle(numberFirst));
        var (radiusSecond, angleSecond) = (RadiusOf(numberSecond), FrogAngle(numberSecond));
        var leaving = (X: -toCrossSecond.X, Z: -toCrossSecond.Z);
        var turn = Math.Acos(Math.Clamp(toCrossFirst.X * leaving.X + toCrossFirst.Z * leaving.Z, -1.0, 1.0));
        var middle = turn - angleFirst - angleSecond;
        if (middle < 0.01 || turn > Math.PI - 0.05)
            return null;

        // (How far from each points to where the tracks cross, for a middle curve's radius: the three curves turned through from a place
        // going one way, then where the way they end meets the line they started on.)
        (double First, double Second) Reach(double r)
        {
            var (x, z, a) = (0.0, 0.0, 0.0);
            foreach (var (rad, by) in (ReadOnlySpan<(double, double)>)[(radiusFirst, angleFirst), (r, middle), (radiusSecond, angleSecond)])
            {
                (x, z) = (x + rad * (Math.Sin(a + by) - Math.Sin(a)), z + rad * (Math.Cos(a) - Math.Cos(a + by)));
                a += by;
            }

            var back = z / Math.Sin(a);
            return (x - back * Math.Cos(a), back);
        }

        bool Fits(double r) => Reach(r) is var (f, s) && f <= reachFirst && s <= reachSecond;
        if (!Fits(ConnectionRadius))
            return null;
        var (low, high) = (ConnectionRadius, 100000.0);
        if (Fits(high))
            low = high;
        else
            for (var k = 0; k < 60; k++)
            {
                var mid = (low + high) * 0.5;
                (low, high) = Fits(mid) ? (mid, high) : (low, mid);
            }

        var left = LeftOf(toCrossFirst);
        var hand = leaving.X * left.X + leaving.Z * left.Z >= 0.0 ? Hand.Left : Hand.Right;
        var (first, second) = Reach(low);
        var from = Add(cross, toCrossFirst, -first);
        var to = Add(cross, leaving, second);
        var (firstLeg, a1, w1) = Arc(from, toCrossFirst, SideOf(toCrossFirst, hand), radiusFirst, angleFirst);
        var (between, a2, _) = Arc(a1, w1, SideOf(w1, hand), low, middle);
        var secondLeg = TrackGeometry.ArcTo(to, toCrossSecond, a2);
        return (from, firstLeg, between, to, secondLeg, hand);
    }

    /// Where two parts cross, between their ends (not within a centimetre of one), and the angle between them there (degrees, 90 at
    /// most): straights and curves alike, a straight and a curve crossing as many as twice.
    public static List<((double X, double Z) At, double Angle)> Crossings(TrackPart a, TrackPart b)
    {
        var found = new List<((double X, double Z), double)>();
        foreach (var x in Meeting(a, b))
            if (ShareOf(a, x) is { } ta && ShareOf(b, x) is { } tb)
            {
                var (u, v) = (a.DirectionAt(ta), b.DirectionAt(tb));
                var angle = Math.Acos(Math.Clamp(Math.Abs(u.X * v.X + u.Z * v.Z), 0.0, 1.0)) * 180.0 / Math.PI;
                if (angle > 0.5)
                    found.Add((x, angle));
            }

        return found;
    }

    /// How far along a part a place on it is (a share of the way), if it's on it and not within a centimetre of an end.
    private static double? ShareOf(TrackPart part, (double X, double Z) p)
    {
        var t = part.ShareOf(p);
        var margin = 0.01 / Math.Max(part.Length, 1e-9);
        if (t <= margin || t >= 1.0 - margin)
            return null;
        var on = part.At(t);
        return (on.X - p.X) * (on.X - p.X) + (on.Z - p.Z) * (on.Z - p.Z) < 1e-4 ? t : null;
    }

    /// Where the lines or circles two parts lie on meet (whether or not the parts reach there).
    private static List<(double X, double Z)> Meeting(TrackPart a, TrackPart b)
    {
        if (a.Curve && !b.Curve)
            (a, b) = (b, a);
        if (!a.Curve && !b.Curve)
        {
            var (r, s) = ((X: a.To.X - a.From.X, Z: a.To.Z - a.From.Z), (X: b.To.X - b.From.X, Z: b.To.Z - b.From.Z));
            var cross = r.X * s.Z - r.Z * s.X;
            if (Math.Abs(cross) < 1e-9)
                return [];
            var t = ((b.From.X - a.From.X) * s.Z - (b.From.Z - a.From.Z) * s.X) / cross;
            return [(a.From.X + r.X * t, a.From.Z + r.Z * t)];
        }

        if (!a.Curve)
        {
            // (A line and a circle.)
            var (dx, dz) = (a.To.X - a.From.X, a.To.Z - a.From.Z);
            var (fx, fz) = (a.From.X - b.Centre.X, a.From.Z - b.Centre.Z);
            var (qa, qb, qc) = (dx * dx + dz * dz, 2.0 * (fx * dx + fz * dz), fx * fx + fz * fz - b.Radius * b.Radius);
            var disc = qb * qb - 4.0 * qa * qc;
            if (disc < 0.0 || qa < 1e-12)
                return [];
            var root = Math.Sqrt(disc);
            var (t0, t1) = ((-qb - root) / (2.0 * qa), (-qb + root) / (2.0 * qa));
            return [(a.From.X + dx * t0, a.From.Z + dz * t0), (a.From.X + dx * t1, a.From.Z + dz * t1)];
        }

        // (Two circles.)
        var (cx, cz) = (b.Centre.X - a.Centre.X, b.Centre.Z - a.Centre.Z);
        var d = Math.Sqrt(cx * cx + cz * cz);
        if (d < 1e-9 || d > a.Radius + b.Radius || d < Math.Abs(a.Radius - b.Radius))
            return [];
        var along = (a.Radius * a.Radius - b.Radius * b.Radius + d * d) / (2.0 * d);
        var h = Math.Sqrt(Math.Max(a.Radius * a.Radius - along * along, 0.0));
        var (mx, mz) = (a.Centre.X + cx * along / d, a.Centre.Z + cz * along / d);
        return [(mx - cz * h / d, mz + cx * h / d), (mx + cz * h / d, mz - cx * h / d)];
    }
}
