namespace Highball.World;

/// The curbs of the roads that have them (RoadSection.Curbs), drawn: a concrete curb and gutter along each side, a sidewalk behind it (its
/// grass strip, and a median's, the real ground, raised by Trackbed.Kerb), a curbed median with its noses; and round a junction's
/// corners: a landing of sidewalk from one curbed road's to the next's, ramped down at the crosswalks; the sidewalk run straight on
/// past a road that joins only the other side; or brought down to one without curbs (a driveway), its curb dropped to it.
public sealed partial class RoadMeshes
{
    /// A curb's: how far its face leans back, how far it and a sidewalk go down into the ground, how far a curb that stops takes to slope
    /// down (metres). A sidewalk's: how much it climbs a metre out from the curb, how far apart its joints are, and how far a sidewalk takes
    /// to come down to a driveway. A curb's own joints.
    private const double CurbLean = 0.02, CurbDeep = 0.3, CurbEnd = 1.0, WalkFall = 0.02, WalkRamp = 1.8, WalkJoints = 1.524, CurbJoints = 3.048;

    /// The fill behind a curb, under the ground cut along it (GroundCuts), for where it's seen from too far for that: how far back it goes, how far under
    /// the curb's top that is, and where it starts.
    private const double FillWide = 0.8, FillFall = 0.1, FillUnder = 0.05;

    /// How far behind its face the ground's cut along a curb, and how far under its top it is there (metres).
    private const double CutAt = 0.075, CutUnder = 0.02;

    /// A crosswalk's: how wide it is, how wide a sidewalk's ramp down to it slopes at each side, its bars' width and the gap between, its lines' width
    /// (a small street's), and how far past it a stop line and a median's nose are (metres).
    private const double CrossWide = 3.0, RampSide = 0.9, BarWide = 0.45, BarGap = 0.6, CrossLine = 0.3, StopClear = 1.2, NoseClear = 0.6;

    /// A median's nose: how long its round is at most, and how far its concrete goes on past that.
    private const double NoseLong = 3.0, NosePast = 1.0;

    /// How far from an end a curbed road stops at its ground's dug under it (Trackbed.Kerb).
    private const double DugClear = 2.0;

    /// A parked car's place: how long, how long the mark at its end is, and how far from a junction the first is.
    private const double ParkLong = 6.7, ParkMark = 1.2, ParkClear = 7.0;

    /// Two roads' edges opening wider than this (radians) have their sidewalks run on past the junction, rather than meet at a corner.
    private const double WidestCorner = 2.62;

    /// A place along a curb: on the pavement's edge, the way off the road there (a metre of it), how much of the curb's height it has, and how
    /// far along it is.
    private readonly record struct CurbPoint(double3 At, (double X, double Z) Out, double High, double Along)
    {
        public double3 Off(double o, double up) => new(At.X + Out.X * o, At.Y + up, At.Z + Out.Z * o);
        public double Top => RoadSection.CurbHigh * High;
    }

    /// A junction's corner's curb and sidewalks: its curb, and whether the ground's grass behind it; its sidewalks, each an outline fanned from its
    /// first place; whether the first is a landing (the ground flat under it); a sidewalk run straight on along the curb (from and to past
    /// it, at its start and its end); and, by a road without curbs, where the sidewalk's edges meet that road's.
    private sealed record CornerEdge(List<CurbPoint> Curb, bool Grass, List<List<double3>> Walks, bool Landing, ((double From, double To) Start, (double From, double To) End)? Run,
        (double3 From, double3 To)? Meets)
    {
        /// Whether one of the two roads has no curbs: its pavement's edge open to the ground, its curb dropped to it.
        public bool Mixed { get; init; }
    }


    private static float2 Concrete(int id, double joints) =>
        new(Crossings.RoadCode("Concrete"), Crossings.RoadSeed(id) + Crossings.Joints("Concrete", joints));

    /// A gutter's concrete: sealed along where its texture's 0 across it.
    private static float2 Gutters(int id) => Concrete(id, 10.0);

    /// How high over the pavement's edge a sidewalk is, so far past it.
    private static double WalkHigh(double o) => RoadSection.CurbHigh + WalkFall * Math.Max(o - RoadSection.CurbWide, 0.0);

    private static Arm? ArmOf(Dictionary<RoadNode, Junction> junctions, RoadSegment segment, RoadNode node) =>
        junctions.TryGetValue(node, out var junction) ? Array.Find(junction.Arms, a => a.Shape.Segment == segment) : null;

    private static int EdgesOf(Arm? arm) => arm is null ? 0 : HashCode.Combine(arm.EdgeLeft, arm.EdgeRight, arm.Nose, arm.Cross);

    /// A piece's shape with the junctions' arms it is at its ends, and where it's on a bridge.
    private static Shape Curbed(Shape shape, Dictionary<RoadNode, Junction> junctions, Func<RoadSegment, (double From, double To)[]?>? bridged)
    {
        if (!shape.Section.Curbs)
            return shape;
        var (first, last) = RoadNetwork.EndsOf(shape.Segment);
        (shape.StartArm, shape.EndArm) = (ArmOf(junctions, shape.Segment, first), ArmOf(junctions, shape.Segment, last));
        shape.Bridged = bridged?.Invoke(shape.Segment) ?? [];
        return shape;
    }

    /// Whether a piece's curbs (or its curbed median) carry on into the piece beyond a node: two pieces meet there, and that one has them (one
    /// as wide).
    private static bool CurbsGoOn(RoadSegment segment, RoadNode node, bool median)
    {
        if (node.Segments.Count != 2 || node.Segments.FirstOrDefault(o => o != segment) is not { } other)
            return false;
        var (ours, theirs) = (segment.Section, other.Section);
        return median ? ours.CurbedMedian && theirs.CurbedMedian && Math.Abs(ours.Inner - theirs.Inner) < 0.05 : ours.Curbs && theirs.Curbs;
    }

    /// Where a curbed median is along a piece: from the tip of its nose at one end to the other's (or on to the next piece's), and how
    /// long each nose's round is (0: it carries on); null where there's no room for it.
    private static (double From, double To, double Start, double End)? MedianOf(Shape shape)
    {
        if (!shape.Section.CurbedMedian)
            return null;
        var round = Math.Min(shape.Section.Inner, NoseLong);
        var from = shape.StartArm?.Nose ?? (shape.MedianOn.Start ? 0.0 : CurbEnd);
        var to = shape.Length - (shape.EndArm?.Nose ?? (shape.MedianOn.End ? 0.0 : CurbEnd));
        var (start, end) = (shape.StartArm is null && shape.MedianOn.Start ? 0.0 : round, shape.EndArm is null && shape.MedianOn.End ? 0.0 : round);
        return to - from < start + end + 0.5 ? null : (from, to, start, end);
    }

