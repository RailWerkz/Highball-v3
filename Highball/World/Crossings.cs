namespace Highball.World;

/// Where a grade crossing's road crosses a track: how far along the road from the crossing's own place (metres, plus the way it faces),
/// the rails' top there, the way the track runs, where it is, and the track's grade there (the rails' rise a metre the way it runs).
public sealed record CrossingTrack(double S, double Y, (double X, double Z) Way, (double X, double Z) At, double Grade)
{
    /// The rails' top at a place near: as it is where the road crosses, risen with the track's grade along it.
    public double TopAt((double X, double Z) p) => Y + Grade * ((p.X - At.X) * Way.X + (p.Z - At.Z) * Way.Z);
}

/// A grade crossing laid out (Crossings.Lay): its road along the way it faces from its place (S, metres along it), from From to To.
/// Over every track it crosses there (those side by side, as one; PlateauFrom to PlateauTo) it's level with their rails; either side it
/// eases from them down (or up) to the ground over a ramp only as long as the height needs (RampFrom, RampTo), and past that it lies on
/// the ground (Ground: the ground along its middle, smoothed, every Crossings.GroundStep metres from From), shedding water to its edges.
public sealed record CrossingLayout(RouteObject Crossing, (double X, double Z) At, (double X, double Z) Way, CrossingTrack[] Tracks,
    double PlateauFrom, double PlateauTo, double From, double To, double RampFrom, double RampTo, float[] Ground)
{
    /// The way to the road's left.
    public (double X, double Z) Left => JunctionGeometry.LeftOf(Way);

    public double HalfWidth => Crossing.Width * 0.5;

    /// A place on the road: so far along it, so far to its left of its middle.
    public (double X, double Z) Point(double s, double left) =>
        (At.X + Way.X * s + Left.X * left, At.Z + Way.Z * s + Left.Z * left);

    /// The ground along the road's middle so far along it (smoothed).
    public double GroundAt(double s)
    {
        var x = Math.Clamp((s - From) / Crossings.GroundStep, 0.0, Ground.Length - 1.0);
        var k = Math.Min((int)x, Ground.Length - 2);
        return Ground[k] + (Ground[k + 1] - Ground[k]) * (x - k);
    }

    /// The rails' top under a place on the road over the tracks: each track's own where it's crossed (risen with its grade), evenly
    /// between those side by side.
    private double OverTracks(double s, double left)
    {
        var p = Point(s, left);
        var (first, last) = (Tracks[0], Tracks[^1]);
        if (s <= first.S)
            return first.TopAt(p);
        for (var k = 1; k < Tracks.Length; k++)
            if (s <= Tracks[k].S)
            {
                var (a, b) = (Tracks[k - 1], Tracks[k]);
                return a.TopAt(p) + (b.TopAt(p) - a.TopAt(p)) * (s - a.S) / Math.Max(b.S - a.S, 1e-6);
            }

        return last.TopAt(p);
    }

    /// The road's height at a place on it (before its crossfall): over the tracks their rails'; either side eased from there to the
    /// ground over its ramp; past that the ground's.
    public double HeightAt(double s, double left)
    {
        if (s < PlateauFrom)
        {
            var edge = OverTracks(PlateauFrom, left);
            return edge + (GroundAt(s) - edge) * Crossings.Ease((PlateauFrom - s) / Math.Max(RampFrom, 1e-6));
        }

        if (s > PlateauTo)
        {
            var edge = OverTracks(PlateauTo, left);
            return edge + (GroundAt(s) - edge) * Crossings.Ease((s - PlateauTo) / Math.Max(RampTo, 1e-6));
        }

        return OverTracks(s, left);
    }

    /// How much its surface falls from its middle to its edges so far along it (a share of the way across: none over the tracks,
    /// Crossings.Crossfall once well clear of them).
    public double CrossfallAt(double s)
    {
        var clear = Math.Max(PlateauFrom - s, s - PlateauTo);
        return Crossings.Crossfall * Math.Clamp(clear / Crossings.CrownIn, 0.0, 1.0);
    }

    /// Its surface's height at a place on it: so far along, so far left of its middle.
    public double SurfaceAt(double s, double left) => HeightAt(s, left) - CrossfallAt(s) * Math.Abs(left);

    /// How far the road reaches past each track's middle along it, either side (the panels' half width across the track, over the
    /// crossing's angle with it).
    public double ReachOver(CrossingTrack track) => Crossings.PanelReach / Crossings.Sine(Way, track.Way);
}

