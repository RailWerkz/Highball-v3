namespace Highball.World;

/// Where the ground's shaped to carry the track, a sample a metre: how far it is from the nearest track's centreline (Distance), and the
/// height of the track's formation there (Level: the height of the segment's nodes, evenly between them), if it's within Trackbed.Reach
/// of any (On).
[System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, Pack = 1)]
public struct TrackbedSample
{
    public float Level, Distance;
    public byte On;
}

/// The ground under the track: a formation (a flat top as wide as a single track's roadbed, 24 ft, each side of every track; between
/// tracks side by side it runs on across) at the height of the track's nodes, its sides sloping down to the ground below it on a fill
/// (1 in 2) or up to the ground above it in a cut (1 in 1.5) until they meet it, as far as Reach. Worked out from the track, a tile at
/// a time (Build: from the segments near it), kept with the tile's edits (TileEdits.Trackbed), and laid over the ground last (Apply),
/// against whatever ground's there as it's read, so the slopes always meet it. What lies on it: GroundMix.Beside. A grade
/// crossing's road shapes it too (Road), as a formation of its own width: On 1 where a track's shaped it, 2 a road; 3 under a bridge,
/// where it's never filled, only dug down clear of the bridge (Level); 4 at a bridge's end, where the fill it runs out from falls
/// steeply away into the span, and nothing's dug; 5 over a tunnel (and behind a box tunnel's wing walls), where the ground's kept between
/// two heights: built up to no lower than Level (over a tunnel, its lining covered; behind a wing wall, to its top), cut down no higher
/// than Distance (there, not a distance: the headwall's or the wing wall's top, rising from it into the hill), and else left whole;
/// 6 at a tunnel's mouth, in its bore's width either side of its portal, where there's no ground (TerrainSource.IsHole): the cut runs up
/// to the hill there, and the portal's headwall and lining stand over where they'd meet;
/// 8 under a curbed road and beside it (Kerb): shaped as a road (2), but nothing laid on it, and, where it's flat, Distance not a distance but
/// where across the road's edge it is, for its grass (Kerb.Across);
/// 7 by track climbing back from paved track (TrackNetwork.PavedReach), lower than the ground it's in: the ground filled in round its
/// ballast, near its top.
public static class Trackbed
{
    /// How far either side of a track's centreline its formation's flat (metres).
    public const double Formation = 3.66;

    /// How far under a bridge's track the ground's kept clear for its deck and girders; how far under it other track has to be to be
    /// passing beneath it, not beside it; how steeply the fill at a bridge's end falls into its span (a metre along), and how far (metres).
    private const double UnderBridge = 2.1, Beneath = 3.0, EndSlope = 3.0, EndReach = 2.5;

    /// How many times steeper a fill's sides are near a bridge's end (so they don't run down into a span that's aslant), how far from the
    /// end they're so, and how far they're eased over back to their own slope (metres).
    private const double EndSteeper = 12.0, EndNear = 20.0, EndEase = 20.0;

    /// How far either side of a track's middle a crossing's road leaves the ground to the track (its ties' half length and a little).
    public const double UnderTies = 1.4;

    /// How much a fill's side falls, and a cut's rises, a metre out.
    public const float FillSlope = 0.5f, CutSlope = 1f / 1.5f;

    /// By a curbed road: how far past a pavement's edge the ground's kept low, a curbed road's own and any other's running out through its
    /// sidewalk; and how far from the other's it's back up to the sidewalk's (RoadMeshes' ramps are over it).
    /// LowRound: how far round a corner's sidewalk it's as low as under it. NoseIn: how far into a median's round nose it's up, and NoseTurn how much further in from its edges a metre on.
    /// PastEnd: how far past its own end a curbed road's ground goes (and a little more the further out, so it closes round a bend).
    private const double PastEnd = 0.5, LowUnder = 0.075, LowBeside = 1.0, LowRound = 0.55, RampedBeside = 1.8, NoseIn = 0.5, NoseTurn = 0.3;

    /// How far from a track's centreline the ground's shaped at most (metres): a fill 20 m high, or a cut 27 m deep, meets the ground
    /// within it.
    public const double Reach = Formation + 40.0;

    /// A stretch of a piece a turnout lays its own track over (shares of the way along its part): its plain ties left out there, and
    /// its inner rail (the one to its right where Rail's positive, its left where it's negative; neither where it's nothing: only the
    /// ties, where a turnout's ties run on over it).
    public readonly record struct Clip(double From, double To, float Rail = 0f);

    /// A level a piece keeps to through a diamond (DiamondMesh), the tracks crossing there lying at one height: from one distance along
    /// it to another (metres from its start; either may be past its ends), easing back to its own grade over so far either side.
    public readonly record struct Level(double From, double To, double Y, double Ease);

    /// A segment's shape and its grade (TrackNetwork.ProfileOf): the formation's height along it. Where turnouts or diamonds lay their
    /// own track over it, the stretches clipped (Clips), its ballast let down where their beds are instead (Ballast: shares of the way
    /// along); where it's a turnout's reverse route, the straight route it keeps to the height of (Follows: a crossover's track two,
    /// one from each end); through a diamond, the level it keeps to (Levels); and the stretches a bridge carries it over (Bridged: shares
    /// of the way along), where the ground's left as it is.
    /// Its cant (TrackCant.Along), where it has any: inches at shares of the way along (plus: its right rail raised, as its part runs),
    /// evenly between (a spiral's ramps with its curvature, which is even along it; a curve's the same all along; a straight's runs off
    /// a curve's beyond it).
    /// The tunnels it runs through (Tunnels).
    /// What it's made of, where that's been set (Look: its segment's).
    /// Of what bridges carry, the stretches on decks laid by outline (Decked: ballast lies on them as on the ground); and whether it's
    /// only rails, no ballast or ties (RailsOnly: a building's own track, in its floor; and paved track, in its strip); or not even those
    /// (Railless: a drawbridge's or a turntable's, its model's own).
    /// What it's paved in (Paved: PavedStrip), what's beyond its ends where it is (Beyond), and, not paved, how far along the track paved
    /// track is from its ends (Near: TrackNetwork.NearPaved).
    /// Whether its rail's jointed (Jointed), and its ties concrete (Concrete: TrackMesh.Cast).
    /// Whether the track ends at its start and at its end (Ends: TrackNetwork.EndsAt), its rails closed and its bed finished there.
    public readonly record struct Piece(TrackPart Part, SegmentProfile Profile, Clip[]? Clips = null, (double From, double To)[]? Ballast = null,
        TurnoutFollow[]? Follows = null, Level[]? Levels = null, (double From, double To)[]? Bridged = null, (double T, double Inches)[]? Cant = null,
        Bore[]? Tunnels = null, TrackMaterials? Look = null, (double From, double To)[]? Decked = null, bool RailsOnly = false,
        Paving Paved = Paving.None, (PavedEnd From, PavedEnd To) Beyond = default, (double From, double To)? Near = null, bool Railless = false,
        (bool From, bool To) Ends = default, bool Jointed = false, bool Concrete = false)
    {
        /// How far it's rolled a share t of the way along (radians; plus: its right side up): its cant over the rails' centres.
        public double RollAt(double t) => Cant is { } cant
            ? Math.Asin(Math.Clamp(InchesAt(cant, Math.Clamp(t, 0.0, 1.0)) * TrackCant.MetresPerInch / TrackCant.RailCentres, -1.0, 1.0))
            : 0.0;

        /// Whether it's near enough paved track a share t of the way along to be climbing back from it.
        public bool NearPaved(double t) => Near is var (from, to) && Math.Min(from + t * Part.Length, to + (1.0 - t) * Part.Length) < TrackNetwork.PavedReach;

        private static double InchesAt((double T, double Inches)[] cant, double t)
        {
            for (var k = 1; k < cant.Length; k++)
                if (t <= cant[k].T || k == cant.Length - 1)
                {
                    var (a, b) = (cant[k - 1], cant[k]);
                    return b.T > a.T ? a.Inches + (b.Inches - a.Inches) * Math.Clamp((t - a.T) / (b.T - a.T), 0.0, 1.0) : b.Inches;
                }

            return cant[0].Inches;
        }

        /// The formation's height a share t of the way along its part: its own grade's; or, where it's a turnout's reverse route, the
        /// straight route's beside it through the turnout (both lie in one plane there), and through a diamond, the diamond's level,
        /// each eased back to its own after (the difference each makes added).
        public double HeightAt(double t)
        {
            var own = Profile.HeightAt(t);
            var height = own;
            foreach (var level in Levels ?? [])
            {
                var x = t * Part.Length;
                var w = Math.Clamp(Math.Max(Math.Max(level.From - x, x - level.To), 0.0) / Math.Max(level.Ease, 1e-6), 0.0, 1.0);
                height += (level.Y - own) * (1.0 - w * w * (3.0 - 2.0 * w));
            }

            foreach (var f in Follows ?? [])
            {
                var u = f.Start + (f.Turned ? 1.0 - t : t) * f.Length;
                var w = u <= f.Until ? 0.0 : u >= f.Own ? 1.0 : (u - f.Until) / (f.Own - f.Until);
                w = w * w * (3.0 - 2.0 * w);
                if (w >= 1.0)
                    continue;
                var (x, z) = Part.At(t);
                var along = (x - f.Points.X) * f.Way.X + (z - f.Points.Z) * f.Way.Z;
                height += (f.StraightAt(along) - own) * (1.0 - w);
            }

            return height;
        }
    }