    /// How a curbed piece's curbs shape the ground by it (fall: how far its lower edge is under its middle's height).
    private static Trackbed.Kerb KerbOf(RoadSegment segment, Func<RoadNode, CrossingEnd?> crossingEnd, double fall)
    {
        var shape = new Shape(segment, crossingEnd);
        var (first, last) = RoadNetwork.EndsOf(segment);
        Arm? At(RoadNode node) => JunctionOf(node, crossingEnd) is { } junction ? Array.Find(junction.Arms, a => a.Shape.Segment == segment) : null;
        (shape.StartArm, shape.EndArm) = (At(first), At(last));
        var section = shape.Section;
        Trackbed.KerbSide Side(double side) =>
            new(shape.Walk(side).From, shape.Walk(side).To, fall - Fall(section, side * section.Outer, shape.Way));
        var median = section.PavedMedian ? null : MedianOf(shape);
        return new Trackbed.Kerb(Side(1.0), Side(-1.0), median is null ? 0.0 : section.Inner,
            median is var (from, to, start, end) ? from + start : 0.0,
            median is { } m ? m.To - m.End : 0.0, fall - Fall(section, section.Inner, shape.Way),
            shape.StartArm is null && !shape.CurbsOn.Start ? DugClear : 0.0, shape.Length - (shape.EndArm is null && !shape.CurbsOn.End ? DugClear : 0.0), shape.Length, shape.StartArm is not null, shape.EndArm is not null);
    }

    // --- A junction's corners. ---

    /// Where the lines so far off two edges cross (each a place on it and the way off the road across it); null where they're parallel.
    private static (double X, double Z)? Meet((double X, double Z) pa, (double X, double Z) na, double a, (double X, double Z) pb, (double X, double Z) nb, double b)
    {
        var (ca, cb) = (Dot(na, pa) + a, Dot(nb, pb) + b);
        var det = na.X * nb.Z - na.Z * nb.X;
        return Math.Abs(det) < 1e-6 ? null : ((ca * nb.Z - na.Z * cb) / det, (na.X * cb - ca * nb.X) / det);
    }