/// Grade crossings: a road over the track, the track's own panels where it crosses, and what warns of it (Crossings.Warnings). Laid
/// out from the track there (Lay); drawn by CrossingMeshes; the ground shaped under its road with the trackbed (Trackbed.Road).
public static class Crossings
{
    /// The panels' surfaces (Concrete and Timber the Crossing textures' variants; Asphalt, the road laid on over the track) and what
    /// warns of it: masts with flashers and gates (crossing), with flashers only, or with gates and a cantilever over the road behind
    /// them (Safetran's).
    public static readonly string[] Surfaces = ["Concrete", "Timber", "Asphalt"];
    public static readonly string[] Warnings = ["Gates", "Flashers", "Cantilever"];

    /// How far a road runs on past the tracks each side unless told (100 ft), and the most and least.
    public const double DefaultApproach = 30.48, MinApproach = 10.0, MaxApproach = 80.0;

    /// The rails' top over the formation (the track's: TrackMesh's ballast, tie, plate and rail).
    public const double RailTop = 0.6847;

    /// How far the panels reach either side of a track's middle across it (an outer panel past each rail).
    public const double PanelReach = 1.75;

    /// How far a road's surface falls to its edges once clear of the tracks (a share of the way across), and over how far it comes in.
    public const double Crossfall = 0.02, CrownIn = 8.0;

    /// How thick the road is over the ground shaped under it, and how far past its edges that ground's flat (its shoulders, where the
    /// masts stand).
    public const double Pavement = 0.05, Shoulder = 1.6;

    /// How far along its road a crossing looks for track either way, how near its place the nearest has to be, and how far apart two
    /// tracks side by side may be to be crossed as one.
    private const double Search = 40.0, Nearest = 4.0, SideBySide = 7.0;

    /// The least sine of the angle a road crosses a track at that's laid out as it is (a sharper crossing's taken as this).
    private const double LeastSine = 0.35;

    /// A road's width from its OpenStreetMap kind (the Tiles window's: highways, major roads, collectors, local streets, service
    /// roads), metres.
    public static double WidthOf(int kind) => kind switch { 0 => 14.6, 1 => 13.4, 2 => 8.6, 3 => 7.3, _ => 5.2 };

    /// The lanes a road of a width has (two, or four on a wide one).
    public static int LanesOf(double width) => width >= 12.0 ? 4 : 2;

    /// Smootherstep: level at both ends.
    public static double Ease(double u)
    {
        u = Math.Clamp(u, 0.0, 1.0);
        return u * u * u * (u * (u * 6.0 - 15.0) + 10.0);
    }

    /// The sine of the angle between two ways (no less than LeastSine).
    public static double Sine((double X, double Z) a, (double X, double Z) b) => Math.Max(Math.Abs(a.X * b.Z - a.Z * b.X), LeastSine);