    /// A turnout's reverse route keeping to the straight route's height (TurnoutMesh): its points and the way the straight runs from
    /// them, the straight's pieces from the points (each its grade along it and how long it is); where along the reverse route this
    /// piece starts and how long it is (and whether its part runs back toward the points); how far along the reverse route it keeps to
    /// the straight's height (Until), and by how far it's eased back to its own (Own).
    public sealed record TurnoutFollow((double X, double Z) Points, (double X, double Z) Way, (SegmentProfile Profile, double Length)[] Straight,
        double Start, double Length, bool Turned, double Until, double Own)
    {
        /// The straight's height so far along it from the points (its last piece's end past it).
        public double StraightAt(double along)
        {
            foreach (var (profile, length) in Straight)
            {
                if (along <= length)
                    return profile.HeightAt(Math.Clamp(along / Math.Max(length, 1e-9), 0.0, 1.0));
                along -= length;
            }

            return Straight.Length > 0 ? Straight[^1].Profile.HeightAt(1.0) : 0.0;
        }
    }

    /// A tunnel a piece runs through (TrackNetwork.TunnelsOf): where along its part its portals are (shares of the way along it; beyond
    /// its ends where they're on the track before or after it), how far from this track the bore's insides are on its part's left and
    /// on its right (with tracks side by side, nearer on one side than the other), how high over the formation its portals' headwalls
    /// stand, how high its lining's top is (the ground's built up over it at least Cover more), and whether it's a box (cut and cover:
    /// wing walls out along the cut from its portals) or bored.
    /// A box's portals each turned from square to the track (SkewFrom at From, SkewTo at To: how far along its part, metres, the line its
    /// headwall stands on runs for each metre to its left, from its bore's middle; TrackTunnel.SkewFrom).
    public readonly record struct Bore(double From, double To, double Left, double Right, double Head, double Top, bool Box, double SkewFrom = 0.0,
        double SkewTo = 0.0);

    /// How far either side of a box tunnel's bore's middle its portal's turned with its headwall (its wing walls' backs at their ends and
    /// the ground kept level behind them, and a metre more: metres, half its bore's width, head its portal's height). All of the portal,
    /// as laid square, is slid along the track for its headwall's turn so far across from its middle (its headwall's line, BridgeMeshes,
    /// its walls, the ground over and round it); past this, by what it is here, so the cut's sides further off aren't twisted.
    public static double SkewReach(double half, double head) => half + WingAlong * head * Math.Tan(WingFlare) + Wing + Ledge + 1.0;

    /// How deep the ground's built up over a tunnel's lining at least where the hill's too thin (metres).
    public const double Cover = 1.0;

    /// A box tunnel's wing walls (measured from the I-15 box at Cajon Summit, from the side): how long each runs out from the portal (so
    /// many times the portal's height), how high its top is at its far end (a share of the portal's), how far it flares out from along
    /// the track (radians), and how thick it is (metres).
    public const double WingAlong = 3.6, WingEnd = 0.15, WingFlare = 5.0 * Math.PI / 180.0, Wing = 0.4;

    /// How far out from a box tunnel's wing wall's back the ground's kept level with its top before falling or rising to the ground
    /// round it (metres: past the samples drawn against it, TerrainSource.ToWalls, so what grows there stands on the ground as drawn).
    public const double Ledge = 1.5;

    /// How far past a box tunnel's wing wall's end the ground behind it's eased into the cut's sides (metres; half: its bore's inside from
    /// the track, head: its portal's height): as far as the ground held up behind it takes to fall from its top there to a fill's side, at
    /// a fill's slope, and a metre more (a cut's side, rising, is met sooner), so it meets them with no step.
    public static double WingEndEase(double half, double head) =>
        head * WingEnd / FillSlope + half + WingAlong * head * Math.Tan(WingFlare) + Wing + Ledge - Formation + 1.0;

    /// How steeply the ground round a tunnel's portal may rise from its headwall's or its wing walls' tops, or fall from over its lining,
    /// where a road's or a surface's bed beside it can't meet it at a cut's or a fill's slope (1 in 1: a steep bank, never a step).
    public const double Steepest = 1.0;

    /// How far under the top of a box tunnel's headwall the ground over it's kept, as far back as its top reaches and a sample past it
    /// (MouthCover), so the two don't flicker through each other (metres).
    public const double HeadTuck = 0.15;

    /// How far out a box tunnel's wing wall's inner face is from the track so far out from its portal (flush with the box's inside at
    /// it), and how high over the formation its top is there (half: the box's inside from the track; head: the portal's height); null
    /// past its end.
    public static (double Out, double Top)? WingAt(double past, double half, double head)
    {
        var along = WingAlong * head;
        if (past < 0.0 || past > along)
            return null;
        return (half + past * Math.Tan(WingFlare), head - head * (1.0 - WingEnd) * past / along);
    }

    /// How thick a tunnel's lining is, how far its portal's ring course stands over it and its coping over that (metres); how far
    /// either side of a portal there's no ground in its bore's width (its mouth: under its headwall and lining), and how far either side
    /// of it its headwall stands (the ground over it kept to its top as far as its back).
    public const double Lining = 0.6, Ring = 0.35, Coping = 0.45, Mouth = 1.0, Headwall = 2.5;

    /// How far out past its portals (along the track) a tunnel holds the ground to its track, so no bridge's found there: a box's as far
    /// as its wing walls reach, its headwalls turned so far as they are; a bored one's over its mouth.
    public static double PortalsHold(Bore bore) => bore.Box
        ? WingAlong * bore.Head + SkewReach((bore.Left + bore.Right) * 0.5, bore.Head) * Math.Max(Math.Abs(bore.SkewFrom), Math.Abs(bore.SkewTo))
        : Mouth + 1.0;

    /// How far from a box tunnel's portal (along the track, either way) the ground's missing at most, its headwall turned so (Bore.SkewFrom):
    /// its mouth (Mouth) and every square of samples touching it, a sample's diagonal on, so much further along as the headwall's turn
    /// slides it; and a little more. Its headwall's top reaches back over it so far, and its floor runs out under it, so no gap shows.
    public static double MouthCover(double skew) => Mouth + Math.Sqrt(2.0 * (1.0 + skew * skew)) + 0.1;

    /// How high over the formation a portal's headwall stands, its bore's crown so high over it.
    public static double HeadOver(double crown) => crown + Lining + Ring + Coping;

    /// The trackbed at a place a share t along a piece, so far from it, where a tunnel's there: in its bore's width near a portal, its
    /// mouth (6); inside it, over it (5: no higher than the headwall's top over the headwall, rising past it into the hill at a cut's slope, and
    /// as the cut either side of the headwall). Null elsewhere.
    /// (The highest the ground's cut down to, for those over it (5): kept apart, put in their Distance once all's built.) Its sides
    /// falling and rising at the slopes given (a fill's and a cut's; Steepest, where a road's bed beside it won't meet them).
    private static (TrackbedSample Sample, float Cap)? Bored(Piece piece, double t, double d, bool left, double height, double cut = CutSlope,
        double fill = FillSlope)
    {
        var length = piece.Part.Length;
        foreach (var bore in piece.Tunnels ?? [])
        {
            // (Its inside on this side of the track; its portals where they are so far across from its bore's middle, turned.)
            var half = left ? bore.Left : bore.Right;
            var middle = (bore.Left - bore.Right) * 0.5;
            var reach = SkewReach((bore.Left + bore.Right) * 0.5, bore.Head);
            var across = Math.Clamp((left ? d : -d) - middle, -reach, reach) / length;
            var (from, to) = (bore.From + across * bore.SkewFrom, bore.To + across * bore.SkewTo);
            var inside = t >= from && t <= to;
            var past = inside ? Math.Min(t - from, to - t) * length : -Math.Min(Math.Abs(t - from), Math.Abs(t - to)) * length;
            if (Math.Abs(past) <= Mouth && d <= half)
                return (new TrackbedSample { Level = (float)height, Distance = (float)d, On = 6 }, 0f);
            // (A box's ground held as its wing walls hold it at its portal: kept up to its top as far as Ledge past their backs, and cut
            // down to their top there, rising at a cut's slope past that and further in from its headwall's back; so the ground beside
            // it and over it meets that behind its wing walls with no step.)
            if (inside)
            {
                var skew = t - from <= to - t ? bore.SkewFrom : bore.SkewTo;
                var tuck = past <= MouthCover(skew) + 1.0 && d <= half + Lining + Wing + 1.0 ? HeadTuck : 0.0;
                var cap = bore.Box
                    ? height + bore.Head - tuck + Math.Max(Math.Max(past - Headwall, 0.0), Math.Max(d - half - Wing - Ledge, 0.0)) * cut
                    : height + Math.Max(bore.Head, Math.Max(d - Formation, 0.0) * cut) + Math.Max(past - Headwall, 0.0) * cut;
                var least = Math.Min(height + bore.Top + Cover - Math.Max(d - half - (bore.Box ? Wing + Ledge : Lining), 0.0) * fill, cap);
                return (new TrackbedSample { Level = (float)least, Distance = (float)d, On = 5 }, (float)cap);
            }

            // (Before a box's portal, between its wing walls flat at the track's level; behind them, level with their tops as far as
            // Ledge past their backs, then falling or rising to the ground round them. The samples either side of a wall are drawn
            // against its faces, TerrainSource.ToWalls, so the ground meets it at its foot in front and at its top behind.)
            if (bore.Box && WingAt(-past, half, bore.Head) is { } wing)
            {
                if (d <= wing.Out)
                    return (new TrackbedSample { Level = (float)height, Distance = (float)Math.Min(d, Formation), On = 1 }, 0f);
                var behind = Math.Max(d - wing.Out - Wing - Ledge, 0.0);
                return (new TrackbedSample { Level = (float)(height + wing.Top - behind * fill), Distance = (float)d, On = 5 },
                    (float)(height + wing.Top + behind * cut));
            }

            // (Past a wing wall's end, eased into the cut's sides over WingEndEase: the ground behind it falling on from its top there at a
            // fill's slope round its end, no lower than the cut's side would leave it; cut down to what it is at the wall's end, rising
            // from there at a cut's slope along the track, no higher than the cut's side would.)
            var wingLength = WingAlong * bore.Head;
            if (bore.Box && -past > wingLength && -past - wingLength < WingEndEase(half, bore.Head) && WingAt(wingLength, half, bore.Head) is { } end && d > end.Out)
            {
                var (beyond, behind, side) = (-past - wingLength, Math.Max(d - end.Out - Wing - Ledge, 0.0), Math.Max(d - Formation, 0.0));
                var level = Math.Max(height + end.Top - (beyond + behind) * fill, height - side * fill);
                var cap = Math.Min(height + end.Top + (behind + beyond) * cut, height + side * cut);
                return (new TrackbedSample { Level = (float)level, Distance = (float)d, On = 5 }, (float)Math.Max(level, cap));
            }
        }

        return null;
    }

