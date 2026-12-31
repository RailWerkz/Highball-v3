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
/// eases from them down (or up) to the ground over a ramp the whole way to its end (RampFrom, RampTo), there meeting the ground (Ground:
/// the ground along its middle, smoothed, every Crossings.GroundStep metres from From), shedding water to its edges.
/// It's laid from RoadFrom to RoadTo: From to To, or, an island, only over the tracks; or short of either where another crossing's
/// road runs on along it (Crossings.MeetOne), the two meeting halfway between their tracks.
public sealed record CrossingLayout(RouteObject Crossing, (double X, double Z) At, (double X, double Z) Way, CrossingTrack[] Tracks,
    double PlateauFrom, double PlateauTo, double From, double To, double RampFrom, double RampTo, float[] Ground, double RoadFrom, double RoadTo)
{
    /// Whether it's only its surface over the tracks (no road either side).
    public bool Island => Crossing.Island;

    /// The way to the road's left.
    public (double X, double Z) Left => JunctionGeometry.LeftOf(Way);

    public double HalfWidth => Crossing.Width * 0.5;

    /// A place on the road: so far along it, so far to its left of its middle.
    public (double X, double Z) Point(double s, double left) =>
        (At.X + Way.X * s + Left.X * left, At.Z + Way.Z * s + Left.Z * left);

    /// The ground a crossing's house stands on (Crossings.HouseGroundOf; laid with one only).
    public double HouseGround { get; init; }

    /// The ground along the road's middle so far along it (smoothed).
    public double GroundAt(double s)
    {
        var x = Math.Clamp((s - From) / Crossings.GroundStep, 0.0, Ground.Length - 1.0);
        var k = Math.Min((int)x, Ground.Length - 2);
        return Ground[k] + (Ground[k + 1] - Ground[k]) * (x - k);
    }

    /// Where a mast or cantilever stands (Crossings.DeviceOf): so far along the road, so far left of its middle; the traffic it's for
    /// (going the way the road runs, or coming back: +1 or -1) and the side it's on (+1 its left). Of itself on the traffic's right (its
    /// left, swapped), MastOff off the road's edge, as far back from the nearest track as a gate needs, where that track's crossed at
    /// its own offset (a slanting track's nearer one edge than the other, so a wider road moves it along as well as out); a cantilever
    /// CantileverBehind further back. Then moved as the crossing's Moves say.
    /// Its house (Crossings.HouseDevice) stands beside the first mast's quadrant, HouseOut further off the road and HouseBack further
    /// from the tracks, its foot the ground's (HouseFootAt).
    public (double S, double Left, double Going, double Side) DeviceAt(int device)
    {
        var house = device == Crossings.HouseDevice;
        var going = device >= 2 && !house ? -1.0 : 1.0;
        var near = going > 0.0 ? Tracks[0] : Tracks[^1];
        var side = going * (Crossing.Swap ? 1.0 : -1.0);
        var left = side * (HalfWidth + Crossings.MastOff + (house ? Crossings.HouseOut : 0.0));
        var s = TrackAt(near, left) - going * Math.Max(Crossings.MastFromRail / Crossings.Sine(Way, near.Way), ReachOver(near) + 1.0);
        if (device % 2 == 1)
            s -= going * Crossings.CantileverBehind;
        if (house)
            s -= going * Crossings.HouseBack;
        var moves = Crossing.Moves;
        if (moves.Length >= device * 2 + 2)
            (s, left) = (s + moves[device * 2], left + moves[device * 2 + 1]);
        return (s, left, going, side);
    }

    /// The height a mast or cantilever stands at so far along the road and left of its middle: the road's edge there on its side (less
    /// its pavement: its shoulder); by an island, past it, the ground's (its foundation sunk into it).
    public double FootAt(double s, double left) =>
        Island && (s < RoadFrom || s > RoadTo) ? GroundAt(s) : SurfaceAt(s, Math.Sign(left) * HalfWidth) - Crossings.Pavement;

    /// How far along the road a track's crossed so far left of the road's middle: where it's crossed at the middle (S), moved along
    /// as far as the angle they cross at takes it (a track crossing at a slant is crossed further along at one edge than the other).
    public double TrackAt(CrossingTrack track, double left) => track.S + left * Crossings.Skew(Way, Left, track.Way);

    /// Where the road's level with the rails from and to, so far left of its middle (the first track's panels to the last's, and a
    /// little), and the most of that across its width (its edges').
    public double PlateauFromAt(double left) => TrackAt(Tracks[0], left) - ReachOver(Tracks[0]) - 0.3;
    public double PlateauToAt(double left) => TrackAt(Tracks[^1], left) + ReachOver(Tracks[^1]) + 0.3;
    public double PlateauOuterFrom => Math.Min(PlateauFromAt(HalfWidth), PlateauFromAt(-HalfWidth));
    public double PlateauOuterTo => Math.Max(PlateauToAt(HalfWidth), PlateauToAt(-HalfWidth));

    /// The rails' top under a place on the road over the tracks: each track's own across its panels (risen with its grade), eased
    /// from one to the next only between their panels (or, where the panels of two side by side meet, evenly from one's middle to the
    /// other's), so the road never rises through a track's panels to the height of the next; each track where it's crossed at that
    /// offset across the road.
    private double OverTracks(double s, double left)
    {
        var p = Point(s, left);
        var (first, last) = (Tracks[0], Tracks[^1]);
        if (s <= TrackAt(first, left))
            return first.TopAt(p);
        for (var k = 1; k < Tracks.Length; k++)
        {
            var (a, b) = (Tracks[k - 1], Tracks[k]);
            var (sa, sb) = (TrackAt(a, left), TrackAt(b, left));
            if (s <= sb)
            {
                var (from, to) = (sa + ReachOver(a) + 0.3, sb - ReachOver(b) - 0.3);
                var u = to > from ? Crossings.Ease((s - from) / (to - from)) : (s - sa) / Math.Max(sb - sa, 1e-6);
                return a.TopAt(p) + (b.TopAt(p) - a.TopAt(p)) * Math.Clamp(u, 0.0, 1.0);
            }
        }

        return last.TopAt(p);
    }

    /// The road's height at a place on it (before its crossfall): over the tracks their rails'; either side eased from there to the
    /// ground over its ramp; past that the ground's. Each from where the tracks are at that offset across it.
    public double HeightAt(double s, double left)
    {
        var (from, to) = (PlateauFromAt(left), PlateauToAt(left));
        if (s < from)
        {
            var edge = OverTracks(from, left);
            return edge + (GroundAt(s) - edge) * Crossings.Ease((from - s) / Math.Max(RampFrom, 1e-6));
        }

        if (s > to)
        {
            var edge = OverTracks(to, left);
            return edge + (GroundAt(s) - edge) * Crossings.Ease((s - to) / Math.Max(RampTo, 1e-6));
        }

        return OverTracks(s, left);
    }

    /// How much its surface falls from its middle to its edges at a place on it (a share of the way across: none over the tracks,
    /// Crossings.Crossfall once well clear of them).
    public double CrossfallAt(double s, double left)
    {
        var clear = Math.Max(PlateauFromAt(left) - s, s - PlateauToAt(left));
        return Crossings.Crossfall * Math.Clamp(clear / Crossings.CrownIn, 0.0, 1.0);
    }

    /// Its surface's height at a place on it: so far along, so far left of its middle.
    public double SurfaceAt(double s, double left) => HeightAt(s, left) - CrossfallAt(s, left) * Math.Abs(left);

    /// How far under the rails' top the road lies at a place on it: BelowRails over the tracks (so their heads and the panels show
    /// over it), eased back to nothing over a metre past them.
    public double UnderRails(double s, double left, double belowRails) =>
        belowRails * Math.Clamp(1.0 - Math.Max(PlateauFromAt(left) - s, s - PlateauToAt(left)), 0.0, 1.0);

    /// How far the road reaches past each track's middle along it, either side (the panels' half width across the track, over the
    /// crossing's angle with it).
    public double ReachOver(CrossingTrack track) => Crossings.PanelReach / Crossings.Sine(Way, track.Way);
}