    /// A junction with its curbed arms' curbs, sidewalks and crosswalks worked out (itself, where none is curbed).
    private static Junction Edged(Junction junction, (double X, double Z)[] ways)
    {
        var (node, arms, corners) = (junction.Node, junction.Arms, junction.Corners);
        var n = arms.Length;
        if (!arms.Any(a => a.Shape.Section.Curbs))
            return junction;
        // (Each arm's edge on a side of its way out (1 its left): a place on it at its end, the way out along it and the way off the road.)
        ((double X, double Z) At, (double X, double Z) Way, (double X, double Z) Off) EdgeOf(int k, double side)
        {
            var arm = arms[k];
            var at = arm.Shape.FromNode(node, arm.Setback, side * arm.Half);
            var way = arm.Shape.WayOut(node, arm.Setback);
            return ((at.X, at.Z), way, side > 0.0 ? JunctionGeometry.LeftOf(way) : Right(way));
        }

        // (How far from the node, along an arm's edge, a line so far off its edge and so far off the other's is.)
        double? Along(int k, double side, double off, int other, double theirs)
        {
            var (at, way, away) = EdgeOf(k, side);
            var (pb, _, nb) = EdgeOf(other, -side);
            return Meet(at, away, off, pb, nb, theirs) is { } p ? arms[k].Setback + (p.X - at.X) * way.X + (p.Z - at.Z) * way.Z : null;
        }

        (double From, double To) Walk(int k, double side) => arms[k].Shape.Walk(arms[k].Shape.SideFrom(node, side));
        bool Walks(int k, double side) => arms[k].Shape.WalkOn(arms[k].Shape.SideFrom(node, side));
        double Most(int k) => Math.Max(arms[k].Shape.Length * MostOf(arms[k].Shape.Segment, node), arms[k].Setback);

        // (Which corners the sidewalks meet at: both arms curbed, opening less than nearly straight on.)
        var landing = new bool[n];
        for (var i = 0; i < n; i++)
        {
            var j = (i + 1) % n;
            var opening = Math.Atan2(ways[j].Z, ways[j].X) - Math.Atan2(ways[i].Z, ways[i].X);
            if (opening <= 0.0)
                opening += Math.PI * 2.0;
            landing[i] = arms[i].Shape.Section.Curbs && arms[j].Shape.Section.Curbs && (Walks(i, -1.0) || Walks(j, 1.0)) && opening < WidestCorner;
        }

        // (A crosswalk over each curbed arm that stops with a sidewalk to come from and one to go to: in line with them, the next arms'.)
        for (var k = 0; k < n; k++)
        {
            var (before, after) = ((k + n - 1) % n, (k + 1) % n);
            if (!junction.Stops[k] || !arms[k].Shape.Section.Curbs || !landing[before] || !landing[k] || !Walks(before, -1.0) || !Walks(after, 1.0))
                continue;
            var (wb, wa) = (Walk(before, -1.0), Walk(after, 1.0));
            if (Along(k, 1.0, 0.0, before, (wb.From + wb.To) * 0.5) is not { } left || Along(k, -1.0, 0.0, after, (wa.From + wa.To) * 0.5) is not { } right)
                continue;
            var middle = (left + right) * 0.5;
            if (middle - CrossWide * 0.5 > 0.0 && middle + CrossWide * 0.5 + StopClear < Most(k))
                arms[k] = arms[k] with { Cross = (middle - CrossWide * 0.5, middle + CrossWide * 0.5) };
        }

        // (A road without curbs stopping short of the sidewalk that crosses it.)
        for (var k = 0; k < n; k++)
        {
            if (arms[k].Shape.Section.Curbs)
                continue;
            foreach (var (side, other) in (ReadOnlySpan<(double, int)>)[(1.0, (k + n - 1) % n), (-1.0, (k + 1) % n)])
                if (Walks(other, -side) && Along(k, side, 0.0, other, Walk(other, -side).To) is { } past && past < Most(k) + CrossWide)
                    arms[k] = arms[k] with { WalkPast = Math.Max(arms[k].WalkPast, past) };
        }

        // (How far out along each arm the corners reach.)
        for (var i = 0; i < n; i++)
        {
            var j = (i + 1) % n;
            double Reach(int k, double side, int other)
            {
                var arm = arms[k];
                if (!arm.Shape.Section.Curbs)
                    return arm.Setback;
                var to = arm.Setback;
                if (landing[i])
                    to = Math.Max(Math.Max(to, (Along(k, side, Walk(k, side).To, other, Walk(other, -side).To) ?? 0.0) + 0.2), arm.Cross is { } cross ? cross.To + RampSide : 0.0);
                else if (!arms[other].Shape.Section.Curbs)
                    to = Math.Max(to, (Along(k, side, Walk(k, side).To, other, 0.0) ?? 0.0) + WalkRamp);
                return Math.Min(to, Most(k));
            }

            var (right, left) = (Reach(i, -1.0, j), Reach(j, 1.0, i));
            arms[i] = arms[i] with { EdgeRight = right };
            arms[j] = arms[j] with { EdgeLeft = left };
        }

        for (var k = 0; k < n; k++)
            if (arms[k].Shape.Section.CurbedMedian)
                arms[k] = arms[k] with { Nose = Math.Max(arms[k].Setback, arms[k].Cross is { } cross ? cross.To + NoseClear : 0.0) };

        for (var i = 0; i < n; i++)
        {
            var j = (i + 1) % n;
            if (arms[i].Shape.Section.Curbs || arms[j].Shape.Section.Curbs)
                corners[i] = corners[i] with { Edging = EdgingOf(i, j) };
        }

        return junction;

        CornerEdge EdgingOf(int i, int j)
        {
            var (a, c) = (arms[i], arms[j]);
            var (curbA, curbC) = (a.Shape.Section.Curbs, c.Shape.Section.Curbs);
            // (Along the pavement's edge: in along the first arm from where its own curb starts, round the corner, and out along the next.)
            var path = new List<(double3 At, (double X, double Z) Out)>();
            void Leg(Arm arm, double side, double from, double to)
            {
                var steps = Math.Max(1, (int)Math.Ceiling(Math.Abs(to - from) / 0.5));
                for (var k = 0; k <= steps; k++)
                {
                    var s = from + (to - from) * k / steps;
                    var way = arm.Shape.WayOut(node, s);
                    path.Add((arm.Shape.FromNode(node, s, side * arm.Half), side > 0.0 ? JunctionGeometry.LeftOf(way) : Right(way)));
                }
            }

            if (curbA && a.EdgeRight > a.Setback + 0.01)
                Leg(a, -1.0, a.EdgeRight, a.Setback);
            var first = Math.Max(path.Count - 1, 0);
            var kerb = corners[i].Kerb;
            for (var k = path.Count > 0 ? 1 : 0; k < kerb.Count; k++)
            {
                if (k > 0 && corners[i].Centre is not null)
                    path.Add(((kerb[k - 1].At + kerb[k].At) * 0.5, Slerp(kerb[k - 1].Out, kerb[k].Out, 0.5)));
                path.Add(kerb[k]);
            }

            var last = path.Count - 1;
            if (curbC && c.EdgeLeft > c.Setback + 0.01)
            {
                path.RemoveAt(last);
                Leg(c, 1.0, c.Setback, c.EdgeLeft);
            }

            var along = new double[path.Count];
            for (var k = 1; k < path.Count; k++)
                along[k] = along[k - 1] + Math.Sqrt((path[k].At.X - path[k - 1].At.X) * (path[k].At.X - path[k - 1].At.X) + (path[k].At.Z - path[k - 1].At.Z) * (path[k].At.Z - path[k - 1].At.Z));

            if (curbA != curbC)
                return Dropped(i, j, path, along, first, last, curbA);

            // (Down at each crosswalk that comes to it.)
            double High(double3 p)
            {
                var high = 1.0;
                foreach (var (arm, k, side) in (ReadOnlySpan<(Arm, int, double)>)[(a, i, -1.0), (c, j, 1.0)])
                {
                    if (arm.Cross is not var (from, to) || !landing[i])
                        continue;
                    var (at, way, off) = EdgeOf(k, side);
                    var s = arm.Setback + (p.X - at.X) * way.X + (p.Z - at.Z) * way.Z;
                    if ((p.X - at.X) * off.X + (p.Z - at.Z) * off.Z > CrossWide)
                        continue;
                    high = Math.Min(high, Math.Clamp(Math.Max(from + 0.5 - s, s - to + 0.5) / RampSide, 0.08, 1.0));
                }

                return high;
            }

            var curb = path.Select((p, k) => new CurbPoint(p.At, p.Out, High(p.At), along[k])).ToList();
            if (!landing[i])
                return new CornerEdge(curb, true, [], false, Walks(i, -1.0) && Walks(j, 1.0) ? (Walk(i, -1.0), Walk(j, 1.0)) : null, null);
            // (The landing: from where the two sidewalks' outer edges meet, along the first's end, the back of the curb, and the next's end.)
            var (wa, wc) = (Walk(i, -1.0), Walk(j, 1.0));
            var (ea, ec) = (EdgeOf(i, -1.0), EdgeOf(j, 1.0));
            var outer = Meet(ea.At, ea.Off, wa.To, ec.At, ec.Off, wc.To) ?? (curb[curb.Count / 2].Off(wa.To, 0.0) is var o ? (o.X, o.Z) : default);
            // (Where two roads meet sharply, those edges cross over the pavement: kept behind the curb.)
            if (corners[i].Centre is { } c0 && corners[i].Radius > LeastLanding && curb[(first + last) / 2].At is var apex &&
                (outer.Item1 - c0.X) * (apex.X - c0.X) + (outer.Item2 - c0.Z) * (apex.Z - c0.Z) > 0.0 &&
                Math.Sqrt((outer.Item1 - c0.X) * (outer.Item1 - c0.X) + (outer.Item2 - c0.Z) * (outer.Item2 - c0.Z)) is var reach && reach > corners[i].Radius - LeastLanding)
                outer = (c0.X + (outer.Item1 - c0.X) * (corners[i].Radius - LeastLanding) / reach, c0.Z + (outer.Item2 - c0.Z) * (corners[i].Radius - LeastLanding) / reach);
            var height = (path[first].At.Y + path[last].At.Y) * 0.5 + Math.Max(WalkHigh(wa.To), WalkHigh(wc.To));
            var ring = new List<double3> { new(outer.Item1, height, outer.Item2), curb[0].Off(wa.To, WalkHigh(wa.To)) };
            if (wa.To > wa.From && wa.From > RoadSection.CurbWide)
                ring.Add(curb[0].Off(wa.From, WalkHigh(wa.From)));
            ring.AddRange(curb.Select(p => p.Off(RoadSection.CurbWide, p.Top)));
            if (wc.To > wc.From && wc.From > RoadSection.CurbWide)
                ring.Add(curb[^1].Off(wc.From, WalkHigh(wc.From)));
            ring.Add(curb[^1].Off(wc.To, WalkHigh(wc.To)));
            return new CornerEdge(curb, false, [ring], true, null, null);
        }

        // (A corner with a road without curbs: the curbed one's dropped to its pavement, and its sidewalk run on and ramped down to it.)
        CornerEdge Dropped(int i, int j, List<(double3 At, (double X, double Z) Out)> path, double[] along, int first, int last, bool curbA)
        {
            var (own, other, side) = curbA ? (i, j, -1.0) : (j, i, 1.0);
            var walk = Walk(own, side);
            var (at, _, off) = EdgeOf(own, side);
            // (Seen from the curbed road's end.)
            var length = along[^1];
            var ordered = curbA ? path.Select((p, k) => (p.At, p.Out, S: along[k])).ToList() : [.. path.Select((p, k) => (p.At, p.Out, S: length - along[k])).Reverse()];
            var turn = curbA ? along[first] : length - along[last];
            double Out(double3 p) => (p.X - at.X) * off.X + (p.Z - at.Z) * off.Z;
            // (On along the other road's edge, as far as past the sidewalk.)
            var on = new List<(double3 At, double S)>(ordered.Where(p => p.S >= turn - 1e-6).Select(p => (p.At, p.S)));
            var arm = arms[other];
            for (var k = 1; k <= 24 && Out(on[^1].At) < walk.To + 0.1; k++)
            {
                // (Straight on past its end, where it's shorter than that: over what it runs on to.)
                var (s, end) = (arm.Setback + k * 0.5, arm.Shape.Length);
                var (p, way) = (arm.Shape.FromNode(node, Math.Min(s, end), -side * arm.Half), arm.Shape.WayOut(node, Math.Min(s, end)));
                on.Add((s > end ? new double3(p.X + way.X * (s - end), p.Y, p.Z + way.Z * (s - end)) : p, length + k * 0.5));
            }

            (double3 At, double S, int Next)? Where(double o)
            {
                for (var k = 1; k < on.Count; k++)
                    if (Out(on[k].At) >= o)
                    {
                        var (o0, o1) = (Out(on[k - 1].At), Out(on[k].At));
                        var share = Math.Clamp((o - o0) / Math.Max(o1 - o0, 1e-9), 0.0, 1.0);
                        return (on[k - 1].At + (on[k].At - on[k - 1].At) * share, on[k - 1].S + (on[k].S - on[k - 1].S) * share, k);
                    }

                return null;
            }

            var walks = new List<List<double3>>();
            (double3, double3)? meets = null;
            var low = length;
            if (walk.To > walk.From && Where(walk.From) is { } near && Where(walk.To) is { } far)
            {
                low = Math.Min(low, near.S);
                var lift = new double3(0.0, BandLift, 0.0);
                var start = new CurbPoint(ordered[0].At, ordered[0].Out, 1.0, 0.0);
                var ring = new List<double3> { start.Off(walk.To, WalkHigh(walk.To)), start.Off(walk.From, WalkHigh(walk.From)), near.At + lift };
                for (var k = near.Next; k < far.Next; k++)
                    ring.Add(on[k].At + lift);
                ring.Add(far.At + lift);
                walks.Add(ring);
                meets = (near.At, far.At);
            }

            var drop = Math.Min(Math.Max(low, 0.5), 1.5);
            var curb = ordered.Select(p => new CurbPoint(p.At, p.Out, Math.Clamp((low - p.S) / drop, 0.0, 1.0), p.S)).ToList();
            if (!curbA)
                curb.Reverse();
            return new CornerEdge(curb, true, walks, false, null, meets) { Mixed = true };
        }
    }