    /// Whether a place is to the left of a part, a share t along it (its nearest place to it).
    private static bool LeftOf(TrackPart part, double t, (double X, double Z) p)
    {
        var (foot, way) = (part.At(t), part.DirectionAt(t));
        var left = JunctionGeometry.LeftOf(way);
        return (p.X - foot.X) * left.X + (p.Z - foot.Z) * left.Z >= 0.0;
    }

    /// A grade crossing's road (Crossings.RoadBed): its middle from one end to the other, the height the ground's shaped to under it
    /// at evenly spaced places along it (Heights, the first at Part's From, the last at its To), and how far either side of its middle
    /// that's flat (its half width and its shoulders). The ground's shaped to it as to a track's formation, its sides sloping to the
    /// ground past that; never under a track's ties.
    /// The stretches of it a bridge carries (shares of the way along it), where the ground's left as it is.
    /// Beyond: how much of its half width is past its pavement's edge. Curbs: how its curbs shape the ground by it (none: it has none).
    /// Patch: this a corner of a curbed road's junction, all of it in that (its part, heights and width not looked at).
    /// Inner: how far from its middle its pavement starts (a divided road's: open ground between, from Open.From along it to Open.To, metres).
    /// Fan: only the pavement's in this, a junction's corner's: the node, then the points round its kerb. (Neither shapes the ground: Open.)
    public sealed record Road(TrackPart Part, float[] Heights, double HalfWidth, (double From, double To)[]? Bridged = null, float[]? Halves = null,
        double Beyond = Crossings.Shoulder, Kerb? Curbs = null, Patch? Patch = null, double Inner = 0.0, (double From, double To) Open = default, (double X, double Z)[]? Fan = null)
    {
        /// How far a place is from its pavement (0 on it); null where that's another's to say.
        public double? OffPavement((double X, double Z) p)
        {
            if (Fan is { } fan)
            {
                var (inside, least) = (false, double.MaxValue);
                for (var k = 0; k < fan.Length; k++)
                {
                    var (a, b) = (fan[k], fan[(k + 1) % fan.Length]);
                    if (a.Z > p.Z != b.Z > p.Z && p.X < a.X + (b.X - a.X) * (p.Z - a.Z) / (b.Z - a.Z))
                        inside = !inside;
                    if (k == 0 || k == fan.Length - 1)
                        continue;
                    var (dx, dz) = (b.X - a.X, b.Z - a.Z);
                    var u = Math.Clamp(((p.X - a.X) * dx + (p.Z - a.Z) * dz) / Math.Max(dx * dx + dz * dz, 1e-12), 0.0, 1.0);
                    least = Math.Min(least, Math.Sqrt((p.X - a.X - dx * u) * (p.X - a.X - dx * u) + (p.Z - a.Z - dz * u) * (p.Z - a.Z - dz * u)));
                }

                return inside ? 0.0 : least;
            }

            if (Patch is not null || Curbs is not null)
                return null;
            var t = Part.NearestShare(p);
            var (x, z) = Part.At(t);
            var r = Math.Sqrt((p.X - x) * (p.X - x) + (p.Z - z) * (p.Z - z));
            // (Past an end of it, its pavement stops square there: how far on, and how far across from it.)
            var (onward, wayAt) = (0.0, Part.DirectionAt(t));
            if (t is <= 0.0 or >= 1.0)
            {
                var size = Math.Sqrt(wayAt.X * wayAt.X + wayAt.Z * wayAt.Z);
                onward = Math.Abs((p.X - x) * wayAt.X + (p.Z - z) * wayAt.Z) / size;
                r = Math.Abs((p.X - x) * wayAt.Z - (p.Z - z) * wayAt.X) / size;
            }

            var off = r - (HalfAt(t) - Beyond);
            if (Inner > 0.0 && t * Part.Length is var along && along >= Open.From - 1e-6 && along <= Open.To + 1e-6)
                off = Math.Max(off, Inner - r);
            return onward > 0.0 ? Math.Sqrt(onward * onward + Math.Max(off, 0.0) * Math.Max(off, 0.0)) : Math.Max(off, 0.0);
        }

        /// Its half width so far along it (a share of the way): its own, or where it narrows, as Halves has it there (one at each
        /// height's place); HalfWidth its widest.
        public double HalfAt(double t)
        {
            if (Halves is not { Length: > 1 } halves)
                return HalfWidth;
            var x = Math.Clamp(t, 0.0, 1.0) * (halves.Length - 1);
            var k = Math.Min((int)x, halves.Length - 2);
            return halves[k] + (halves[k + 1] - halves[k]) * (x - k);
        }

        public double HeightAt(double t)
        {
            var x = Math.Clamp(t, 0.0, 1.0) * (Heights.Length - 1);
            var k = Math.Min((int)x, Heights.Length - 2);
            return Heights[k] + (Heights[k + 1] - Heights[k]) * (x - k);
        }
    }

    /// A curbed road's ground: low under its pavement (its Heights), rising from its curb's face to near its sidewalk's top (Rise over that, a
    /// strip's or a median's grass; UnderWalk, under its sidewalk); dug Dug deeper under the pavement within DugIn of it, so from one sample a
    /// metre to the next it's still under the gutter.
    /// Each side: where its sidewalk's from and to past its pavement's edge (the same: none), and how much higher its pavement's edge is than the lower of the two. Its median: half its
    /// width (0: none, or paved), from where to where along it's grass, and how much higher the pavement by it is than the lower edge.
    /// From where to where along it's dug: not at an end it stops at, toward which what's behind its curbs comes down too. Length: its own.
    /// Meets0, Meets1: whether it's at a junction at its start and its end.
    public sealed record Kerb(KerbSide Left, KerbSide Right, double Median, double MedianFrom, double MedianTo, double MedianLift, double DugFrom, double DugTo, double Length, bool Meets0, bool Meets1)
    {
        public const double Dug = 0.35, DugIn = 1.6;

        public const double Rise = 0.24, UnderWalk = 0.19, RiseFrom = 0.07, RiseSlope = 50.0;

        /// How far in from where a median's nose is round it's concrete, the ground lower under it.
        public const double Nose = 1.5;

        /// How much of its height what's behind its curbs has so far along: less and less from where it's dug to an end it stops at.
        public double Share(double along) => Math.Clamp(Math.Min(DugFrom > 0.0 ? along / DugFrom : 1.0, DugTo < Length ? (Length - along) / (Length - DugTo) : 1.0), 0.0, 1.0);

        /// How high over its Heights the ground is so far past the pavement's edge (y), under a sidewalk or not.
        public static double Raised(double y, bool walk) => Math.Clamp((y - RiseFrom) * RiseSlope, 0.0, walk ? UnderWalk : Rise);