/// Grade crossings: a road over the track, the track's own panels where it crosses, and what warns of it (its masts, a cantilever).
/// Laid out from the track there (Lay); drawn by CrossingMeshes; the ground shaped under its road with the trackbed (Trackbed.Road).
public static class Crossings
{
    /// The panels' surfaces: Concrete and Timber the Crossing textures' variants, whole across each track; Strips, timber only along
    /// each side of each rail, the road between; Asphalt, the road laid on over the track.
    public static readonly string[] Surfaces = ["Concrete", "Timber", "Strips", "Asphalt"];

    /// A track's panels at a crossing (its number along the road, from where the road starts): its own where it's set, else the crossing's.
    public static string PadOf(RouteObject crossing, int track) =>
        track < crossing.Pads.Length && Array.IndexOf(Surfaces, crossing.Pads[track]) >= 0 ? crossing.Pads[track] : crossing.Surface;

    /// What a road's made of: asphalt (the first, where none's given), concrete, gravel, dirt; each its material library use, Road.{Name}.
    public static readonly (string Name, string Use)[] Roads = [("Asphalt", "Road.Asphalt"), ("Concrete", "Road.Concrete"), ("Gravel", "Road.Gravel"), ("Dirt", "Road.Dirt")];

    /// Whether a surface isn't paved (so isn't painted).
    public static bool Unpaved(string surface) => surface is "Dirt" or "Gravel";