    /// The least a corner's landing goes back from the curb, at its middle (metres).
    private const double LeastLanding = 1.6;

    /// How far a sidewalk across a driveway is over it.
    private const double BandLift = 0.012;

    /// The ground under a corner of a curbed road's junction: under its landing, and under its pavement round its curve.
    private static IEnumerable<Trackbed.Patch> PatchesOf(RoadNode node, Corner corner, CornerEdge edging)
    {
        static Trackbed.Patch Fan(IEnumerable<double3> ring, bool paved, IEnumerable<double3> open)
        {
            var points = ring.Select(p => (p.X, p.Y - Crossings.Pavement, p.Z)).ToArray();
            return new Trackbed.Patch(points, [.. Enumerable.Range(1, points.Length - 2).Select(k => (0, k, k + 1))], paved, [.. open.Select(p => (p.X, p.Y, p.Z))]);
        }

        if (edging.Landing)
            yield return Fan(edging.Walks[0], false, []);
        if (corner.Centre is not null)
        {
            var low = corner.Kerb.Min(k => k.At.Y) - (edging.Mixed ? 0.0 : Trackbed.Kerb.Dug);
            yield return Fan(corner.Kerb.Select(k => edging.Mixed ? k.At : k.At - new double3(0.0, Trackbed.Kerb.Dug, 0.0)).Prepend(new double3(node.X, low, node.Z)), true, edging.Curb.Select(p => p.At + new double3(0.0, p.Top - CutUnder, 0.0)));
        }
    }

    // --- A street straight on past driveways. ---

    /// A curbed street running straight on through a junction where only driveways and alleys meet it: its two arms, and each of the others
    /// with its apron: concrete from the street's edge (its middle) round by its kerbs to its end.
    private sealed record ThroughStreet(int A, int B, Dictionary<int, (double3 Middle, List<double3> Ring)> Aprons);

    private static ThroughStreet? ThroughOf(Junction junction)
    {
        var (node, arms, n) = (junction.Node, junction.Arms, junction.Arms.Length);
        var curbed = Enumerable.Range(0, n).Where(k => arms[k].Shape.Section.Curbs).ToArray();
        if (curbed.Length != 2 || arms.Any(a => !a.Shape.Section.Curbs && a.Shape.Segment.Type is not (RoadType.Driveway or RoadType.Alley)))
            return null;
        var (a, b) = (curbed[0], curbed[1]);
        var (sa, sb) = (arms[a].Shape, arms[b].Shape);
        if (sa.Segment.Type != sb.Segment.Type || Math.Abs(arms[a].Half - arms[b].Half) > 0.01 || sa.Across().Length != sb.Across().Length ||
            Dot(sa.WayOut(node, 0.0), sb.WayOut(node, 0.0)) > -0.94)
            return null;
        var aprons = new Dictionary<int, (double3, List<double3>)>();
        for (var k = 0; k < n; k++)
        {
            if (k == a || k == b)
                continue;
            // (Only one to a side: two would share the street's edge.)
            var (before, after) = ((k + n - 1) % n, (k + 1) % n);
            if (!(before == a && after == b || before == b && after == a))
                return null;
            var middle = Mean(arms[after].Shape.FromNode(node, 0.0, arms[after].Half), arms[before].Shape.FromNode(node, 0.0, -arms[before].Half));
            aprons[k] = (middle, [.. junction.Corners[before].Kerb.Select(p => p.At), .. arms[k].Shape.Across().Skip(1).SkipLast(1).Select(l => arms[k].Shape.FromNode(node, arms[k].Setback, l)),
                .. junction.Corners[k].Kerb.Select(p => p.At)]);
        }

        return new ThroughStreet(a, b, aprons);
    }

    private static double3 Mean(double3 a, double3 b) => new((a.X + b.X) * 0.5, (a.Y + b.Y) * 0.5, (a.Z + b.Z) * 0.5);

    /// It drawn: the street's own surface and gutters from one arm's end to the other's, and the aprons.
    private static void Through(MeshBuilder b, Junction junction, ThroughStreet through)
    {
        var node = junction.Node;
        foreach (var (k, o) in (ReadOnlySpan<(int, int)>)[(through.A, through.B), (through.B, through.A)])
        {
            var (arm, other) = (junction.Arms[k], junction.Arms[o]);
            var shape = arm.Shape;
            var starts = shape.StartsAt(node);
            var row = shape.Across();
            for (var c = 0; c + 1 < row.Length; c++)
            {
                var (l0, l1) = (row[c], row[c + 1]);
                double3 End(double l) => shape.FromNode(node, arm.Setback, l);
                double3 Middle(double l) => Mean(shape.FromNode(node, 0.0, l), other.Shape.FromNode(node, 0.0, -l));
                var (p0, p1) = starts ? (l0, l1) : (-l0, -l1);
                var (material, zero) = shape.Paving(p0, p1, false);
                var (s0, s1) = starts ? ((float)arm.Setback, 0f) : ((float)(shape.Length - arm.Setback), (float)shape.Length);
                b.Quad(End(l0), Middle(l0), Middle(l1), End(l1), MeshBuilder.Up, new float2(s0, (float)(p0 - zero)), new float2(s1, (float)(p0 - zero)), new float2(s1, (float)(p1 - zero)),
                    new float2(s0, (float)(p1 - zero)), Crossings.ByEdge(material, shape.FromEdge(p0)), Crossings.ByEdge(material, shape.FromEdge(p1)));
            }
        }

        foreach (var (k, (middle, ring)) in through.Aprons)
        {
            var way = junction.Arms[k].Shape.WayOut(node, junction.Arms[k].Setback);
            float2 Uv(double3 p) => new((float)((p.X - middle.X) * way.X + (p.Z - middle.Z) * way.Z + 0.3), (float)((p.Z - middle.Z) * way.X - (p.X - middle.X) * way.Z));
            for (var r = 0; r + 1 < ring.Count; r++)
            {
                var (p, q) = (ring[r], ring[r + 1]);
                // (Along the street's edge itself, nothing.)
                if (Math.Abs((p.X - middle.X) * (q.Z - middle.Z) - (p.Z - middle.Z) * (q.X - middle.X)) > 1e-3)
                {
                    b.Triangle(middle, p, q, MeshBuilder.Up, Uv(middle), Uv(p), Uv(q), Concrete(node.Id * 5 + k, 0.0));
                    Hole(b, middle, p, q, q);
                }
            }
        }
    }