        /// Where a place so far past the pavement's edge is across the road's edge, as grass takes it (a sample's Distance): 0 to 1 on the
        /// strip behind the curb, 1 to 2 on the sidewalk, over 2 past it, under 0 on the pavement (all of it evenly between samples).
        public static double Across(double y, KerbSide side)
        {
            var x = y - RoadSection.CurbWide;
            var (strip, walk) = (side.WalkFrom - RoadSection.CurbWide, side.WalkTo - side.WalkFrom);
            if (walk < 0.01)
                return x <= 0.0 ? Math.Max(x, -3.0) : 2.0 + Math.Min(x, 1.5);
            if (x > strip + walk)
                return 2.0 + Math.Min(x - strip - walk, 1.5);
            if (x > strip || strip < 0.01)
                return x <= 0.0 ? Math.Max(x, -3.0) : 1.0 + Math.Max(x - strip, 0.0) / walk;
            return Math.Max(x / strip, -3.0);
        }

        /// Whether grass grows there.
        public static bool Grassy(double across) => across is > 0.08 and < 0.94 or > 2.08;
    }

    public readonly record struct KerbSide(double WalkFrom, double WalkTo, double Lift);

    /// A corner of a curbed road's junction: its outline and its triangles, at the heights the ground's shaped to under it: its pavement (Paved), or
    /// the sidewalk round it, without grass. Open: the curb round it that comes down to another's pavement, and how high its back is, the ground beside eased to that.
    public sealed record Patch((double X, double Y, double Z)[] Ring, List<(int A, int B, int C)> Triangles, bool Paved, (double X, double Y, double Z)[] Open);

    /// A paved surface (RoadArea) as the trackbed shapes the ground under it: its outline, each corner at the height the ground's shaped
    /// to there, its triangles, and how far past its edge the ground's flat (its shoulders). Flat under it and its shoulders, the ground
    /// sloping to meet it past them, as a road's.
    public sealed record Area((double X, double Y, double Z)[] Ring, List<(int A, int B, int C)> Triangles, double Shoulder);

    /// A level pad of gravel by the track, under a signal's mast or a signal bridge's tower (TrackNetwork.PadsNear): from its foot, at the height
    /// it's level at, a way along it, and how far it runs each way from the foot, across (to the way's right: X0 to X1) and along it (Z0 to Z1). The
    /// ground slopes to meet it past its edges as past a formation's.
    public readonly record struct Pad((double X, double Z) Foot, double Y, (double X, double Z) Way, double X0, double X1, double Z0, double Z1)
    {
        /// How near its middle its Distance goes (metres, a sample's): on gravel, and further off than a track's guide is covered.
        private const double Nearest = 2.0;

        private (double X, double Z) Across => (-Way.Z, Way.X);

        private (double X, double Z) At(double x, double z) => (Foot.X + Across.X * x + Way.X * z, Foot.Z + Across.Z * x + Way.Z * z);

        private (double X, double Z) Local((double X, double Z) p) => ((p.X - Foot.X) * Across.X + (p.Z - Foot.Z) * Across.Z, (p.X - Foot.X) * Way.X + (p.Z - Foot.Z) * Way.Z);

        public (double X, double Z) Middle => At((X0 + X1) * 0.5, (Z0 + Z1) * 0.5);

        /// How far a place is from it as from a track's middle: Formation at its edge.
        public double DistanceTo((double X, double Z) p)
        {
            var (x, z) = Local(p);
            var (dx, dz) = (Math.Max(X0 - x, x - X1), Math.Max(Z0 - z, z - Z1));
            var past = dx > 0.0 && dz > 0.0 ? Math.Sqrt(dx * dx + dz * dz) : Math.Max(dx, dz);
            return Math.Max(Formation + past, Nearest);
        }

        /// It run in to the formation of the track whose nearest place to it is given, straight on from the side toward it, if that's within so far.
        public Pad JoinedTo((double X, double Z) track, double most)
        {
            var (x, z) = Local(track);
            var (dx, dz) = (x - (X0 + X1) * 0.5, z - (Z0 + Z1) * 0.5);
            if (Math.Abs(dx) >= Math.Abs(dz))
                return dx > 0.0 ? x - Formation is var to && to > X1 && to - X1 <= most ? this with { X1 = to } : this
                    : x + Formation is var from && from < X0 && X0 - from <= most ? this with { X0 = from } : this;
            return dz > 0.0 ? z - Formation is var on && on > Z1 && on - Z1 <= most ? this with { Z1 = on } : this
                : z + Formation is var back && back < Z0 && Z0 - back <= most ? this with { Z0 = back } : this;
        }

        /// The ground it can shape: its corners and Reach's slope past them.
        public (double MinX, double MinZ, double MaxX, double MaxZ) Bounds()
        {
            var corners = new[] { At(X0, Z0), At(X1, Z0), At(X0, Z1), At(X1, Z1) };
            const double Past = Reach - Formation;
            return (corners.Min(c => c.X) - Past, corners.Min(c => c.Z) - Past, corners.Max(c => c.X) + Past, corners.Max(c => c.Z) + Past);
        }
    }

    /// Whether a sample's on a track's or a road's own bed (its flat top).
    public static bool OnBed(TrackbedSample s) => s.On is 1 or 2 or 7 or 8 && s.Distance <= Formation;

    /// How high round its ballast the ground's filled in at most where track's lower than the ground on its way up from paved track (metres
    /// over its formation: its ballast's top a little over it); where it's in a cutting of its own (the ground FillDeep or more over it),
    /// less, to none FillEase deeper. And how near ordinary track paved track's own ground gives way to that (its slab's end stands over it).
    private const float Fill = 0.36f, FillDeep = 1f, FillEase = 1f;
    private const double PavedEndGives = 0.6;

    /// How far either side of paved track's middle, and how far under its rails' tops, the ground's dug clear of its gaps' and joints' floors
    /// (metres): the ground's stones stand up out of it near the camera.
    private const double UnderPaved = 1.0, PavedDeep = 0.25;

    /// The ground's height at a sample shaped by the trackbed there: the formation's height on it; past it, the ground below a fill's
    /// side raised to it, or above a cut's side cut down to it.
    public static float Apply(TrackbedSample s, float ground)
    {
        var beyond = (float)(s.Distance - Formation);
        if (s.On == 3)
            return MathF.Min(ground, s.Level + MathF.Max(beyond, 0f) * CutSlope);
        if (s.On == 4)
            return MathF.Max(ground, s.Level - MathF.Max(beyond, 0f) * FillSlope);
        if (s.On == 5)
            return Math.Clamp(ground, s.Level, MathF.Max(s.Distance, s.Level));
        if (s.On == 6)
            return s.Level;
        if (s.On == 7)
            s.Level += Math.Clamp(ground - s.Level, 0f, Fill * Math.Clamp((FillDeep + FillEase - (ground - s.Level)) / FillEase, 0f, 1f));
        if (beyond <= 0f)
            return s.Level;
        return s.Level >= ground ? MathF.Max(ground, s.Level - beyond * FillSlope) : MathF.Min(ground, s.Level + beyond * CutSlope);
    }