    /// Whether a surface is asphalt (Roads' own, or any of the library's): its edges break up where there's no curb (RoadLips).
    public static bool IsAsphalt(string surface) => surface is not ("Concrete" or Levelled) && !Unpaved(surface);

    /// What a building's surface is where its model has its own ground there: the land levelled under it as under any, nothing drawn.
    public const string Levelled = "Levelled";

    /// An asphalt of the library's own chosen for a road (the surface "Asphalt {Name}", Name one of the library's Asphalt materials): what
    /// its surface begins with.
    private const string AsphaltOf = "Asphalt ";

    /// Every surface a road (or a surface, or a crossing's road) can be given, as it's chosen and saved: Roads' first (asphalt, its use's
    /// own), then each asphalt in the library that isn't just that (AsphaltOf its name), then the rest of Roads.
    public static string[] RoadSurfaces => _roadSurfaces ??=
    [
        Roads[0].Name,
        .. MaterialLibrary.Materials.Where(m => m.Kind == "Asphalt" && MaterialLibrary.Uses.TryGetValue(Roads[0].Use, out var use) && !(use.Materials.Length == 1 && use.Materials[0] == m.Name))
            .Select(m => AsphaltOf + m.Name),
        .. Roads.Skip(1).Select(r => r.Name),
    ];

    private static string[]? _roadSurfaces;

    /// A road surface's material code (track.frag's Road, its look: one of the library's asphalts where it's chosen, else asphalt's
    /// where it's none of Roads).
    public static float RoadCode(string road) =>
        MaterialLibrary.Code(6, road.StartsWith(AsphaltOf, StringComparison.Ordinal) ? MaterialLibrary.LookOf(road[AsphaltOf.Length..], Roads[0].Use)
            : MaterialLibrary.Look(Array.Find(Roads, r => r.Name == road) is { Use: { } u } ? u : Roads[0].Use));

    /// How far apart a concrete road's joints are sawn across it (15 ft: track.frag's SlabLong, kept the same).
    public const double SlabLong = 4.572;

    /// What's added to a road's number for its concrete to have joints (track.frag's Road): every SlabLong along it, and along it so far
    /// apart across it (metres), from where its texture's 0 across; none for any other surface.
    public static float Joints(string surface, double apart) => surface == "Concrete" ? MathF.Round((float)(apart * 100.0)) : 0f;

    /// What's added to a road's number for how it's laid: concrete's joints (Joints); asphalt's wear (track.frag's: a thousand for each step
    /// of it, RoadSection.Wear) and its lanes' width (hundredths of a metre; 0: a surface with none), for its seams and patches.
    public static float Laid(string surface, double lane, int wear) =>
        IsAsphalt(surface) ? wear * 1000f + MathF.Round((float)(Math.Min(lane, 9.9) * 100.0)) : lane > 0.0 ? Joints(surface, lane) : 0f;