    /// A junction's corners' curbs, gutters and sidewalks, the sidewalks across its driveways, and its crosswalks, drawn on its pad (its
    /// ring and its middle).
    private static void Edging(MeshBuilder b, Junction junction, List<double3> ring, double3 middle, ThroughStreet? through)
    {
        var node = junction.Node;
        var n = junction.Arms.Length;
        double3 On(double3 p, double lift) => new(p.X, PadHeight(ring, middle, (p.X, p.Z)) + lift, p.Z);
        for (var i = 0; i < n; i++)
        {
            var corner = junction.Corners[i];
            if (corner.Edging is not { } edging)
                continue;
            var id = node.Id * 5 + i;
            CurbRun(b, edging.Curb, id, edging.Grass, []);
            if (edging.Run is var (start, end))
                WalkRun(b, edging.Curb, start, end, (false, false), id, []);
            foreach (var walk in edging.Walks)
                Landing(b, walk, junction.Arms[i].Shape.WayOut(node, 0.0), id);
            // (Its gutter, over the pad.)
            var along = 0.0;
            for (var k = 0; k + 1 < corner.Kerb.Count && corner.Centre is not null && through is null; k++)
            {
                var ((p, op), (q, oq)) = (corner.Kerb[k], corner.Kerb[k + 1]);
                var next = along + Math.Sqrt((q.X - p.X) * (q.X - p.X) + (q.Z - p.Z) * (q.Z - p.Z));
                double3 In(double3 at, (double X, double Z) off) => On(new double3(at.X - off.X * RoadSection.Gutter, 0.0, at.Z - off.Z * RoadSection.Gutter), GutterLift);
                b.Quad(p + new double3(0.0, GutterLift, 0.0), q + new double3(0.0, GutterLift, 0.0), In(q, oq), In(p, op), MeshBuilder.Up, new float2((float)along, (float)RoadSection.Gutter),
                    new float2((float)next, (float)RoadSection.Gutter), new float2((float)next, 0f), new float2((float)along, 0f), Gutters(id));
                along = next;
            }
        }

        for (var k = 0; k < n; k++)
        {
            var arm = junction.Arms[k];
            double3 Over(double3 p, double lift)
            {
                var way = arm.Shape.WayOut(node, arm.Setback);
                var end = arm.Shape.FromNode(node, arm.Setback, 0.0);
                var past = (p.X - end.X) * way.X + (p.Z - end.Z) * way.Z;
                if (past <= 0.0)
                    return through?.Aprons.TryGetValue(k, out var apron) == true ? new double3(p.X, PadHeight(apron.Ring, apron.Middle, (p.X, p.Z)) + lift, p.Z) : On(p, lift);
                var left = JunctionGeometry.LeftOf(way);
                return new double3(p.X, arm.Shape.FromNode(node, arm.Setback + past, Math.Clamp((p.X - end.X) * left.X + (p.Z - end.Z) * left.Z, -arm.Half, arm.Half)).Y + lift, p.Z);
            }

            // (A sidewalk on across a driveway or an alley, from one side's to the other's.)
            if (arm.Shape.Segment.Type is RoadType.Driveway or RoadType.Alley && junction.Corners[(k + n - 1) % n].Edging?.Meets is var (from0, to0) &&
                junction.Corners[k].Edging?.Meets is var (from1, to1))
            {
                const int Across = 6;
                for (var x = 0; x < Across; x++)
                {
                    var (s0, s1) = (x / (double)Across, (x + 1) / (double)Across);
                    var points = new[] { from0 + (from1 - from0) * s0, from0 + (from1 - from0) * s1, to0 + (to1 - to0) * s1, to0 + (to1 - to0) * s0 }.Select(p => Over(p, BandLift)).ToArray();
                    var wide = Math.Sqrt((from1.X - from0.X) * (from1.X - from0.X) + (from1.Z - from0.Z) * (from1.Z - from0.Z));
                    var deep = Math.Sqrt((to0.X - from0.X) * (to0.X - from0.X) + (to0.Z - from0.Z) * (to0.Z - from0.Z));
                    b.Quad(points[0], points[1], points[2], points[3], MeshBuilder.Up, new float2(0.3f, (float)(wide * s0)), new float2(0.3f, (float)(wide * s1)),
                        new float2(0.3f + (float)deep, (float)(wide * s1)), new float2(0.3f + (float)deep, (float)(wide * s0)), Concrete(node.Id * 5 + k, WalkJoints));
                    Hole(b, points[0], points[1], points[2], points[3]);
                }
            }

            if (arm.Cross is not var (near, far) || Crossings.Unpaved(arm.Shape.Segment.Surface))
                continue;
            // (Its crosswalk: bars along the road, or, a small street's, a line each side.)
            var paint = RoadSection.LineMaterial(false, node.Id * 7 + k, arm.Shape.Section.Wear);
            var half = arm.Half - RoadSection.Gutter;
            if (arm.Shape.Section.Rank >= SmallStreet)
                foreach (var s in (ReadOnlySpan<double>)[near + CrossLine * 0.5, far - CrossLine * 0.5])
                    Strip(b, [.. Enumerable.Range(0, 17).Select(x => Over(arm.Shape.FromNode(node, s, half - half * x / 8.0), RoadSection.PaintLift))], CrossLine, paint);
            else
            {
                var bars = Math.Max(1, (int)Math.Floor((half * 2.0 + BarGap) / (BarWide + BarGap)));
                var side = (bars * (BarWide + BarGap) - BarGap) * 0.5 - BarWide * 0.5;
                for (var x = 0; x < bars; x++)
                    Strip(b, [.. Enumerable.Range(0, 5).Select(s => Over(arm.Shape.FromNode(node, near + (far - near) * s / 4.0, side - x * (BarWide + BarGap)), RoadSection.PaintLift))], BarWide, paint);
            }
        }
    }

    /// How far a corner's gutter is over its pad; and the least rank of a street whose crosswalks are two lines, not bars.
    private const double GutterLift = 0.004;
    private const int SmallStreet = 45;