    /// A route tile's trackbed from the pieces of track near it (those within Reach of it, from its own and the tiles round it): each
    /// sample within Reach of any takes the nearest's distance and height. Then the crossings' roads near it, each as a formation of
    /// its own width (its distance from its middle less its half width, so its flat ends at its edge as a track's does at Formation),
    /// over any sample but those under a track's ties (so where the road crosses, the ground's filled up to it from the ties' ends,
    /// over the ballast's shoulders). Empty where there's none.
    /// Where the nearest track's on a bridge there, it's that bridge's (no fill from any track, the solid ground at its ends or track
    /// beside it, spills into its span), but for track passing beneath it.
    /// Retaining walls (their lines in the route's metres) hold it back: how far a sample is from a track or a road the other side of one
    /// is how far it is round the wall's nearer end (WallLine.Round), so a fill's side stops at the wall under it and a cut's at the wall
    /// over it, running out round its ends.
    /// Under a bridge laid by outline (decks), the ground's kept below its deck all over it, whichever way its tracks cross it; straight
    /// behind its ends it's solid up to them.
    public static EditGrid<TrackbedSample> Build(Tile tile, List<Piece> pieces, List<Road> roads, List<Area> areas, List<WallLine>? walls = null, List<OutlineDeck>? decks = null,
        List<Pad>? pads = null)
    {
        double Held((double X, double Z) p, (double X, double Z) foot, double d)
        {
            var most = 0.0;
            foreach (var wall in walls ?? [])
                if (wall.Bounds is var b && Math.Max(p.X, foot.X) >= b.X0 && Math.Min(p.X, foot.X) <= b.X1 && Math.Max(p.Z, foot.Z) >= b.Z0 && Math.Min(p.Z, foot.Z) <= b.Z1)
                    most = Math.Max(most, wall.Round(p, foot));
            return d + most;
        }

        var grid = new EditGrid<TrackbedSample>(TileEdits.HeightSamples);
        var (x0, z0) = (tile.I * Tiles.Size, -(tile.J + 1) * Tiles.Size);
        const int Last = TileEdits.HeightSamples - 1;
        // (The bridges' own samples first, kept apart till the solid ground's done.)
        var spans = new EditGrid<TrackbedSample>(TileEdits.HeightSamples);
        var climbing = new HashSet<(int X, int Z)>();
        var caps = new Dictionary<(int X, int Z), (float Cap, float SteepLeast, float SteepCap)>();
        foreach (var piece in pieces)
        {
            if (piece.Bridged is null)
                continue;
            var part = piece.Part;
            var (sz0, rows) = Rows(part, Reach, x0, z0, Last);
            for (var sz = sz0; sz < sz0 + rows.Length; sz++)
                for (var sx = rows[sz - sz0].X0; sx <= rows[sz - sz0].X1; sx++)
                {
                    var p = (x0 + sx, z0 + sz);
                    var t = part.NearestShare(p);
                    if (!IsBridged(piece.Bridged, t))
                        continue;
                    var (px, pz) = part.At(t);
                    var d = Math.Sqrt((p.Item1 - px) * (p.Item1 - px) + (p.Item2 - pz) * (p.Item2 - pz));
                    // (Past an end of it, what's beyond isn't across from it.)
                    if (d > Reach || (t <= 0.0 || t >= 1.0) && !Across(part, t, (px, pz), p))
                        continue;
                    ref var s = ref spans.At(sx, sz, null);
                    if (s.On == 0 || d < s.Distance)
                        s = new TrackbedSample { Level = (float)(piece.HeightAt(t) - UnderBridge), Distance = (float)d, On = 3 };
                }
        }

        foreach (var piece in pieces)
        {
            var part = piece.Part;
            var (sz0, rows) = Rows(part, Reach, x0, z0, Last);
            for (var sz = sz0; sz < sz0 + rows.Length; sz++)
                for (var sx = rows[sz - sz0].X0; sx <= rows[sz - sz0].X1; sx++)
                {
                    var p = (x0 + sx, z0 + sz);
                    var t = part.NearestShare(p);
                    var (px, pz) = part.At(t);
                    var d = Math.Sqrt((p.Item1 - px) * (p.Item1 - px) + (p.Item2 - pz) * (p.Item2 - pz));
                    if (d > Reach || IsBridged(piece.Bridged, t) || (d = Held(p, (px, pz), d)) > Reach)
                        continue;
                    var height = piece.HeightAt(t);
                    if (spans.Any && spans.Get(sx, sz) is { On: > 0 } span && d >= span.Distance &&
                        height > (span.On == 3 ? span.Level + UnderBridge : span.Level) - Beneath)
                    {
                        // (Nearer a bridge: only the fill at its end falls a little way into its span.)
                        var past = Math.Sqrt(Math.Max(d * d - (double)span.Distance * span.Distance, 0.0));
                        var level = (float)(height - past * EndSlope - Math.Max(span.Distance - Formation, 0.0) * FillSlope * (EndSteeper - 1.0));
                        if (past <= EndReach && (span.On == 3 || level > span.Level))
                            spans.At(sx, sz, null) = span with { Level = level, On = 4 };
                        continue;
                    }

                    // (Paved: the ground a pavement under its strip, flat past its edges as by a road; but by ordinary track beyond its end,
                    // as that has it.)
                    var length = part.Length;
                    var paved = piece.Paved != Paving.None && !(piece.Beyond.From == PavedEnd.Track && t * length < PavedEndGives) &&
                        !(piece.Beyond.To == PavedEnd.Track && (1.0 - t) * length < PavedEndGives);
                    if (paved)
                        (d, height) = (d < UnderPaved ? 0.0 : d - PavedStrip.Half - Crossings.Shoulder + Formation,
                            height + Crossings.RailTop - (d < UnderPaved ? PavedDeep : Crossings.Pavement));

                    ref var s = ref grid.At(sx, sz, null);
                    if (s.On == 0 || d < s.Distance)
                    {
                        if (piece.Paved != Paving.None && !paved || piece.NearPaved(t))
                            climbing.Add((sx, sz));
                        else
                            climbing.Remove((sx, sz));
                        if (paved)
                            s = new TrackbedSample { Level = (float)height, Distance = (float)d, On = 2 };
                        else if (piece.Tunnels is not null && Bored(piece, t, d, LeftOf(part, t, p), height) is { } bored)
                        {
                            s = bored.Sample;
                            if (bored.Sample.On == 5)
                            {
                                var steep = Bored(piece, t, d, LeftOf(part, t, p), height, Steepest, Steepest)!.Value;
                                caps[(sx, sz)] = (bored.Cap, steep.Sample.Level, steep.Cap);
                            }
                        }
                        else
                            s = new TrackbedSample { Level = (float)height, Distance = (float)d, On = 1 };
                    }
                }
        }

        // (The fills' sides near the bridges' ends steeper: what's there stood further off.)
        var nearEnd = new Dictionary<(int X, int Z), double>();
        foreach (var piece in pieces)
            foreach (var (from, to) in piece.Bridged ?? [])
                foreach (var end in (ReadOnlySpan<(double X, double Z)>)[piece.Part.At(from), piece.Part.At(to)])
                    NearEnd(nearEnd, grid, end.X - x0, end.Z - z0);
        foreach (var ((sx, sz), near) in nearEnd)
        {
            ref var s = ref grid.At(sx, sz, null);
            s.Distance = (float)(Formation + (s.Distance - Formation) * (1.0 + (EndSteeper - 1.0) * near));
        }

        if (spans.Bounds() is { } b)
            for (var sz = b.Z0; sz <= b.Z1; sz++)
                for (var sx = b.X0; sx <= b.X1; sx++)
                    if (spans.Get(sx, sz) is { On: > 0 } span && grid.Get(sx, sz).On == 0)
                        grid.At(sx, sz, null) = span;

        foreach (var deck in decks ?? [])
        {
            const double Past = Formation + 2.0;
            var (sx0, sx1) = (Math.Max((int)Math.Ceiling(deck.Bounds.X0 - Past - x0), 0), Math.Min((int)Math.Floor(deck.Bounds.X1 + Past - x0), Last));
            var (sz0, sz1) = (Math.Max((int)Math.Ceiling(deck.Bounds.Z0 - Past - z0), 0), Math.Min((int)Math.Floor(deck.Bounds.Z1 + Past - z0), Last));
            for (var sz = sz0; sz <= sz1; sz++)
                for (var sx = sx0; sx <= sx1; sx++)
                {
                    var p = ((double)(x0 + sx), (double)(z0 + sz));
                    ref var s = ref grid.At(sx, sz, null);
                    if (deck.Contains(p))
                    {
                        // (But a track's own that passes beneath it.)
                        var level = deck.Height(p.Item1, p.Item2);
                        if (s.On == 0 || s.On is 3 or 4 || s.On == 1 && s.Level > level - Beneath)
                            s = new TrackbedSample { Level = (float)(level - UnderBridge), Distance = (float)(s.On == 0 ? Formation : Math.Min(s.Distance, Formation)), On = 3 };
                    }
                    else if (s.On is 3 or 4 && deck.Behind(p) && deck.Track(p) is var (d, height) && d <= Reach)
                        s = new TrackbedSample { Level = (float)height, Distance = (float)d, On = 1 };
                }
        }

        // (A road's or a surface's bed (its height, and how far it is as a formation is) over ground held round a tunnel (5): on its
        // pavement and shoulders, it, where that's over the tunnel's fill (it's graded up over it, RoadBridges.RoadLeast, its bed a
        // pavement under that), else the fill's kept; off them, the ground kept within both its sides' slopes and the tunnel's least and
        // most (each a height the ground's raised to or cut down to, so both together are the higher least and the lower most), the
        // tunnel's where they can't both be, but as near the road's as its sides rising or falling at Steepest allow: so its headwall
        // and wing walls stand clear of a road's fill or cut, the ground between climbing to it as a steep bank, and further off the
        // road's sides run on over the tunnel's fill.)
        void OverTunnel(ref TrackbedSample s, int sx, int sz, double height, double d)
        {
            if (d <= Formation)
            {
                if (height >= s.Level - Cover)
                {
                    s = new TrackbedSample { Level = (float)height, Distance = (float)d, On = 2 };
                    caps.Remove((sx, sz));
                }

                return;
            }

            var beyond = d - Formation;
            var (low, high) = (height - beyond * FillSlope, height + beyond * CutSlope);
            var (cap, steepLeast, steepCap) = caps[(sx, sz)];
            var (least, most) = (Math.Max(s.Level, low), Math.Min(cap, high));
            if (least > most)
                least = most = low > cap ? Math.Min(low, steepCap) : Math.Max(high, steepLeast);
            s.Level = (float)least;
            caps[(sx, sz)] = ((float)most, steepLeast, steepCap);
        }

        // (By curbed roads: which samples are under a pavement, that nothing beside a road raises; which are eased down to one; which are under a corner's sidewalk; and where the others are across a curbed
        // road's edge, put in their Distance once nothing more's laid over them.)
        var curbed = roads.Exists(r => r.Curbs is not null);
        var (under, eased, slab, across) = curbed ? (new bool[(Last + 1) * (Last + 1)], new bool[(Last + 1) * (Last + 1)], new bool[(Last + 1) * (Last + 1)], new float[(Last + 1) * (Last + 1)]) : ([], [], [], []);
        foreach (var road in roads)
        {
            if (road.Patch is not null)
                continue;
            var part = road.Part;
            var (sz0, rows) = Rows(part, road.HalfWidth - Formation + Reach, x0, z0, Last);
            for (var sz = sz0; sz < sz0 + rows.Length; sz++)
                for (var sx = rows[sz - sz0].X0; sx <= rows[sz - sz0].X1; sx++)
                {
                    var p = (x0 + sx, z0 + sz);
                    var t = part.NearestShare(p);
                    var (px, pz) = part.At(t);
                    var d = Math.Max(Math.Sqrt((p.Item1 - px) * (p.Item1 - px) + (p.Item2 - pz) * (p.Item2 - pz)) - road.HalfAt(t) + Formation, 0.0);
                    if (d > Reach || road.Bridged is not null && IsBridged(road.Bridged, t) || (d = Held(p, (px, pz), d)) > Reach)
                        continue;
                    ref var s = ref grid.At(sx, sz, null);
                    if (s.On == 1 && s.Distance <= UnderTies || s.On == 6)
                        continue;
                    var height = road.HeightAt(t);
                    // (Over a tunnel, the road's only where it and its sides stand over its top (the fill less Cover: the road's graded up
                    // over the fill, RoadBridges.RoadLeast, its bed a pavement under that); else the fill's kept, not cut down to it.)
                    if (s.On == 5)
                    {
                        OverTunnel(ref s, sx, sz, height, d);
                        continue;
                    }

                    if (!curbed)
                    {
                        if (s.On == 0 || d < s.Distance || s.On is 3 or 4 && height <= s.Level)
                            s = new TrackbedSample { Level = (float)height, Distance = (float)d, On = 2 };
                        continue;
                    }

                    var r = Math.Sqrt((p.Item1 - px) * (p.Item1 - px) + (p.Item2 - pz) * (p.Item2 - pz));
                    var y = r - (road.HalfAt(t) - road.Beyond);
                    var paved = y <= (road.Curbs is null ? LowBeside : LowUnder);
                    var at = 0.0;
                    if (road.Curbs is { } curbs)
                    {
                        // (Past its end at a junction, across the road it meets, or where another carries on from it: that road's.)
                        var along = t * part.Length;
                        var way = part.DirectionAt(t);
                        if (d <= Formation && (t <= 0.0 && (curbs.Meets0 || curbs.DugFrom <= 0.0) || t >= 1.0 && (curbs.Meets1 || curbs.DugTo >= curbs.Length)) && Math.Abs((p.Item1 - px) * way.X + (p.Item2 - pz) * way.Z) > PastEnd + r * ((t <= 0.0 ? curbs.Meets0 : curbs.Meets1) ? 0.15 : 0.5))
                            continue;
                        if (curbs.Median > 0.0 && along >= curbs.MedianFrom - NoseIn && along <= curbs.MedianTo + NoseIn && curbs.Median - r is var m && m > LowUnder + Math.Max(Math.Max(curbs.MedianFrom - along, along - curbs.MedianTo), 0.0) * NoseTurn)
                            (paved, height, at) = (false, height + curbs.MedianLift + Kerb.Raised(m, curbs.MedianFrom > 0.0 && along < curbs.MedianFrom + Kerb.Nose || curbs.MedianTo < curbs.Length && along > curbs.MedianTo - Kerb.Nose), 2.0 + Math.Min(m - RoadSection.CurbWide, 1.5));
                        else
                        {
                            var side = LeftOf(part, t, p) ? curbs.Left : curbs.Right;
                            if (!paved)
                                height += side.Lift + curbs.Share(along) * Kerb.Raised(y, side.WalkTo > side.WalkFrom && y > side.WalkFrom - 0.1 && y < side.WalkTo + 0.1);
                            at = Kerb.Across(y, side);
                            if (paved && along >= curbs.DugFrom && along <= curbs.DugTo && (y > -Kerb.DugIn || curbs.Median > 0.0 && curbs.Median - r > -Kerb.DugIn))
                                height -= Kerb.Dug;
                        }
                    }

                    var k = sz * (Last + 1) + sx;
                    var lies = road.Curbs is not null;
                    // (Under two pavements: under the lower.)
                    if (paved && under[k] && s.On is 2 or 8)
                    {
                        s.Level = MathF.Min(s.Level, (float)height);
                        s.Distance = MathF.Min(s.Distance, (float)d);
                        continue;
                    }

                    if (s.On == 0 || s.On is 3 or 4 && height <= s.Level || (s.On is 2 or 8 && under[k] != paved && (lies || s.On == 8) ? paved : d < s.Distance))
                    {
                        s = new TrackbedSample { Level = (float)height, Distance = (float)d, On = (byte)(lies ? 8 : 2) };
                        (under[k], across[k]) = (paved, (float)at);
                    }
                }
        }

        // (The corners of curbed roads' junctions: the ground under their sidewalks, then under their pavement.)
        foreach (var patch in roads.Select(r => r.Patch).OfType<Patch>().OrderBy(q => q.Paved))
        {
            var near = patch.Paved ? LowUnder : LowRound;
            var past = patch.Open.Length > 1 ? RampedBeside : near;
            var (sx0, sx1) = (Math.Max((int)Math.Ceiling(patch.Ring.Min(p => p.X) - past - x0), 0), Math.Min((int)Math.Floor(patch.Ring.Max(p => p.X) + past - x0), Last));
            var (sz0, sz1) = (Math.Max((int)Math.Ceiling(patch.Ring.Min(p => p.Z) - past - z0), 0), Math.Min((int)Math.Floor(patch.Ring.Max(p => p.Z) + past - z0), Last));
            for (var sz = sz0; sz <= sz1; sz++)
                for (var sx = sx0; sx <= sx1; sx++)
                {
                    if (grid.Get(sx, sz) is { On: 1 or 5 or 6 or 7 })
                        continue;
                    var p = ((double)(x0 + sx), (double)(z0 + sz));
                    var (y, level) = (0.0, 0.0);
                    if (Outline.HeightAt(patch.Ring, patch.Triangles, p) is { } inside)
                        level = inside;
                    else
                    {
                        var (edge, t, _, distance) = Outline.Nearest(patch.Ring, p);
                        (y, level) = (distance, Outline.EdgeHeight(patch.Ring, edge, t));
                    }

                    if (y > past)
                        continue;
                    var k = sz * (Last + 1) + sx;
                    ref var s = ref grid.At(sx, sz, null);
                    if (y > near)
                    {
                        if (s.On is 2 or 8 && s.Distance <= Formation)
                        {
                            var (off, low, behind) = (RampedBeside, 0.0, false);
                            for (var e = 0; e + 1 < patch.Open.Length; e++)
                            {
                                var ((ax, ay, az), (bx, by, bz)) = (patch.Open[e], patch.Open[e + 1]);
                                var u = Math.Clamp(((p.Item1 - ax) * (bx - ax) + (p.Item2 - az) * (bz - az)) / Math.Max((bx - ax) * (bx - ax) + (bz - az) * (bz - az), 1e-9), 0.0, 1.0);
                                var (qx, qz) = (ax + (bx - ax) * u, az + (bz - az) * u);
                                if (Math.Sqrt((p.Item1 - qx) * (p.Item1 - qx) + (p.Item2 - qz) * (p.Item2 - qz)) is var d && d < off)
                                    (off, low, behind) = (d, ay + (by - ay) * u, WallLine.SideOf((ax, az), (bx, bz), p.Item1, p.Item2) * WallLine.SideOf((ax, az), (bx, bz), patch.Ring[0].X, patch.Ring[0].Z) < 0.0);
                            }

                            // (Behind the curb though within a driveway's shoulder: up by the curb, and grass.)
                            if (off < RampedBeside && under[k] && behind)
                            {
                                (s.Level, s.On, eased[k]) = ((float)(low + (s.Level - low) * off / RampedBeside), 8, true);
                                if (!slab[k])
                                    across[k] = (float)(2.0 + Math.Clamp(off - RoadSection.CurbWide, 0.0, 1.5));
                            }
                            else if (off < RampedBeside && !under[k] && s.On == 8)
                                {
                                // (Under a sidewalk, never up from where it's put for that.)
                                var to = (float)(low + (s.Level - low) * off / RampedBeside);
                                (s.Level, eased[k]) = (across[k] is > 1f and < 2f ? MathF.Min(s.Level, to) : to, true);
                            }
                        }

                        continue;
                    }

                    slab[k] |= !patch.Paved;
                    if (under[k] && !patch.Paved)
                        continue;
                    s = new TrackbedSample { Level = under[k] ? MathF.Min(s.Level, (float)level) : (float)level, Distance = 0f, On = 8 };
                    (under[k], across[k]) = (patch.Paved, patch.Paved ? -1f : 1.5f);
                }
        }

        // (A road without curbs running out through one's sidewalk, a driveway: the ground beside it no higher than the sidewalk ramped down to
        // it.)
        if (curbed)
            foreach (var road in roads.Where(r => r.Curbs is null && r.Patch is null))
            {
                var part = road.Part;
                var (sz0, rows) = Rows(part, road.HalfWidth + RampedBeside, x0, z0, Last);
                for (var sz = sz0; sz < sz0 + rows.Length; sz++)
                    for (var sx = rows[sz - sz0].X0; sx <= rows[sz - sz0].X1; sx++)
                    {
                        if (grid.Get(sx, sz).On != 8 || under[sz * (Last + 1) + sx] || eased[sz * (Last + 1) + sx])
                            continue;
                        var p = (x0 + sx, z0 + sz);
                        var t = part.NearestShare(p);
                        var (px, pz) = part.At(t);
                        var y = Math.Sqrt((p.Item1 - px) * (p.Item1 - px) + (p.Item2 - pz) * (p.Item2 - pz)) - (road.HalfAt(t) - road.Beyond);
                        if (y > RampedBeside || road.Bridged is not null && IsBridged(road.Bridged, t))
                            continue;
                        ref var s = ref grid.At(sx, sz, null);
                        var low = road.HeightAt(t);
                        s.Level = (float)(low + (s.Level - low) * Math.Clamp(y / RampedBeside, 0.0, 1.0));
                    }
            }

        // (A surface as a road: inside it, on its formation; outside, so far past its shoulders, at its edge's height there.)
        foreach (var area in areas)
        {
            var reach = area.Shoulder + Reach;
            var (sx0, sx1) = (Math.Max((int)Math.Ceiling(area.Ring.Min(p => p.X) - reach - x0), 0), Math.Min((int)Math.Floor(area.Ring.Max(p => p.X) + reach - x0), Last));
            var (sz0, sz1) = (Math.Max((int)Math.Ceiling(area.Ring.Min(p => p.Z) - reach - z0), 0), Math.Min((int)Math.Floor(area.Ring.Max(p => p.Z) + reach - z0), Last));
            for (var sz = sz0; sz <= sz1; sz++)
                for (var sx = sx0; sx <= sx1; sx++)
                {
                    var p = ((double)(x0 + sx), (double)(z0 + sz));
                    double d, level;
                    if (Outline.HeightAt(area.Ring, area.Triangles, p) is { } inside)
                        (d, level) = (0.0, inside);
                    else
                    {
                        var (edge, t, at, distance) = Outline.Nearest(area.Ring, p);
                        (d, level) = (Held(p, at, Math.Max(distance - area.Shoulder, 0.0) + Formation), Outline.EdgeHeight(area.Ring, edge, t));
                    }

                    if (d > Reach)
                        continue;
                    ref var s = ref grid.At(sx, sz, null);
                    if (s.On == 1 && s.Distance <= UnderTies || s.On == 6)
                        continue;
                    if (s.On == 5)
                        OverTunnel(ref s, sx, sz, level, d);
                    // (Over what's behind a street's curbs and sidewalks too: a house's walk or drive up to them.)
                    else if (s.On == 0 || d < s.Distance || d <= Formation && s.On == 8 && across[sz * (Last + 1) + sx] > 2f)
                        s = new TrackbedSample { Level = (float)level, Distance = (float)d, On = 2 };
                }
        }

        Opened(grid, roads, areas, x0, z0);

        // (A signal's pad, as a track's formation but never over one, or a road's or a surface's own bed; nor under a bridge or round a tunnel.)
        foreach (var pad in pads ?? [])
        {
            var bounds = pad.Bounds();
            var (sx0, sx1) = (Math.Max((int)Math.Ceiling(bounds.MinX - x0), 0), Math.Min((int)Math.Floor(bounds.MaxX - x0), Last));
            var (sz0, sz1) = (Math.Max((int)Math.Ceiling(bounds.MinZ - z0), 0), Math.Min((int)Math.Floor(bounds.MaxZ - z0), Last));
            for (var sz = sz0; sz <= sz1; sz++)
                for (var sx = sx0; sx <= sx1; sx++)
                {
                    if (grid.Get(sx, sz) is { On: > 0 } had && (had.On >= 3 || had.Distance <= Formation))
                        continue;
                    var p = ((double)(x0 + sx), (double)(z0 + sz));
                    var d = pad.DistanceTo(p);
                    if (d > Reach || (d = Held(p, pad.Middle, d)) > Reach)
                        continue;
                    ref var s = ref grid.At(sx, sz, null);
                    if (s.On == 0 || d < s.Distance)
                        s = new TrackbedSample { Level = (float)pad.Y, Distance = (float)d, On = 2 };
                }
        }

        // (And under a deck, nothing up through it: where the side of a cut beneath it would rise that high, it's kept below it.)
        foreach (var deck in decks ?? [])
        {
            var (sx0, sx1) = (Math.Max((int)Math.Ceiling(deck.Bounds.X0 - x0), 0), Math.Min((int)Math.Floor(deck.Bounds.X1 - x0), Last));
            var (sz0, sz1) = (Math.Max((int)Math.Ceiling(deck.Bounds.Z0 - z0), 0), Math.Min((int)Math.Floor(deck.Bounds.Z1 - z0), Last));
            for (var sz = sz0; sz <= sz1; sz++)
                for (var sx = sx0; sx <= sx1; sx++)
                {
                    if (grid.Get(sx, sz) is not { On: 1 or 2 or 8 } s || !deck.Contains((x0 + sx, z0 + sz)))
                        continue;
                    var most = deck.Height(x0 + sx, z0 + sz) - UnderBridge;
                    if (s.Level + Math.Max(s.Distance - Formation, 0.0) * CutSlope > most && s.Distance > Formation)
                        grid.At(sx, sz, null) = new TrackbedSample { Level = (float)most, Distance = (float)Formation, On = 3 };
                }
        }

        // (By a curbed road, where across its edge it is in its Distance, now it's no longer looked at as a distance.)
        if (curbed)
            for (var k = 0; k < across.Length; k++)
                if (grid.Get(k % (Last + 1), k / (Last + 1)) is { On: 8, Distance: <= (float)Formation })
                    grid.At(k % (Last + 1), k / (Last + 1), null).Distance = across[k];

        // (Over a tunnel, the highest it's cut down to put in its Distance, now it's no longer looked at as a distance.)
        foreach (var ((sx, sz), cap) in caps)
        {
            ref var s = ref grid.At(sx, sz, null);
            if (s.On == 5)
                s.Distance = cap.Cap;
        }

        // (By track climbing back from paved track, the ground filled in round it: marked now nothing more's laid over it.)
        foreach (var (sx, sz) in climbing)
        {
            ref var s = ref grid.At(sx, sz, null);
            if (s.On == 1)
                s.On = 7;
        }

        return grid;
    }