    /// A crossing laid out from the track there (segmentsNear: the segments within so far of a place; profileOf: a segment's grade;
    /// groundAt: the ground's height at a place, the route's metres). Null where there's no track at its place.
    public static CrossingLayout? Lay(RouteObject crossing, Func<(double X, double Z), double, List<TrackSegment>> segmentsNear,
        Func<TrackSegment, SegmentProfile> profileOf, Func<double, double, double> groundAt)
    {
        var way = TrackNetwork.WayOf(crossing.Heading);
        var at = (crossing.X, crossing.Z);
        (double X, double Z) Along(double s) => (at.X + way.X * s, at.Z + way.Z * s);

        // (Where the road's line crosses each segment near: walked along in short steps, a crossing where it changes sides of the
        // segment, found exactly between; one crossing at a node shared by two segments kept once.)
        var hits = new List<CrossingTrack>();
        foreach (var segment in segmentsNear(at, Search + 5.0))
        {
            var part = segment.Part;
            double Side((double X, double Z) p, out double distance)
            {
                var t = part.NearestShare(p);
                var foot = part.At(t);
                distance = Math.Sqrt((p.X - foot.X) * (p.X - foot.X) + (p.Z - foot.Z) * (p.Z - foot.Z));
                var left = JunctionGeometry.LeftOf(part.DirectionAt(t));
                return (p.X - foot.X) * left.X + (p.Z - foot.Z) * left.Z;
            }

            double? last = null;
            for (var s = -Search; s <= Search; s += 0.5)
            {
                var side = Side(Along(s), out var distance);
                if (distance > 3.0)
                {
                    last = null;
                    continue;
                }

                if (last is { } before && Math.Sign(before) != Math.Sign(side) && side != 0.0)
                {
                    var (lo, hi) = (s - 0.5, s);
                    for (var k = 0; k < 24; k++)
                    {
                        var mid = (lo + hi) * 0.5;
                        if (Math.Sign(Side(Along(mid), out _)) == Math.Sign(before))
                            lo = mid;
                        else
                            hi = mid;
                    }

                    var found = (lo + hi) * 0.5;
                    var p = Along(found);
                    Side(p, out var off);
                    if (off < 0.2 && !hits.Any(h => Math.Abs(h.S - found) < 0.3))
                    {
                        var t = part.NearestShare(p);
                        var profile = profileOf(segment);
                        var dt = Math.Min(0.5 / Math.Max(part.Length, 1e-6), 0.5);
                        var (t0, t1) = (Math.Max(t - dt, 0.0), Math.Min(t + dt, 1.0));
                        var grade = (profile.HeightAt(t1) - profile.HeightAt(t0)) / Math.Max((t1 - t0) * part.Length, 1e-6);
                        hits.Add(new CrossingTrack(found, profile.HeightAt(t) + RailTop, part.DirectionAt(t), part.At(t), grade));
                    }
                }

                last = side;
            }
        }

        if (hits.Count == 0)
            return null;
        hits.Sort((a, b) => a.S.CompareTo(b.S));
        var middle = hits.Select((h, k) => (h, k)).MinBy(x => Math.Abs(x.h.S)).k;
        if (Math.Abs(hits[middle].S) > Nearest)
            return null;
        var (from, to) = (middle, middle);
        while (from > 0 && hits[from].S - hits[from - 1].S <= SideBySide)
            from--;
        while (to < hits.Count - 1 && hits[to + 1].S - hits[to].S <= SideBySide)
            to++;
        var tracks = hits.GetRange(from, to - from + 1).ToArray();

        var (first, lastTrack) = (tracks[0], tracks[^1]);
        var plateauFrom = first.S - PanelReach / Sine(way, first.Way) - 0.3;
        var plateauTo = lastTrack.S + PanelReach / Sine(way, lastTrack.Way) + 0.3;
        var approach = Math.Clamp(crossing.Approach > 0.0 ? crossing.Approach : DefaultApproach, MinApproach, MaxApproach);
        var (start, end) = (plateauFrom - approach, plateauTo + approach);

        // (The ground along the road: across it (its middle and its edges, averaged) every GroundStep metres, then smoothed along it, so
        // the road lies on the ground without following every bump.)
        var left = JunctionGeometry.LeftOf(way);
        var half = crossing.Width * 0.5;
        var count = Math.Max(2, (int)Math.Ceiling((end - start) / GroundStep) + 1);
        var raw = new double[count];
        for (var k = 0; k < count; k++)
        {
            var p = Along(start + k * GroundStep);
            raw[k] = (groundAt(p.X, p.Z) + groundAt(p.X + left.X * half, p.Z + left.Z * half) + groundAt(p.X - left.X * half, p.Z - left.Z * half)) / 3.0;
        }

        var ground = new float[count];
        for (var k = 0; k < count; k++)
        {
            var (sum, n) = (0.0, 0);
            for (var j = Math.Max(0, k - GroundSmooth); j <= Math.Min(count - 1, k + GroundSmooth); j++)
                (sum, n) = (sum + raw[j], n + 1);
            ground[k] = (float)(sum / n);
        }

        // (Each ramp only as long as it needs to be to climb from the ground to the rails at RampGrade, and no shorter than LeastRamp.)
        double Ground(double s) => ground[Math.Clamp((int)Math.Round((s - start) / GroundStep), 0, count - 1)];
        var rampFrom = Math.Clamp(Math.Abs(first.Y - Ground(plateauFrom)) / RampGrade, LeastRamp, approach);
        var rampTo = Math.Clamp(Math.Abs(lastTrack.Y - Ground(plateauTo)) / RampGrade, LeastRamp, approach);
        return new CrossingLayout(crossing, at, way, tracks, plateauFrom, plateauTo, start, end, rampFrom, rampTo, ground);
    }

    /// How often the ground's read along a road (metres), and over how many readings either side it's smoothed.
    public const double GroundStep = 1.0;
    private const int GroundSmooth = 4;

    /// A ramp's steepest (its middle's, eased: about twice its average) average grade up to the rails, and the shortest one.
    private const double RampGrade = 0.05, LeastRamp = 6.0;

    /// A crossing's road as the trackbed shapes the ground under it (Trackbed.Road): the ground Pavement under its surface, as wide
    /// as it and its shoulders, the pavement easing to nothing over its last few metres so it meets the ground where it ends.
    public static Trackbed.Road RoadBed(CrossingLayout layout)
    {
        const double Step = 0.5;
        var length = layout.To - layout.From;
        var count = Math.Max(2, (int)Math.Ceiling(length / Step) + 1);
        var heights = new float[count];
        for (var k = 0; k < count; k++)
        {
            var s = layout.From + length * k / (count - 1);
            var fade = Math.Clamp(Math.Min(s - layout.From, layout.To - s) / 4.0, 0.0, 1.0);
            heights[k] = (float)(layout.HeightAt(s, 0.0) - Pavement * fade);
        }

        return new Trackbed.Road(TrackPart.Straight(layout.Point(layout.From, 0.0), layout.Point(layout.To, 0.0)), heights,
            layout.HalfWidth + Shoulder);
    }
}