    /// A landing or a stretch of sidewalk drawn: an outline fanned from its first place, its joints square to a way; its edges down into the ground.
    private static void Landing(MeshBuilder b, List<double3> ring, (double X, double Z) way, int id)
    {
        var material = Concrete(id, WalkJoints);
        var o = ring[0];
        float2 Uv(double3 p) => new((float)(0.3 + Math.Abs((p.X - o.X) * -way.Z + (p.Z - o.Z) * way.X)), (float)((p.X - o.X) * way.X + (p.Z - o.Z) * way.Z));
        for (var k = 1; k + 1 < ring.Count; k++)
        {
            b.Triangle(o, ring[k], ring[k + 1], MeshBuilder.Up, Uv(o), Uv(ring[k]), Uv(ring[k + 1]), material);
            Hole(b, o, ring[k], ring[k + 1], ring[k + 1]);
        }

        // (The ground just under its edges all round.)
        var under = new double3(0.0, -CutUnder, 0.0);
        for (var k = 0; k < ring.Count; k++)
            b.Cuts.Add(GroundCut.Edge(ring[k] + under, ring[(k + 1) % ring.Count] + under));
        var down = new double3(0.0, -CurbDeep, 0.0);
        var middle = ring.Aggregate(new double3(0.0, 0.0, 0.0), (sum, p) => sum + p) * (1.0 / ring.Count);
        foreach (var (p, q) in (ReadOnlySpan<(double3, double3)>)[(ring[0], ring[1]), (ring[^1], ring[0]), (ring[1], ring[2])])
        {
            var out_ = (p + q) * 0.5 - middle;
            var length = (float)Math.Sqrt((q.X - p.X) * (q.X - p.X) + (q.Z - p.Z) * (q.Z - p.Z));
            b.Quad(p, q, q + down, p + down, new double3(out_.X, 0.0, out_.Z), new float2(0.3f, 0.2f), new float2(0.3f + length, 0.2f), new float2(0.3f + length, 0.5f), new float2(0.3f, 0.5f), Concrete(id, 0.0));
        }
    }

    /// The ground taken away under a four-cornered slab, up to its edges all round.
    private static void Bed(MeshBuilder b, (double X, double Y, double Z)[] ring)
    {
        var at = ring.Select(p => new double3(p.X, p.Y, p.Z)).ToArray();
        Hole(b, at[0], at[1], at[2], at[3]);
        for (var k = 0; k < at.Length; k++)
            b.Cuts.Add(GroundCut.Edge(at[k] - new double3(0.0, CutUnder, 0.0), at[(k + 1) % at.Length] - new double3(0.0, CutUnder, 0.0)));
    }

    /// The ground taken away under a slab.
    private static void Hole(MeshBuilder b, double3 p, double3 q, double3 r, double3 s)
    {
        void Add(double3 a, double3 c, double3 d, double3 e) => b.Cuts.Add(GroundCut.Hole((a.X, a.Z), (c.X, c.Z), (d.X, d.Z), (e.X, e.Z)));
        // (One with a hollow corner or its edges crossed, on the inside of a tight bend: as the two triangles it's drawn as.)
        double Turn(double3 a, double3 c, double3 d) => (c.X - a.X) * (d.Z - c.Z) - (c.Z - a.Z) * (d.X - c.X);
        var turns = new[] { Turn(p, q, r), Turn(q, r, s), Turn(r, s, p), Turn(s, p, q) };
        if (turns.Min() < -1e-6 && turns.Max() > 1e-6)
        {
            Add(p, q, r, r);
            Add(p, r, s, s);
        }
        else
            Add(p, q, r, s);
    }

    // --- A house's front walk. ---

    /// How wide a surface's end is that's a walk's, and how far short of a sidewalk it's joined to it; how far in under the
    /// walk the slab that joins it starts, and how far down there (metres).
    private const double WalkEndLeast = 0.7, WalkEndMost = 2.2, WalkShort = 2.5, WalkUnder = 0.4, WalkDown = 0.01;

    /// The slabs that carry a building's walks on to the sidewalk they stop short of: each as a surface of its own, laid in what the walk is
    /// (concrete, where the building's model draws it itself).
    public static List<RoadArea> WalkLinks(RoadArea area, IEnumerable<RoadSegment> near)
    {
        var links = new List<RoadArea>();
        if (area.Building == 0 || area.Corners.Length < 3 || Crossings.Unpaved(area.Surface))
            return links;
        var ring = area.Corners;
        for (var k = 0; k < ring.Length; k++)
        {
            var (a, b) = (ring[k], ring[(k + 1) % ring.Length]);
            var wide = Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Z - a.Z) * (b.Z - a.Z));
            if (wide is < WalkEndLeast or > WalkEndMost)
                continue;
            var out_ = Outline.Off(ring, k);
            var middle = (X: (a.X + b.X) * 0.5, Z: (a.Z + b.Z) * 0.5);
            (double X, double Y, double Z) Under((double X, double Y, double Z) c) => (c.X - out_.X * WalkUnder, c.Y - WalkDown, c.Z - out_.Z * WalkUnder);
            var (best, least) = (((double X, double Y, double Z)[]?)null, WalkShort);
            foreach (var segment in near)
            {
                var section = segment.Section;
                if (!section.Curbs || section.WalkWide <= 0.0)
                    continue;
                var shape = new Shape(segment, _ => null);
                // (Where the sidewalk's far edge is by a place, how far past it the place is, and the way to it.)
                ((double X, double Y, double Z) At, double Past, double Facing)? By((double X, double Z) p)
                {
                    var t = segment.Part.NearestShare(p);
                    if (t is <= 0.0 or >= 1.0)
                        return null;
                    var on = segment.Part.At(t);
                    var left = JunctionGeometry.LeftOf(segment.Part.DirectionAt(t));
                    var across = (p.X - on.X) * left.X + (p.Z - on.Z) * left.Z;
                    var side = across > 0.0 ? 1.0 : -1.0;
                    if (!shape.WalkOn(side))
                        return null;
                    var edge = section.Outer + shape.Walk(side).To;
                    var at = shape.At(t * shape.Length, side * edge);
                    return ((at.X, shape.At(t * shape.Length, side * section.Outer).Y + WalkHigh(shape.Walk(side).To), at.Z), Math.Abs(across) - edge, -side * (left.X * out_.X + left.Z * out_.Z));
                }

                if (By(middle) is var (_, past, facing) && past > 0.02 && past < least && facing > 0.8 && By((a.X, a.Z)) is var (toA, pastA, _) && By((b.X, b.Z)) is var (toB, pastB, _) && pastA > 0.0 && pastB > 0.0)
                    (best, least) = ([Under(a), toA, toB, Under(b)], past);
            }