    /// The flat ground by roads that isn't under their pavement (a median, inside a junction's corners): how far it is from the nearest
    /// pavement put in its Distance, below zero, for what lies and grows on it (OffPavement); its height's as it was.
    private static void Opened(EditGrid<TrackbedSample> grid, List<Road> roads, List<Area> areas, double x0, double z0)
    {
        const int Last = TileEdits.HeightSamples - 1;
        static (double X0, double Z0, double X1, double Z1) Bounds(Road road)
        {
            // (Its middle's ends and three places between, out by its width and by what a curve swells between them.)
            var at = Enumerable.Range(0, 5).Select(k => road.Part.At(k / 4.0)).ToList();
            var out_ = road.HalfWidth + 4.0 + road.Part.Length * 0.1;
            return (at.Min(p => p.X) - out_, at.Min(p => p.Z) - out_, at.Max(p => p.X) + out_, at.Max(p => p.Z) + out_);
        }

        if (!roads.Exists(r => r.Inner > 0.0 || r.Fan is not null))
            return;
        var all = roads.Where(r => r.Patch is null && r.Curbs is null).Select(r => (Road: r, Bounds: Bounds(r))).ToList();
        foreach (var (road, box) in all)
        {
            if (road.Inner <= 0.0 && road.Fan is null)
                continue;
            var near = all.Where(o => o.Bounds.X0 <= box.X1 && o.Bounds.X1 >= box.X0 && o.Bounds.Z0 <= box.Z1 && o.Bounds.Z1 >= box.Z0).ToList();
            var beside = areas.Where(a => a.Ring.Length > 2 && a.Ring.Min(p => p.X) <= box.X1 && a.Ring.Max(p => p.X) >= box.X0 && a.Ring.Min(p => p.Z) <= box.Z1 && a.Ring.Max(p => p.Z) >= box.Z0).ToList();
            var (sz0, rows) = Rows(road.Part, road.HalfWidth, x0, z0, Last);
            for (var sz = sz0; sz < sz0 + rows.Length; sz++)
                for (var sx = rows[sz - sz0].X0; sx <= rows[sz - sz0].X1; sx++)
                {
                    if (grid.Get(sx, sz) is not { On: 2, Distance: >= 0f and <= (float)Formation } s)
                        continue;
                    var p = (X: x0 + sx, Z: z0 + sz);
                    var off = double.MaxValue;
                    foreach (var (other, b) in near)
                        if (off > 0.0 && p.X >= b.X0 && p.X <= b.X1 && p.Z >= b.Z0 && p.Z <= b.Z1 && other.OffPavement(p) is { } its)
                            off = Math.Min(off, its);
                    foreach (var area in beside)
                        if (off > 0.0)
                            off = Outline.HeightAt(area.Ring, area.Triangles, p) is not null ? 0.0 : Math.Min(off, Outline.Nearest(area.Ring, p).Distance);
                    if (off is > 0.05 and < double.MaxValue)
                        grid.At(sx, sz, null).Distance = -(float)off;
                }
        }
    }