    /// Whether a road of a preset in a surface shows its condition: asphalt does; concrete by its paint, where it has any lines.
    public static bool ShowsWear(RoadType type, string surface) =>
        IsAsphalt(surface) || surface == "Concrete" && RoadSection.Of(type) is var section && (section.EdgeLines || section.LanesEach > 1 || section.Centre != CentreLine.None);

    /// How worn a crossing's road is (RoadSection.Wear): as set, else its preset's.
    public static int WearOf(RouteObject crossing) => crossing.Condition != RoadCondition.Usual ? (int)crossing.Condition : RoadSection.Of(crossing.Preset).Wear;

    /// An asphalt road's material at a place so far in from its pavement's edge (metres), for the cracks and dirt along it: how near, taken
    /// off its code (track.vert's vToe; nothing past EdgeReach, track.frag's). Any other material as it is.
    public static float2 ByEdge(float2 material, double edge) =>
        material.Y >= 1000f ? new(material.X - 0.45f * (1f - (float)Math.Clamp(edge / EdgeReach, 0.0, 1.0)), material.Y) : material;
    private const double EdgeReach = 12.0;

    /// A piece of road's number (0 to 1) by its id, so no two show the same stretch of their surface.
    public static float RoadSeed(int id) => (float)(id * 0.6180339887 % 1.0);

    /// Which way a set of flashers faces (a mast's; a cantilever's on its pole, or on its arm): none there; the traffic coming; both
    /// ways (a second set back to back); away from it (a one-way road's far side). Each as saved, and as the window names it.
    public static readonly (string Kind, string Name)[] FacingKinds = [("None", "None"), ("Facing", "Traffic"), ("Both", "Both"), ("Away", "Away")];

    /// Whether a crossing has masts: any of their parts.
    public static bool HasMasts(RouteObject crossing) => crossing.MastCrossbuck || crossing.MastGate || crossing.Flashers is "Facing" or "Both" or "Away";

    /// How far a road runs on past the tracks each side unless told (100 ft), and the most and least.
    public const double DefaultApproach = 30.48, MinApproach = 10.0, MaxApproach = 80.0;

    /// The rails' top over the formation (the track's: TrackMesh's ballast, tie, plate and rail).
    public const double RailTop = 0.6847;

    /// How far the panels reach either side of a track's middle across it (an outer panel past each rail).
    public const double PanelReach = 1.75;

    /// How far off the road's edge a mast stands, how far from the nearest rail's middle at least (12 ft), and how far behind it (from
    /// the tracks) a cantilever stands.
    public const double MastOff = 1.0, MastFromRail = 3.66, CantileverBehind = 2.5;

    /// How much further off the road's edge than a mast a crossing's house stands of itself (its middle), and how much further back
    /// from the tracks.
    public const double HouseOut = 3.0, HouseBack = 1.5;

    /// A crossing's house as the window names it and as it's saved (RouteObject.House: its model in Content/Meshes/Signals).
    public static readonly (string Model, string Name)[] HouseKinds = [("", "None"), ("house_case", "Case"), ("house_6x8", "6x8")];

    /// A crossing's masts and cantilevers, each its number (its two numbers in RouteObject.Moves at twice it): the mast and the
    /// cantilever for traffic going the way its road runs, then those for traffic coming back; then its house (HouseDevice). Moves
    /// saved before it had a house have none for it: not moved.
    public const int Devices = 5, HouseDevice = 4;
    public static int DeviceOf(bool comingBack, bool cantilever) => (comingBack ? 2 : 0) + (cantilever ? 1 : 0);

    /// A crossing's moves with one device's set (the rest kept).
    public static double[] Moved(double[] moves, int device, double along, double left)
    {
        var next = new double[Devices * 2];
        Array.Copy(moves, next, Math.Min(moves.Length, next.Length));
        (next[device * 2], next[device * 2 + 1]) = (along, left);
        return next;
    }

    /// How far a road's surface falls to its edges once clear of the tracks (a share of the way across), and over how far it comes in.
    public const double Crossfall = 0.02, CrownIn = 8.0;

    /// How thick the road is over the ground shaped under it, and how far past its edges that ground's flat (its shoulders, where the
    /// masts stand).
    public const double Pavement = 0.08, Shoulder = 1.6;