            if (best is not null)
                links.Add(new RoadArea { Id = area.Id, Links = true, Tile = area.Tile, Look = new AreaLook(best, area.Surface == Crossings.Levelled ? "Concrete" : area.Surface, [], area.Look.Condition) });
        }

        return links;
    }

    // --- Along a piece. ---

    /// Whether a place so far along is in one of some stretches.
    private static bool Within((double From, double To)[] stretches, double s) => Array.Exists(stretches, w => s >= w.From && s <= w.To);

    /// A curb along places on the pavement's edge: its face, its top; and (grass) the fill sloping down behind it into the ground, none
    /// over a bridge.
    private static void CurbRun(MeshBuilder b, List<CurbPoint> points, int id, bool grass, (double From, double To)[] bridged, double fill = FillWide, Func<CurbPoint, double>? paved = null)
    {
        var material = Concrete(id, CurbJoints);
        var earth = new float2(MaterialLibrary.Code(6, MaterialLibrary.LookOf("Verge", "Road.Dirt")), Crossings.RoadSeed(id));
        const double Wide = RoadSection.CurbWide;
        // (Only as far as there's pavement over it.)
        double Under(CurbPoint c) => Math.Min(GroundCuts.Under, paved?.Invoke(c) ?? GroundCuts.Under);
        for (var k = 0; k + 1 < points.Count; k++)
        {
            var (p, q) = (points[k], points[k + 1]);
            if (Math.Abs(q.Along - p.Along) < 1e-4 || p.High <= 0.0 && q.High <= 0.0)
                continue;
            void Face(double o0, double up0P, double up0Q, double o1, double up1P, double up1Q, double3 hint, double u0, double u1, float2 look) =>
                b.Quad(p.Off(o0, up0P), q.Off(o0, up0Q), q.Off(o1, up1Q), p.Off(o1, up1P), hint, new float2((float)u0, (float)p.Along), new float2((float)u0, (float)q.Along),
                    new float2((float)u1, (float)q.Along), new float2((float)u1, (float)p.Along), look);
            Face(0.0, -0.03, -0.03, CurbLean, p.Top, q.Top, new double3(-p.Out.X - q.Out.X, 0.1, -p.Out.Z - q.Out.Z), 0.3, 0.3 + RoadSection.CurbHigh, material);
            Face(CurbLean, p.Top, q.Top, Wide, p.Top, q.Top, MeshBuilder.Up, 0.5, 0.5 + Wide, material);
            if (Within(bridged, (p.Along + q.Along) * 0.5))
                continue;
            GroundCut Cut(double3 a, double3 b, double3 c, double3 d) => new((a.X, a.Z), (b.X, b.Z), (c.X, c.Z), (d.X, d.Z), a.Y, b.Y);
            // (Lower where a sidewalk or concrete lies right behind it.)
            var under = grass ? CutUnder : FillFall;
            b.Cuts.Add(Cut(p.Off(CutAt, p.Top - under), q.Off(CutAt, q.Top - under), q.Off(-Under(q), 0.0), p.Off(-Under(p), 0.0)));
            if (grass)
                Face(Wide, p.Top - FillUnder, q.Top - FillUnder, Wide + fill, p.Top - FillFall, q.Top - FillFall, MeshBuilder.Up, 0.0, fill, earth);
        }
    }

    /// A sidewalk along places on the pavement's edge, from and to so far past it (at its start, and at its end): its top and its sides, and
    /// its ends where it stops (caps); on a bridge, its grass strip paved.
    private static void WalkRun(MeshBuilder b, List<CurbPoint> points, (double From, double To) start, (double From, double To) end, (bool Start, bool End) caps, int id,
        (double From, double To)[] bridged)
    {
        if (points.Count < 2)
            return;
        var (material, plain) = (Concrete(id, WalkJoints), Concrete(id, 0.0));
        var (s0, s1) = (points[0].Along, points[^1].Along);
        (double From, double To) At(CurbPoint p)
        {
            var share = Math.Abs(s1 - s0) < 1e-9 ? 0.0 : (p.Along - s0) / (s1 - s0);
            return (start.From + (end.From - start.From) * share, start.To + (end.To - start.To) * share);
        }

        for (var k = 0; k + 1 < points.Count; k++)
        {
            var (p, q) = (points[k], points[k + 1]);
            if (Math.Abs(q.Along - p.Along) < 1e-4)
                continue;
            var (wp, wq) = (At(p), At(q));
            // (Down to the pavement with the curb, where the road stops.)
            var (hp, hq) = (Math.Max(p.High, 0.1), Math.Max(q.High, 0.1));
            void Face(double op, double oq, double op1, double oq1, double down, double3 hint, float2 look) =>
                b.Quad(p.Off(op, WalkHigh(op) * hp), q.Off(oq, WalkHigh(oq) * hq), q.Off(oq1, WalkHigh(oq1) * hq - down), p.Off(op1, WalkHigh(op1) * hp - down), hint,
                    new float2(0.3f, (float)p.Along), new float2(0.3f, (float)q.Along), new float2((float)(0.3 + Math.Abs(oq1 - oq) + down), (float)q.Along),
                    new float2((float)(0.3 + Math.Abs(op1 - op) + down), (float)p.Along), look);
            var out_ = new double3(p.Out.X + q.Out.X, 0.0, p.Out.Z + q.Out.Z);
            Face(wp.From, wq.From, wp.To, wq.To, 0.0, MeshBuilder.Up, material);
            Face(wp.To, wq.To, wp.To, wq.To, CurbDeep, out_, plain);
            if (!Within(bridged, (p.Along + q.Along) * 0.5))
            {
                // (The ground taken away under it, just under its top at both its edges.)
                double3 Edge(CurbPoint c, double o, double high) => c.Off(o, WalkHigh(o) * high - CutUnder);
                var (a0, a1, b0, b1) = (Edge(p, wp.From, hp), Edge(p, wp.To, hp), Edge(q, wq.From, hq), Edge(q, wq.To, hq));
                Hole(b, a0, b0, b1, a1);
                b.Cuts.Add(GroundCut.Edge(a1, b1));
                if (wp.From > RoadSection.CurbWide + 0.01 || wq.From > RoadSection.CurbWide + 0.01)
                    b.Cuts.Add(GroundCut.Edge(a0, b0));
            }

            if (wp.From <= RoadSection.CurbWide + 0.01 && wq.From <= RoadSection.CurbWide + 0.01)
                continue;
            if (Within(bridged, (p.Along + q.Along) * 0.5))
                Face(RoadSection.CurbWide, RoadSection.CurbWide, wp.From, wq.From, 0.0, MeshBuilder.Up, material);
            else
                Face(wp.From, wq.From, wp.From, wq.From, CurbDeep, out_ * -1.0, plain);
        }

        foreach (var (stops, p, other) in (ReadOnlySpan<(bool, CurbPoint, CurbPoint)>)[(caps.Start, points[0], points[1]), (caps.End, points[^1], points[^2])])
        {
            if (!stops)
                continue;
            var (from, to) = At(p);
            var hint = p.At - other.At;
            var low = Math.Max(p.High, 0.1);
            b.Quad(p.Off(from, WalkHigh(from) * low), p.Off(to, WalkHigh(to) * low), p.Off(to, WalkHigh(to) * low - CurbDeep), p.Off(from, WalkHigh(from) * low - CurbDeep), new double3(hint.X, 0.0, hint.Z),
                new float2(0.3f, 0.2f), new float2((float)(0.3 + to - from), 0.2f), new float2((float)(0.3 + to - from), 0.5f), new float2(0.3f, 0.5f), plain);
        }
    }

    /// A curbed piece's curbs and sidewalks, each side from where a junction's corner has it start to where one has it end, and its median;
    /// its pavement's from so far along it to so far, its rows' places along it given.
    private static void Curbs(MeshBuilder b, Shape shape, double from, double to, double[] rows)
    {
        var (section, id) = (shape.Section, shape.Segment.Id);
        var bridged = shape.Bridged.Select(w => (w.From * shape.Length, w.To * shape.Length)).ToArray();
        // (The places along it between two, each row's and any others wanted.)
        double[] Places(double s0, double s1, params double[] others) =>
            [.. rows.Concat(others).Where(s => s > s0 + 0.05 && s < s1 - 0.05).Append(s0).Append(s1).Distinct().Order()];
        foreach (var side in (ReadOnlySpan<double>)[1.0, -1.0])
        {
            // (Its left's the left of its start's way out, and the right of its end's.)
            var s0 = shape.StartArm is { } a ? side > 0.0 ? a.EdgeLeft : a.EdgeRight : from;
            var s1 = shape.EndArm is { } e ? shape.Length - (side > 0.0 ? e.EdgeRight : e.EdgeLeft) : to;
            if (s1 - s0 < 0.1)
                continue;
            var (drop0, drop1) = (shape.StartArm is null && !shape.CurbsOn.Start, shape.EndArm is null && !shape.CurbsOn.End);
            var edge = side * section.Outer;
            var points = Places(s0, s1, s0 + CurbEnd, s1 - CurbEnd).Select(s =>
            {
                var (at, off) = (shape.At(s, edge), shape.At(s, edge + side));
                var high = Math.Min(drop0 ? (s - s0) / CurbEnd : 1.0, drop1 ? (s1 - s) / CurbEnd : 1.0);
                return new CurbPoint(at, (off.X - at.X, off.Z - at.Z), Math.Clamp(high, 0.0, 1.0), s);
            }).ToList();
            var walk = shape.Walk(side);
            CurbRun(b, points, id, !shape.WalkOn(side) || section.Strip, bridged);
            if (shape.WalkOn(side))
                WalkRun(b, points, walk, walk, (drop0, drop1), id, bridged);
        }

        if (!section.CurbedMedian)
            return;
        // (Paved flat between its carriageways, up to its median's noses and under them; all along, where it has no room for one.)
        var median = MedianOf(shape);
        var (paving, zero) = shape.Paving(shape.LaneFrom + 0.1, shape.LaneFrom + 0.1);
        void Flat(double s0, double s1)
        {
            var places = Places(s0, s1);
            for (var k = 0; k + 1 < places.Length; k++)
                b.Quad(shape.At(places[k], section.Inner), shape.At(places[k + 1], section.Inner), shape.At(places[k + 1], -section.Inner), shape.At(places[k], -section.Inner), MeshBuilder.Up,
                    new float2((float)places[k], (float)(section.Inner - zero)), new float2((float)places[k + 1], (float)(section.Inner - zero)),
                    new float2((float)places[k + 1], (float)(-section.Inner - zero)), new float2((float)places[k], (float)(-section.Inner - zero)), paving);
        }

        if (median is not var (tip0, tip1, round0, round1))
        {
            Flat(from, to);
            return;
        }

        tip0 = round0 > 0.0 ? tip0 : from;
        tip1 = round1 > 0.0 ? tip1 : to;
        if (round0 > 0.0)
            Flat(from, tip0 + round0);
        if (round1 > 0.0)
            Flat(tip1 - round1, to);
        const double Back = RoadSection.CurbWide;
        var (straight0, straight1) = (tip0 + round0, tip1 - round1);
        var (cap0, cap1) = (round0 > 0.0 ? Math.Min(straight0 + NosePast, straight1) : straight0, round1 > 0.0 ? Math.Max(straight1 - NosePast, straight0) : straight1);
        if (section.PavedMedian)
            (cap0, cap1) = (straight1, straight1);
        var slab = Concrete(id, 0.0);
        float2 Uv(double s, double l) => new((float)s, (float)l);
        foreach (var side in (ReadOnlySpan<double>)[1.0, -1.0])
        {
            var places = Places(straight0, straight1, cap0, cap1);
            var points = places.Select(s =>
            {
                var (at, off) = (shape.At(s, side * section.Inner), shape.At(s, side * (section.Inner - 1.0)));
                return new CurbPoint(at, (off.X - at.X, off.Z - at.Z), 1.0, s);
            }).ToList();
            CurbRun(b, points, id + 1, !section.PavedMedian, bridged, Math.Min(FillWide, section.Inner - Back - 0.05));
            // (Its concrete, level with its curb: at its noses, over a bridge, or all along.)
            for (var k = 0; k + 1 < points.Count; k++)
            {
                var middle = (places[k] + places[k + 1]) * 0.5;
                if (middle > cap0 && middle < cap1 && !Within(bridged, middle))
                    continue;
                b.Quad(points[k].Off(Back, points[k].Top), points[k + 1].Off(Back, points[k + 1].Top), points[k + 1].Off(section.Inner, points[k + 1].Top), points[k].Off(section.Inner, points[k].Top),
                    MeshBuilder.Up, Uv(places[k], side * (section.Inner - Back)), Uv(places[k + 1], side * (section.Inner - Back)), Uv(places[k + 1], 0.0), Uv(places[k], 0.0), slab);
                if (!Within(bridged, middle))
                    Hole(b, points[k].Off(Back, 0.0), points[k + 1].Off(Back, 0.0), points[k + 1].Off(section.Inner, 0.0), points[k].Off(section.Inner, 0.0));
            }
        }

        foreach (var (at, round, way) in (ReadOnlySpan<(double, double, double)>)[(straight0, round0, -1.0), (straight1, round1, 1.0)])
        {
            if (round <= 0.0)
                continue;
            const int Steps = 12;
            var d = shape.Part.DirectionAt(Math.Clamp(at / shape.Length, 0.0, 1.0));
            var left = JunctionGeometry.LeftOf(d);
            var points = new List<CurbPoint>();
            var along = 0.0;
            for (var k = 0; k <= Steps; k++)
            {
                var angle = Math.PI * k / Steps;
                var (sin, cos) = (Math.Sin(angle), Math.Cos(angle));
                var p = shape.At(at + way * round * sin, section.Inner * cos);
                var (ns, nl) = (way * sin / round, cos / section.Inner);
                var size = Math.Sqrt(ns * ns + nl * nl);
                (ns, nl) = (-ns / size, -nl / size);
                if (k > 0)
                    along += Math.Sqrt((p.X - points[^1].At.X) * (p.X - points[^1].At.X) + (p.Z - points[^1].At.Z) * (p.Z - points[^1].At.Z));
                points.Add(new CurbPoint(p, (d.X * ns + left.X * nl, d.Z * ns + left.Z * nl), 1.0, along));
            }

            var stops = way < 0.0 ? shape.StartArm is null && !shape.CurbsOn.Start : shape.EndArm is null && !shape.CurbsOn.End;
            var tip = shape.At(way < 0.0 ? from : to, 0.0);
            CurbRun(b, points, id + 2, false, [], paved: !stops ? null : c =>
            {
                var toward = -(c.Out.X * d.X + c.Out.Z * d.Z) * way;
                var ahead = ((tip.X - c.At.X) * d.X + (tip.Z - c.At.Z) * d.Z) * way - 0.02;
                return toward < 1e-3 ? GroundCuts.Under : Math.Max(ahead, 0.0) / toward;
            });
            var centre = shape.At(at, 0.0) + new double3(0.0, RoadSection.CurbHigh, 0.0);
            float2 Of(double3 p) => Uv((p.X - centre.X) * d.X + (p.Z - centre.Z) * d.Z + 0.7, (p.X - centre.X) * left.X + (p.Z - centre.Z) * left.Z);
            for (var k = 0; k < Steps; k++)
            {
                var (p, q) = (points[k].Off(Back, points[k].Top), points[k + 1].Off(Back, points[k + 1].Top));
                b.Triangle(centre, p, q, MeshBuilder.Up, Of(centre), Of(p), Of(q), slab);
                Hole(b, centre, p, q, q);
            }
        }
    }
}