    /// How far past a road's or a paved surface's pavement a sample is (On 2), under it less than 0.
    public static float PastPavement(TrackbedSample s) => s.Distance < 0f ? -s.Distance : s.Distance - (float)(Formation - Crossings.Shoulder);

    /// The samples beside track near a bridge's end (a place in samples), each with how near (1, beside it, to 0), the nearest of any.
    private static void NearEnd(Dictionary<(int X, int Z), double> nearEnd, EditGrid<TrackbedSample> grid, double x, double z)
    {
        const double Round = EndNear + EndEase;
        var (sx0, sx1) = (Math.Max((int)Math.Ceiling(x - Round), 0), Math.Min((int)Math.Floor(x + Round), TileEdits.HeightSamples - 1));
        var (sz0, sz1) = (Math.Max((int)Math.Ceiling(z - Round), 0), Math.Min((int)Math.Floor(z + Round), TileEdits.HeightSamples - 1));
        for (var sz = sz0; sz <= sz1; sz++)
            for (var sx = sx0; sx <= sx1; sx++)
            {
                if (grid.Get(sx, sz) is not { On: 1 } s || s.Distance <= Formation)
                    continue;
                var near = Math.Clamp((Round - Math.Sqrt((sx - x) * (sx - x) + (sz - z) * (sz - z))) / EndEase, 0.0, 1.0);
                if (near > nearEnd.GetValueOrDefault((sx, sz)))
                    nearEnd[(sx, sz)] = near;
            }
    }