    /// How far along its road a crossing looks for track either way, how near its place the nearest has to be, and how far apart two
    /// tracks side by side may be to be crossed as one.
    private const double Search = 40.0, Nearest = 4.0, SideBySide = 15.0;

    /// The least sine of the angle a road crosses a track at that's laid out as it is (a sharper crossing's taken as this).
    private const double LeastSine = 0.35;

    /// Smootherstep: level at both ends.
    public static double Ease(double u)
    {
        u = Math.Clamp(u, 0.0, 1.0);
        return u * u * u * (u * (u * 6.0 - 15.0) + 10.0);
    }

    /// The sine of the angle between two ways (no less than LeastSine).
    public static double Sine((double X, double Z) a, (double X, double Z) b) => Math.Max(Math.Abs(a.X * b.Z - a.Z * b.X), LeastSine);

    /// How far along a road (its way, its left) a track (its way) is crossed for each metre left of the road's middle: nothing where
    /// they cross square, more the sharper they cross (as sharp as LeastSine at most).
    public static double Skew((double X, double Z) way, (double X, double Z) left, (double X, double Z) track)
    {
        var across = JunctionGeometry.LeftOf(track);
        var along = way.X * across.X + way.Z * across.Z;
        if (Math.Abs(along) < LeastSine)
            along = along < 0.0 ? -LeastSine : LeastSine;
        return -(left.X * across.X + left.Z * across.Z) / along;
    }

    /// What a crossing's laid out from (Lay), as one number: the crossing as it's set, and each segment near enough to be read, by what
    /// its grade's made from (stampOf: TrackNetwork.ProfileStamp). Laid out again only when this changes.
    public static int Inputs(RouteObject crossing, Func<(double X, double Z), double, List<TrackSegment>> segmentsNear, Func<TrackSegment, int> stampOf)
    {
        var inputs = new HashCode();
        inputs.Add(crossing);
        foreach (var segment in segmentsNear((crossing.X, crossing.Z), Search + 5.0))
            inputs.Add(stampOf(segment));
        return inputs.ToHashCode();
    }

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
        var left = JunctionGeometry.LeftOf(way);
        var half = crossing.Width * 0.5;
        // (An island's as long as its panels reach at both its edges, a slanting track's further along at one than the other.)
        var (skewFirst, skewLast) = (Math.Abs(Skew(way, left, first.Way)) * half, Math.Abs(Skew(way, left, lastTrack.Way)) * half);
        var (roadFrom, roadTo) = crossing.Island ? (plateauFrom - skewFirst, plateauTo + skewLast) : (start, end);

        // (The ground along the road: across it (its middle and its edges, averaged) every GroundStep metres, then smoothed along it, so
        // the road lies on the ground without following every bump.)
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