    /// Whether a share of the way along a piece is over one of its bridges.
    private static bool IsBridged((double From, double To)[]? bridged, double t)
    {
        foreach (var (from, to) in bridged ?? [])
            if (t > from && t < to || t <= 0.0 && from <= 0.0 || t >= 1.0 && to >= 1.0)
                return true;
        return false;
    }

    /// Whether a place is straight across from a part's end (not past it): within a metre of square to it.
    private static bool Across(TrackPart part, double t, (double X, double Z) end, (double X, double Z) p)
    {
        var way = part.DirectionAt(t);
        return Math.Abs((p.X - end.X) * way.X + (p.Z - end.Z) * way.Z) < 1.0;
    }

    /// The samples of a tile (its north-west corner at x0, z0) that can be within reach of a part: the first row, and each row's first
    /// and last (first past last: none). The part taken in stretches of 10 m or so, so one running across the tile's corner to corner
    /// takes a band along it, not all the ground its ends span.
    private static (int Z0, (int X0, int X1)[] Rows) Rows(TrackPart part, double reach, double x0, double z0, int last)
    {
        var (minX, minZ, maxX, maxZ) = Bounds(part);
        var (sz0, sz1) = (Math.Max((int)Math.Ceiling(minZ - reach - z0), 0), Math.Min((int)Math.Floor(maxZ + reach - z0), last));
        if (sz1 < sz0 || maxX + reach < x0 || minX - reach > x0 + last)
            return (0, []);
        var rows = new (int X0, int X1)[sz1 - sz0 + 1];
        Array.Fill(rows, (int.MaxValue, int.MinValue));
        var steps = Steps(part);
        var margin = reach + Bulge(part, steps);
        var a = part.At(0.0);
        for (var k = 1; k <= steps; k++)
        {
            var b = part.At(k / (double)steps);
            var (from, to) = (Math.Max((int)Math.Ceiling(Math.Min(a.X, b.X) - margin - x0), 0), Math.Min((int)Math.Floor(Math.Max(a.X, b.X) + margin - x0), last));
            var (top, bottom) = (Math.Max((int)Math.Ceiling(Math.Min(a.Z, b.Z) - margin - z0), sz0), Math.Min((int)Math.Floor(Math.Max(a.Z, b.Z) + margin - z0), sz1));
            for (var z = top; z <= bottom; z++)
                rows[z - sz0] = (Math.Min(rows[z - sz0].X0, from), Math.Max(rows[z - sz0].X1, to));
            a = b;
        }

        return (sz0, rows);
    }

    /// What a tile's trackbed is worked out from (Build), as one number.
    public static int StampOf(List<Piece> pieces, List<Road> roads, List<Area> areas, List<WallLine>? walls = null, List<OutlineDeck>? decks = null,
        List<Pad>? pads = null)
    {
        var stamp = new HashCode();
        void Profile(SegmentProfile profile)
        {
            stamp.Add((profile.S0, profile.S1, profile.From0, profile.To0));
            foreach (var h in profile.Heights)
                stamp.Add(h);
        }

        foreach (var piece in pieces)
        {
            stamp.Add(piece.Part);
            Profile(piece.Profile);
            if (piece.Paved != Paving.None || piece.Near is not null)
                stamp.Add((piece.Paved != Paving.None, piece.Beyond, piece.Near));
            foreach (var bridged in piece.Bridged ?? [])
                stamp.Add(bridged);
            foreach (var bore in piece.Tunnels ?? [])
                stamp.Add(bore);
            foreach (var level in piece.Levels ?? [])
                stamp.Add(level);
            foreach (var f in piece.Follows ?? [])
            {
                stamp.Add((f.Points, f.Way, f.Start, f.Length, f.Turned, f.Until, f.Own));
                foreach (var (profile, length) in f.Straight)
                {
                    Profile(profile);
                    stamp.Add(length);
                }
            }
        }

        foreach (var road in roads)
        {
            stamp.Add((road.Part, road.HalfWidth));
            if (road.Curbs is not null)
                stamp.Add((road.Curbs, road.Beyond));
            if (road.Inner > 0.0)
                stamp.Add((road.Inner, road.Open));
            foreach (var point in road.Fan ?? [])
                stamp.Add(point);
            foreach (var corner in road.Patch?.Ring ?? [])
                stamp.Add((corner, road.Patch!.Paved));
            foreach (var open in road.Patch?.Open ?? [])
                stamp.Add(open);
            foreach (var h in road.Halves ?? [])
                stamp.Add(h);
            foreach (var bridged in road.Bridged ?? [])
                stamp.Add(bridged);
            foreach (var h in road.Heights)
                stamp.Add(h);
        }

        foreach (var area in areas)
        {
            stamp.Add(area.Shoulder);
            foreach (var corner in area.Ring)
                stamp.Add(corner);
        }

        foreach (var wall in walls ?? [])
            foreach (var point in wall.Cut)
                stamp.Add(point);
        foreach (var deck in decks ?? [])
            stamp.Add(deck.Stamp);
        foreach (var pad in pads ?? [])
            stamp.Add(pad);

        return stamp.ToHashCode();
    }

    /// Whether a piece of track comes within Reach of a route tile.
    public static bool Near(TrackPart part, Tile tile)
    {
        var (minX, minZ, maxX, maxZ) = Bounds(part);
        var (x0, z0) = (tile.I * Tiles.Size, -(tile.J + 1) * Tiles.Size);
        return maxX + Reach >= x0 && minX - Reach <= x0 + Tiles.Size && maxZ + Reach >= z0 && minZ - Reach <= z0 + Tiles.Size;
    }

    /// Whether a pad comes within its reach of a route tile.
    public static bool Near(Pad pad, Tile tile)
    {
        var (minX, minZ, maxX, maxZ) = pad.Bounds();
        var (x0, z0) = (tile.I * Tiles.Size, -(tile.J + 1) * Tiles.Size);
        // (And as much further as it can be run in to its track.)
        return maxX + Formation * 2.0 >= x0 && minX - Formation * 2.0 <= x0 + Tiles.Size && maxZ + Formation * 2.0 >= z0 && minZ - Formation * 2.0 <= z0 + Tiles.Size;
    }

    /// How many stretches of 10 m or so a part's taken in.
    private static int Steps(TrackPart part) => Math.Max(1, (int)Math.Ceiling(part.Length / 10.0));

    /// How far a part bulges past its points, taken in so many stretches: a curve by no more than its sagitta between them; a spiral by
    /// no more than its tightest end's.
    private static double Bulge(TrackPart part, int steps) => part.Curve ? part.Radius * (1.0 - Math.Cos(Math.Abs(part.Sweep) / steps * 0.5))
        : part.Spiral ? Math.Max(Math.Abs(part.K0), Math.Abs(part.K1)) * Math.Pow(part.Length / steps, 2.0) / 8.0 : 0.0;

    /// A part's bounds (its points every 10 m or so, and its ends).
    private static (double MinX, double MinZ, double MaxX, double MaxZ) Bounds(TrackPart part)
    {
        var steps = Steps(part);
        var (minX, minZ, maxX, maxZ) = (double.MaxValue, double.MaxValue, double.MinValue, double.MinValue);
        for (var k = 0; k <= steps; k++)
        {
            var (x, z) = part.At(k / (double)steps);
            (minX, minZ, maxX, maxZ) = (Math.Min(minX, x), Math.Min(minZ, z), Math.Max(maxX, x), Math.Max(maxZ, z));
        }

        var bulge = Bulge(part, steps);
        return (minX - bulge, minZ - bulge, maxX + bulge, maxZ + bulge);
    }
}