        // (Each ramp the whole way from the road's end to the tracks, easing up (or down) to the rails over all of it: as gentle as the
        // road's length allows.)
        var laid = new CrossingLayout(crossing, at, way, tracks, plateauFrom, plateauTo, start, end, approach, approach, ground, roadFrom, roadTo);
        return crossing.House.Length > 0 ? laid with { HouseGround = HouseGroundOf(laid, groundAt) } : laid;
    }

    /// The ground a crossing's house stands on: the lowest under its footprint (HouseReach either way of its middle, along the road and
    /// across it), so it never stands in the air; its foundation reaches down under the rest.
    private static double HouseGroundOf(CrossingLayout layout, Func<double, double, double> groundAt)
    {
        var (s, left, _, _) = layout.DeviceAt(HouseDevice);
        var lowest = double.MaxValue;
        foreach (var (ds, dl) in (ReadOnlySpan<(double, double)>)[(0.0, 0.0), (-HouseReach, -HouseReach), (-HouseReach, HouseReach), (HouseReach, -HouseReach), (HouseReach, HouseReach)])
        {
            var (x, z) = layout.Point(s + ds, left + dl);
            lowest = Math.Min(lowest, groundAt(x, z));
        }

        return lowest;
    }

    /// How far either way of its middle a crossing's house is stood on the ground (HouseGroundOf), metres.
    private const double HouseReach = 1.2;

    /// A crossing as laid (a) with its road stopped where another's runs on along it (roads in line, side by side across no more than
    /// their widths, their tracks apart, near enough that their roads overlap; of those given: those near it), the two meeting halfway
    /// between their tracks; or none, where it's over the same tracks as an older one (a lower id): the older one's drawn. The same
    /// layout back where nothing meets it.
    public static CrossingLayout? MeetOne(CrossingLayout a, IEnumerable<CrossingLayout> layouts)
    {
        const double Near = 2.0 * MaxApproach + 60.0;
        var (from, to) = (a.RoadFrom, a.RoadTo);
        var again = false;
        foreach (var b in layouts)
        {
            if (ReferenceEquals(a, b) || Math.Abs(a.Way.X * b.Way.Z - a.Way.Z * b.Way.X) > InLine)
                continue;
            var (dx, dz) = (b.At.X - a.At.X, b.At.Z - a.At.Z);
            if (dx * dx + dz * dz > Near * Near || Math.Abs(dx * a.Left.X + dz * a.Left.Z) > a.HalfWidth + b.HalfWidth)
                continue;

            // (b's tracks, and its road's ends, along a's road.)
            double Along(double s) => (b.At.X + b.Way.X * s - a.At.X) * a.Way.X + (b.At.Z + b.Way.Z * s - a.At.Z) * a.Way.Z;
            var (lo, hi) = (Math.Min(Along(b.PlateauOuterFrom), Along(b.PlateauOuterTo)), Math.Max(Along(b.PlateauOuterFrom), Along(b.PlateauOuterTo)));
            var (roadLo, roadHi) = (Math.Min(Along(b.RoadFrom), Along(b.RoadTo)), Math.Max(Along(b.RoadFrom), Along(b.RoadTo)));
            if (lo > a.PlateauOuterTo && roadLo < a.RoadTo)
                to = Math.Min(to, (a.PlateauOuterTo + lo) * 0.5);
            else if (hi < a.PlateauOuterFrom && roadHi > a.RoadFrom)
                from = Math.Max(from, (hi + a.PlateauOuterFrom) * 0.5);
            else if (lo <= a.PlateauOuterTo && hi >= a.PlateauOuterFrom && b.Crossing.Id < a.Crossing.Id)
                again = true;
        }

        if (again)
            return null;
        return from == a.RoadFrom && to == a.RoadTo ? a : a with { RoadFrom = from, RoadTo = to };
    }

    /// The most two roads' ways may differ (the sine of the angle between them) to be taken as in line.
    private const double InLine = 0.17;

    /// How often the ground's read along a road (metres), and over how many readings either side it's smoothed.
    public const double GroundStep = 1.0;
    private const int GroundSmooth = 4;


    /// A crossing's road as the trackbed shapes the ground under it (Trackbed.Road): the ground Pavement under its surface's lower edge
    /// (its crown falling to its edges, so the ground's never above them), as wide as it and its shoulders, from RoadFrom to RoadTo;
    /// where it ends on the ground (its own end, with no road laid on from it: joinedFrom, joinedTo), the pavement easing to nothing over
    /// its last few metres so it meets the ground there.
    public static Trackbed.Road RoadBed(CrossingLayout layout, bool joinedFrom, bool joinedTo)
    {
        const double Step = 0.5;
        var (from, to) = (layout.RoadFrom, layout.RoadTo);
        var length = to - from;
        var count = Math.Max(2, (int)Math.Ceiling(length / Step) + 1);
        var heights = new float[count];
        for (var k = 0; k < count; k++)
        {
            var s = from + length * k / (count - 1);
            var fade = Math.Clamp(Math.Min(from == layout.From && !joinedFrom ? s - from : 4.0, to == layout.To && !joinedTo ? to - s : 4.0) / 4.0, 0.0, 1.0);
            var edge = Math.Min(layout.SurfaceAt(s, layout.HalfWidth), layout.SurfaceAt(s, -layout.HalfWidth));
            heights[k] = (float)(edge - Pavement * fade);
        }

        return new Trackbed.Road(TrackPart.Straight(layout.Point(from, 0.0), layout.Point(to, 0.0)), heights, layout.HalfWidth + Shoulder);
    }
}
