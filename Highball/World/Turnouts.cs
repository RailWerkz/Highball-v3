using RailWerkz.Core.IO;

namespace Highball.World;

/// A turnout to build (TurnoutMesh), its track copied from the network: its frog number, which side its reverse route goes (Hand: +1 to
/// the straight's right, -1 to its left), the side its stand's on and whether it's controlled (a power machine, not a hand throw), and
/// its two routes as pieces of track from its points (each part turned to run away from them, its height with it: the reverse route's
/// the straight's through the turnout). A crossover's end: how far beside its track the other is, and how far along its middle is (its
/// ties and bed laid to there, across both tracks where they'd reach the other's), and how far short of its middle the other end takes
/// that track's plain ties and bed away (OtherTies, OtherBed; negative where not known): its own ties and bed run across it from there.
/// Another turnout facing it on its straight, near enough that their own track would overlap: how the two share it (TurnoutFacing).
/// Which way it's set is drawn apart (SwitchMeshes).
public sealed record TurnoutPlan(int Number, int Hand, Hand Stand, bool Controlled, List<Trackbed.Piece> Normal, List<Trackbed.Piece> Reverse,
    double Beside = 0.0, double Half = 0.0, TurnoutFacing? Facing = null, double OtherTies = -1.0, double OtherBed = -1.0)
{
    private List<(double U, double Along, double Out)>? _spread;

    /// How its reverse route runs out from its straight (TurnoutMesh.SpreadOf), worked out once: a lot of work, so shared with copies made
    /// of it (with), which only ever change its heights or how it's shared, never where its routes run.
    public List<(double U, double Along, double Out)> Spread => _spread ??= TurnoutMesh.SpreadOf(this);
}

/// Two turnouts facing each other on one straight (their points at its two ends), so near that each's own track (its long ties and bed)
/// would reach over the other's: the straight split between them (between their frogs), each laying its ties and bed only to the split
/// (Until, along its straight), and there its ties and bed reaching across the other's reverse route too, as one set of long switch ties
/// under both, with plates for its rails. The other's reverse route's middle, out from this one's straight toward this one's reverse
/// route's side (negative: the far side), every SampleStep along it from the points; from how far along its ties and its bed take the
/// other's route in (where the other's own would have); and whether the two go off to the same side (their inner rails one, split too).
public sealed record TurnoutFacing(double Until, double TiesFrom, double BedFrom, double[] Out, bool SameSide)
{
    public const double SampleStep = 0.5;

    /// The other's reverse route's middle out from the straight a distance along it.
    public double OutAt(double along)
    {
        var f = Math.Clamp(along / SampleStep, 0.0, Out.Length - 1.0);
        var k = Math.Min((int)f, Out.Length - 2);
        return k < 0 ? Out[0] : Out[k] + (Out[k + 1] - Out[k]) * (f - k);
    }
}

/// How far from its points a turnout's own track reaches along each route: past it each route's plain track takes over (its ties and
/// inner rail; its ballast from a little further, where the two routes' beds' tops no longer overlap); before it the turnout lays its own.
public readonly record struct TurnoutZone(double Normal, double Reverse, double BallastNormal, double BallastReverse);

/// A turnout's track, laid as a real one is (North American, of its frog number), in one plane: its reverse route at the straight's
/// height through it, its rails laid as v2 laid them. Its two outer rails are its routes' own. Its switch points (blades) pivot at
/// their heels, where the routes' rails are 14 cm apart: the one of the route it's set to closed against its stock rail, the other open,
/// Throw off it at its tip (the stretchers tie them, so they move together), each planed thin and low at its tip. Closure rails carry on
/// from the heels as wing rails past the frog, bent out a flangeway from the other route's gauge line, flared at their ends; the frog's
/// V, one piece between the gauge lines from where they meet till it's two rails wide, where each route's inner rail runs on alone. Guard rails opposite
/// the frog on both outer rails, their ends flared in. Switch ties under it all, each long enough for both routes, with a plate under every
/// rail turned square to it (a wide one under a guard rail and its rail together), until the routes are far enough apart for ties of
/// their own; and one bed of ballast under the lot, widening with them. At its points the stretchers and throw rod, and the stand
/// (a hand throw, or a power machine where it's controlled), on the two head-block ties run on out under it. The kits' parts are placed in the points' frame: x across (to the left looking from the
/// points), z along the way it faces, y up from the tie tops.
/// Which of a turnout's parts are built (TurnoutMesh.Build): its fixed track (into its tile's); its points (the switch points from tip
/// to heel, the stretchers, the throw rod), which move as it's thrown; or its stand, whose lever (or targets) turn as it's thrown.
public enum TurnoutParts { Fixed, Points, Stand }

public static class TurnoutMesh
{
    private const float RailCentre = 0.7548f, HeadWidth = 0.0746f, TieTop = 0.483f, RailFoot = TieTop + 0.016f, TieLength = 2.5908f;
    private const float TieSpacing = 0.495f, Flangeway = 0.0476f, GuardLength = 5f, Throw = 0.12f;


    /// The plate model's width across, and how much wider a guard rail's plate is (the guard rail and the flangeway between).
    private const float PlateWidth = 0.3556f, GuardPlate = HeadWidth + Flangeway;

    /// How far apart the routes' middles are where they get ties of their own (a tie's length, and a little).
    public const double Apart = TieLength + 0.3;

    private static readonly Lazy<Dictionary<string, ModelFile.Shape>> KitLeft = new(() => ModelFile.ReadParts(ContentPath.Get("Meshes/Track/switch_kit_l.glb")));
    private static readonly Lazy<Dictionary<string, ModelFile.Shape>> KitRight = new(() => ModelFile.ReadParts(ContentPath.Get("Meshes/Track/switch_kit_r.glb")));

    /// The stands (Tools/Models/blender/stands.py): a hand throw (manual) and a power switch machine (controlled), each part named for
    /// whether it turns with the points and its paint.
    private static readonly Lazy<Dictionary<string, ModelFile.Shape>> HandThrow = new(() => ModelFile.ReadParts(ContentPath.Get("Meshes/Track/hand_throw.glb")));
    private static readonly Lazy<Dictionary<string, ModelFile.Shape>> SwitchMachine = new(() => ModelFile.ReadParts(ContentPath.Get("Meshes/Track/switch_machine.glb")));

    /// A stand's painted texture (Content/Meshes/Track/Textures/hand_throw.png or switch_machine.png, its maps beside it: ModelMaps), if
    /// it has one: its parts are then placed with their own UVs and drawn with the models' pipeline (SwitchMeshes.DrawStands), else
    /// painted as they're named.
    public static string? StandTexture(bool controlled) => (controlled ? MachineTexture : HandTexture).Value;

    private static readonly Lazy<string?> HandTexture = new(() => TextureOf("hand_throw")), MachineTexture = new(() => TextureOf("switch_machine"));

    private static string? TextureOf(string model) => ContentPath.Get($"Meshes/Track/Textures/{model}.png") is var path && File.Exists(path) ? path : null;

    /// The paints a stand's parts are named for, in the track shader's order (track.frag's PaintColour).

    /// How far out from the near rail each stand's rod meets it (the hand throw's spindle, the machine's rod housing), and how far past
    /// that it reaches out (its plate, its feet): the two head-block ties at the points run on out under it to there.
    private const float HandThrowOut = 1.0548f, HandThrowReach = 0.5f, MachineOut = 1.1548f, MachineReach = 0.58f;

    /// The hand throw's lever's keepers (stands.py's keeper), on the ties a tie further on each side than the head-block ties: how far out
    /// from the spindle the block under the one before the points starts, and how far out it and the tie under the other reach.
    private const float KeeperFrom = 0.30f, KeeperReach = 0.62f;

    /// How far toward the track from a stand's rod point its rods' jaws take the rods (stands.py's JAW): the throw rod, and a machine's
    /// lock rod and point detector rod, each that far along the track from it (stands.py's LOCK_Z, DETECT_Z).
    private const float JawIn = 0.20f, LockAlong = 0.42f, DetectAlong = -0.42f;

    /// The hand throw's lever hub, out from its spindle and up (Tools/Models/blender/stands.py's HUB): the lever lies along the track from it, one
    /// way normal and turned half round about it to lie the other way, set reverse.
    private const float HubOut = 0.45f, HubUp = 0.14f;

    /// The hand throw's lever's turn about its hub, normal and reverse, in degrees: swing (about the way along the track, out from it
    /// toward up), yaw (about the vertical), roll (about the way out from the track).
    private static readonly float3 LeverNormal = new(0f, 0f, 160f), LeverReverse = new(0f, 0f, 6f);

    /// A place along a route (pieces from the points, end to end): where its middle is (x, z), the way it's going, and its height.
    private static ((double X, double Z) At, (double X, double Z) Way, double Height) Along(List<Trackbed.Piece> route, double s)
    {
        for (var k = 0; k < route.Count; k++)
        {
            var piece = route[k];
            var length = piece.Part.Length;
            if (s <= length || k == route.Count - 1)
            {
                var t = Math.Clamp(s / Math.Max(length, 1e-9), 0.0, 1.0);
                return (piece.Part.At(t), piece.Part.DirectionAt(t), piece.HeightAt(t));
            }

            s -= length;
        }

        return (default, (1.0, 0.0), 0.0);
    }

    private static double LengthOf(List<Trackbed.Piece> route) => route.Sum(p => p.Part.Length);

    /// The reverse route's middle sampled along it (every 10 cm): how far along the normal route the place square across from it is,
    /// and how far out from the normal route it is there, toward the reverse route's side (the normal route going on straight past
    /// its end; curving, for a wye's).
    public static List<(double U, double Along, double Out)> SpreadOf(TurnoutPlan plan)
    {
        var h = plan.Hand;
        var normalLength = LengthOf(plan.Normal);
        ((double X, double Z) At, (double X, double Z) Way) NormalAt(double d)
        {
            var (at, way, _) = Along(plan.Normal, Math.Min(d, normalLength));
            var past = Math.Max(0.0, d - normalLength);
            return ((at.X + way.X * past, at.Z + way.Z * past), way);
        }

        var samples = new List<(double, double, double)>();
        var length = LengthOf(plan.Reverse);
        var s = 0.0;
        for (var u = 0.0; u <= length; u += 0.1)
        {
            var (at, _, _) = Along(plan.Reverse, u);
            for (var k = 0; k < 3; k++)
            {
                var (on, way) = NormalAt(s);
                s = Math.Max(0.0, s + (at.X - on.X) * way.X + (at.Z - on.Z) * way.Z);
            }

            var (there, d) = NormalAt(s);
            samples.Add((u, s, h * ((at.X - there.X) * -d.Z + (at.Z - there.Z) * d.X)));
        }

        return samples;
    }

    /// How far along a turnout's reverse route is square across from a distance along its normal route.
    public static double ReverseAlong(TurnoutPlan plan, double along) => AtAlong(plan.Spread, along).U;

    /// The sample of the reverse route nearest a distance along the straight (the first at or past it).
    private static (double U, double Along, double Out) AtAlong(List<(double U, double Along, double Out)> spread, double along)
    {
        for (var k = 1; k < spread.Count; k++)
            if (spread[k].Along >= along)
            {
                var (a, b) = (spread[k - 1], spread[k]);
                var t = Math.Clamp((along - a.Along) / Math.Max(b.Along - a.Along, 1e-9), 0.0, 1.0);
                return (a.U + (b.U - a.U) * t, along, a.Out + (b.Out - a.Out) * t);
            }

        return spread.Count > 0 ? spread[^1] : (0.0, along, 0.0);
    }

    /// Where along a route the reverse route's middle first gets so far out, as (along the reverse route, along the straight).
    private static (double U, double Along) Where(List<(double U, double Along, double Out)> spread, double far)
    {
        for (var k = 0; k < spread.Count; k++)
            if (spread[k].Out >= far)
            {
                if (k == 0)
                    return (spread[0].U, spread[0].Along);
                // (Between the samples either side, where it gets that far.)
                var (a, b) = (spread[k - 1], spread[k]);
                var t = Math.Clamp((far - a.Out) / Math.Max(b.Out - a.Out, 1e-9), 0.0, 1.0);
                return (a.U + (b.U - a.U) * t, a.Along + (b.Along - a.Along) * t);
            }

        return spread.Count > 0 ? (spread[^1].U, spread[^1].Along) : (0.0, 0.0);
    }

    /// How far along each route the turnout's own track reaches: its timbers till the routes are a tie and a little apart, its bed till
    /// their own beds no longer overlap; and no further along either than its straight route runs (it stops at the next junction's
    /// points: a ladder's next turnout, whose own track takes over there), the reverse route's reach cut back with it to where it's
    /// square across from there, so neither route's own ties or ballast are left out where the turnout's don't reach.
    public static TurnoutZone Zone(TurnoutPlan plan)
    {
        var spread = plan.Spread;
        var (u, along) = Where(spread, Apart);
        var (bu, bAlong) = Where(spread, 2.0 * TrackMesh.Shoulder);
        var normal = LengthOf(plan.Normal);
        var uAtEnd = AtAlong(spread, normal).U;
        return new TurnoutZone(Math.Min(along, normal), along > normal ? Math.Min(u, uAtEnd) : u, Math.Min(bAlong, normal),
            bAlong > normal ? Math.Min(bu, uAtEnd) : bu);
    }

    /// How two turnouts facing each other on a straight so long (each's points at the other's end of it) share it, if their own track
    /// would overlap on it: split midway through the overlap, kept between their frogs (past each's wing rails) so neither's frog or guard
    /// rails are on the other's ties; none where they don't overlap, or their frogs are too close for a split between (a lapped turnout).
    public static (TurnoutFacing A, TurnoutFacing B)? Facing(TurnoutPlan a, TurnoutPlan b, double apart)
    {
        var (za, zb) = (Zone(a), Zone(b));
        if (za.Normal + zb.Normal <= apart && za.BallastNormal + zb.BallastNormal <= apart)
            return null;
        var (sa, sb) = (a.Spread, b.Spread);
        var (lo, hi) = (Where(sa, 2.0 * RailCentre).Along + FrogClear, apart - Where(sb, 2.0 * RailCentre).Along - FrogClear);
        if (hi <= lo)
            return null;
        var split = Math.Clamp((apart - zb.Normal + za.Normal) * 0.5, lo, hi);
        var same = a.Hand * b.Hand < 0;
        TurnoutFacing Of(TurnoutPlan me, List<(double U, double Along, double Out)> other, int otherHand, TurnoutZone zone, double until)
        {
            var count = (int)Math.Ceiling(until / TurnoutFacing.SampleStep) + 2;
            var outs = new double[count];
            for (var k = 0; k < count; k++)
                outs[k] = -me.Hand * otherHand * AtAlong(other, apart - k * TurnoutFacing.SampleStep).Out;
            return new TurnoutFacing(until, apart - zone.Normal, apart - zone.BallastNormal, outs, same);
        }

        return (Of(a, sb, b.Hand, zb, split), Of(b, sa, a.Hand, za, apart - split));
    }

    /// How far past a frog a split between two facing turnouts is kept (its wing rails and guard rails, and a little).
    private const double FrogClear = 4.0;

    /// Where a turnout's stand is (the route's metres, on the head-block ties' tops), and the way out from the track it faces.
    public static ((double X, double Y, double Z) At, (double X, double Z) Outward) StandOf(TurnoutPlan plan)
    {
        var (rodAt, rodWay, rodHeight) = Along(plan.Normal, TieSpacing);
        var across = plan.Stand == Hand.Right ? 1.0 : -1.0;
        var out_ = across * (RailCentre + (plan.Controlled ? MachineOut : HandThrowOut));
        var at = (rodAt.X - rodWay.Z * out_, rodHeight + TieTop, rodAt.Z + rodWay.X * out_);
        return (at, across > 0.0 ? (-rodWay.X, -rodWay.Z) : rodWay);
    }

    /// A turnout's parts added to a mesh (its origin's place in the route's metres; the number that picks the ballast's variant): its
    /// fixed track (a tile's), or its points or its stand as they are so far from set straight (opened: 0) to set reverse (1).
    public static void Build(TurnoutPlan plan, double x0, double z0, List<TrackVertex> vertices, List<uint> indices, List<TieInstance> timbers,
        List<TieInstance> plates, float ballastSeed, TurnoutParts parts = TurnoutParts.Fixed, float opened = 0f)
    {
        var spread = plan.Spread;
        var h = plan.Hand;
        var zone = Zone(plan);
        var frog = Where(spread, 2.0 * RailCentre);
        float3 Local((double X, double Z) p, double y) => new((float)(p.X - x0), (float)y, (float)(p.Z - z0));
        static float3 Right((double X, double Z) d) => new((float)-d.Z, 0f, (float)d.X);
        double OutAt(double along) => AtAlong(spread, along).Out;

        // The rails through it, as v2 laid them (Turnout and NetworkMeshes.TurnoutRails there). Across: the way from a route's middle to
        // its rail on the reverse route's side (h on the straight, -h on the reverse route). How far apart the routes' middles are: at
        // a distance along the straight, and at one along the reverse route (measured square to the straight from it).
        const float Inset = 0.07f, HeelSpread = 0.14f, FrogPoint = 0.0127f, WingPast = 1.5f;
        const float HeadHalf = HeadWidth * 0.5f, Gauge = 2f * (RailCentre - HeadHalf), GuardOffset = HeadWidth + Flangeway;
        var bladeLength = Math.Clamp(Math.Sqrt(2.0 * JunctionGeometry.RadiusOf(plan.Number) * HeelSpread), 3.0, 16.0);
        double SpreadOn(double s) => OutAt(s);
        double SpreadOff(double u) => spread[Math.Clamp((int)Math.Round(u / 0.1), 0, spread.Count - 1)].Out;
        var (fn, fr) = (frog.Along, frog.U);

        // A rail along a route from one distance to another (rings so far apart), set across it by an offset to the route's right and
        // given a section: so much of its width, moved across so much (planed to one side), so much of its height.
        void Rail(List<Trackbed.Piece> route, double from, double to, double step, Func<double, double> offset, Func<double, (float Thin, float Shift, float Low)> section)
        {
            if (to - from < 0.02)
                return;
            var rings = new List<(float3 Centre, float3 Side, float Along, float Scale, float Shift, float Low)>();
            var steps = Math.Max(2, (int)Math.Ceiling((to - from) / step) + 1);
            for (var k = 0; k < steps; k++)
            {
                var r = from + (to - from) * k / (steps - 1);
                var (at, way, height) = Along(route, r);
                var right = Right(way);
                var (thin, shift, low) = section(r);
                rings.Add((Local(at, height + RailFoot) + right * (float)offset(r), right, (float)r, thin, shift, low));
            }

            TrackMesh.ExtrudeRail(vertices, indices, rings);
        }

        static (float, float, float) Whole(double _) => (1f, 0f, 1f);

        // Each switch point (blade) pivots at its heel, swinging Throw at its tip: the straight route's inside the reverse route's stock
        // rail, closed against it set straight; the reverse route's inside the straight's stock rail, closed set reverse. Planed thin
        // and low at its tip, its back kept to its stock rail; the whole rail at its heel.
        (float, float, float) Blade(double s, float away)
        {
            var t = (float)Math.Clamp(s / bladeLength, 0.0, 1.0);
            var thin = 0.3f + 0.7f * MathF.Sqrt(t);
            return (thin, away * HeadHalf * (1f - thin), 0.82f + 0.18f * t);
        }

        double Swing(double s, float opened) => RailCentre - (Inset + Throw * opened) * (1.0 - s / bladeLength);
        var (straightOpen, reverseOpen) = (opened, 1f - opened);
        var standAcross = plan.Stand == Hand.Right ? 1f : -1f;
        var kit = plan.Stand == Hand.Left ? KitLeft.Value : KitRight.Value;

        // Each inner rail is two whole pieces, so no two meet end to end (where their ends would show). The first: from its tip a
        // switch point to its heel, then on as a closure rail and past the crossing as a wing rail (where its gauge face comes within a
        // flangeway of the other route's gauge line it follows that line a flangeway off, flaring away at its end).
        static double WingOut(double spread, double past) => Math.Max(0.0, spread - Gauge + Flangeway) + 0.03 * Math.Pow(Math.Max(0.0, past - 1.0) / 0.5, 2.0);
        // (Its points, tip to heel, apart from the rest: at the heel a point's where it is however it's thrown, so the two meet.)
        var (railFrom, railTo) = parts == TurnoutParts.Points ? (0.0, bladeLength) : (bladeLength, double.MaxValue);
        if (parts != TurnoutParts.Stand)
        {
            Rail(plan.Normal, railFrom, Math.Min(railTo, fn + WingPast), 0.25,
                s => h * (s < bladeLength ? Swing(s, straightOpen) : RailCentre + WingOut(SpreadOn(s), s - fn)), s => s < bladeLength ? Blade(s, h) : Whole(s));
            Rail(plan.Reverse, railFrom, Math.Min(railTo, fr + WingPast), 0.25,
                u => -h * (u < bladeLength ? Swing(u, reverseOpen) : RailCentre + WingOut(SpreadOff(u), u - fr)), u => u < bladeLength ? Blade(u, -h) : Whole(u));
        }

        if (parts == TurnoutParts.Fixed)
        {
            // The second: from where the gauge lines are the point's width apart, its half of the frog's V (planed on its back to the
            // middle between the gauge lines, the other route's half meeting it back to back), widening to the whole rail as they part,
            // and on as its route's inner rail to the turnout's end.
            (float, float, float) Half(double spread, float keep)
            {
                var k = (float)Math.Clamp((spread - Gauge) / (2.0 * HeadWidth), 0.05, 1.0);
                return (k, keep * HeadHalf * (1f - k), 1f);
            }

            var pointOn = bladeLength;
            while (pointOn < fn && SpreadOn(pointOn) < Gauge + FrogPoint)
                pointOn += 0.05;
            var pointOff = bladeLength;
            while (pointOff < fr && SpreadOff(pointOff) < Gauge + FrogPoint)
                pointOff += 0.05;
            Rail(plan.Normal, pointOn, plan.Facing is { SameSide: true } same ? Math.Min(zone.Normal, same.Until) : zone.Normal, 0.2, _ => h * RailCentre,
                s => Half(SpreadOn(s), -h));
            Rail(plan.Reverse, pointOff, zone.Reverse, 0.2, _ => -h * RailCentre, u => Half(SpreadOff(u), h));

            // A guard rail inside each route's outer rail facing the frog, a flangeway off it, a little lower, its ends flared in.
            const double GuardHalf = GuardLength * 0.5;
            static double GuardFlare(double s, double centre) => 0.05 * Math.Max(0.0, (Math.Abs(s - centre) - (GuardHalf - 0.6)) / 0.6);
            Rail(plan.Normal, fn - GuardHalf, fn + GuardHalf, 0.3, s => -h * (RailCentre - GuardOffset - GuardFlare(s, fn)), _ => (1f, 0f, 0.92f));
            Rail(plan.Reverse, fr - GuardHalf, fr + GuardHalf, 0.3, u => h * (RailCentre - GuardOffset - GuardFlare(u, fr)), _ => (1f, 0f, 0.92f));

            // Switch ties, square to the straight, each from its far end to past the reverse route's, until the routes part; a plate under
            // each rail on each, turned square to its rail, set where the rail crosses the tie (one where two are too close for both; a
            // guard rail's and its rail's one wide plate).
            // (A crossover's ends lay their ties to its middle, each running on under the other track too where they'd reach it: long ties
            // under both, as one, with plates for its rails; that track's own ties are left out there.)
            // (A turnout facing it on its straight: its ties to the split between them, reaching under the other's reverse route too.)
            var facing = plan.Facing;
            var tiesTo = Math.Min(plan.Beside > 0.0 ? plan.Half : zone.Normal, facing?.Until ?? double.MaxValue);
            for (var k = 0; (k + 0.5) * TieSpacing < tiesTo; k++)
            {
                var s = (k + 0.5) * TieSpacing;
                var (at, way, height) = Along(plan.Normal, s);
                var right = Right(way);
                var (u, _, out_) = AtAlong(spread, s);
                var reverseWay = Along(plan.Reverse, u).Way;
                var slant = (float)Math.Max(reverseWay.X * way.X + reverseWay.Z * way.Z, 0.5);
                var top = Local(at, height + TieTop);
                // (From past one route to past the other, across; the first two, the head-block ties, on out under the stand on its side.)
                // (Under both from where the other end's taken that track's own ties away: so none's left out, nor doubled.)
                var both = plan.Beside > 0.0 && (plan.OtherTies >= 0.0 ? s >= plan.Half - plan.OtherTies : out_ >= plan.Beside - Apart);
                var (near, far) = (-h * TieLength * 0.5f, h * ((float)(both ? plan.Beside : out_) + TieLength * 0.5f));
                var (low, high) = (MathF.Min(near, far), MathF.Max(near, far));
                var other = facing is not null && s >= facing.TiesFrom ? (float?)facing.OutAt(s) : null;
                if (other is { } o)
                    (low, high) = (MathF.Min(low, MathF.Min(h * (o - TieLength * 0.5f), h * (o + TieLength * 0.5f))),
                        MathF.Max(high, MathF.Max(h * (o - TieLength * 0.5f), h * (o + TieLength * 0.5f))));
                // (A hand throw's lever's keeper on the next tie past them, the side it lies normal or reverse: that one too.)
                if (k < 2 || (k == 2 && !plan.Controlled))
                {
                    var reach = RailCentre + (plan.Controlled ? MachineOut + MachineReach : HandThrowOut + (k < 2 ? HandThrowReach : KeeperReach));
                    (low, high) = standAcross > 0f ? (low, MathF.Max(high, reach)) : (MathF.Min(low, -reach), high);
                }
                timbers.Add(TieInstance.At(top + right * ((low + high) * 0.5f), way, (high - low) / TieLength));

                var normalGuard = Math.Abs(s - fn) <= GuardLength * 0.5;
                var reverseGuard = Math.Abs(u - fr) <= GuardLength * 0.5;
                var rails = new List<(float Lateral, (double X, double Z) Way, float Wide, float Toward)>
                {
                    (-h * RailCentre, way, normalGuard ? GuardPlate : 0f, h),
                    (h * RailCentre, way, 0f, 0f),
                    (h * ((float)out_ - RailCentre / slant), reverseWay, 0f, 0f),
                    (h * ((float)out_ + RailCentre / slant), reverseWay, reverseGuard ? GuardPlate : 0f, -h),
                };
                if (both)
                    rails.AddRange([(h * ((float)plan.Beside - RailCentre), way, 0f, 0f), (h * ((float)plan.Beside + RailCentre), way, 0f, 0f)]);
                if (other is { } across)
                    rails.AddRange([(h * (across - RailCentre), way, 0f, 0f), (h * (across + RailCentre), way, 0f, 0f)]);
                var placed = new List<float>();
                foreach (var (lateral, railWay, wide, toward) in rails)
                {
                    if (!placed.TrueForAll(p => MathF.Abs(p - lateral) > 0.3f))
                        continue;
                    placed.Add(lateral);
                    // (Its x runs to the left of its rail's way: a wide one's widened toward the guard rail, so its middle moves half that.)
                    var at3 = top + right * (lateral + toward * wide * 0.5f);
                    plates.Add(TieInstance.At(at3, railWay, (PlateWidth + wide) / PlateWidth));
                }
            }

            // (The other keeper's, before the points, where the turnout has no tie of its own: a short block of one under it, as far before
            // them as that tie would be.)
            if (!plan.Controlled)
            {
                var (at, way, height) = Along(plan.Normal, 0.0);
                var top = Local((at.X - way.X * TieSpacing * 0.5, at.Z - way.Z * TieSpacing * 0.5), height + TieTop);
                var (from, to) = (RailCentre + HandThrowOut + KeeperFrom, RailCentre + HandThrowOut + KeeperReach);
                timbers.Add(TieInstance.At(top + Right(way) * (standAcross * (from + to) * 0.5f), way, (to - from) / TieLength));
            }

            // One bed of ballast under the turnout, along the straight, from the far side of it to past the reverse route's, widening as they
            // part, till their own beds' tops no longer overlap (from there each meets the other in a valley): its top level with the tie
            // tops' crib, its sides sloping 1 in 2 to the formation. Its top in two halves, split midway between the routes, each textured
            // across from its own track (the straight's along, on its run as its plain track is, so the two meet).
            {
                var (shoulder, crib) = (TrackMesh.Shoulder, TrackMesh.Crib);
                var straight = plan.Normal[0].Profile;
                var runSpacing = straight.Run.Length / Math.Max(1.0, Math.Round(straight.Run.Length / TieSpacing));
                double AlongRun(double s) => (straight.S0 + Math.Sign(straight.S1 - straight.S0) * s) * (TieSpacing / runSpacing);
                // (A crossover's end's to its middle, as wide as both tracks where it'd reach the other's bed (that one's let down there): it
                // widens at one section, exactly where its top's edge meets the other track's, as that one's bed ends. There the two together
                // are the wide bed's shape, so it widens with nothing to cut through.)
                var rings = new List<(float3 Centre, float3 Right, float Along, float Out, bool Wide, float Near)>();
                // (A turnout facing it: its bed all the way to the split, so the two meet there, its own reverse route left out past where
                // that one's own bed takes it (zone.BallastNormal), the other's taken in from where its own would have; each a step, two
                // sections at one place, as the other's bed ends or starts there.)
                var bedTo = facing is not null ? facing.Until : plan.Beside > 0.0 ? plan.Half : zone.BallastNormal;
                var widens = plan.Beside <= 0.0 ? double.MaxValue
                    : plan.OtherBed >= 0.0 ? plan.Half - plan.OtherBed : Where(spread, plan.Beside - 2.0 * shoulder).Along;
                if (widens >= bedTo)
                    widens = double.MaxValue;
                void Ring(double s, bool wide, bool own = true, bool other = false)
                {
                    var (at, way, height) = Along(plan.Normal, s);
                    // (A facing turnout's reverse route taken in: out past it on its side, its own bed's edge.)
                    var o = other ? (float)facing!.OutAt(s) : 0f;
                    rings.Add((Local(at, height), Right(way), (float)AlongRun(s), MathF.Max(own ? (float)OutAt(s) : 0f, o), wide, MathF.Min(o, 0f)));
                }

                var (ownTo, otherFrom) = facing is not null ? (zone.BallastNormal, facing.BedFrom) : (double.MaxValue, double.MaxValue);
                var steps = Math.Max(2, (int)Math.Ceiling(bedTo / 0.5) + 1);
                for (var k = 0; k < steps; k++)
                {
                    var (s, next) = (bedTo * k / (steps - 1), bedTo * (k + 1) / (steps - 1));
                    Ring(s, s > widens, s <= ownTo, s >= otherFrom);
                    if (s < widens && next > widens)
                    {
                        Ring(widens, false);
                        Ring(widens, true);
                    }
                    foreach (var step in new[] { ownTo, otherFrom }.Where(t => s < t && next > t).Order())
                    {
                        Ring(step, false, step <= ownTo, step > otherFrom);
                        Ring(step, false, step < ownTo, step >= otherFrom);
                    }
                }

                // (Across, toward the reverse route's side: the far toe, the far shoulder, midway, the near shoulder past the reverse
                // route, its toe; and which track each edge is textured from, 0 the straight, 1 the reverse route.)
                // (Its corners rounded and shaded smooth, as plain track's bed is: TrackMesh.RoundBallast.)
                float Far(float out_, bool wide) => wide ? (float)plan.Beside : out_;
                float2[] Profile(float out_, bool wide, float nearOut)
                {
                    var far = Far(out_, wide);
                    var near = nearOut - shoulder;
                    return TrackMesh.RoundBallast(
                        [new(near - crib * 2f, 0f), new(near, crib), new(far * 0.5f, crib), new(far + shoulder, crib), new(far + shoulder + crib * 2f, 0f)],
                        TrackMesh.Spill);
                }
                static float2 EdgeNormal(float2 a, float2 b)
                {
                    var (dl, dy) = (b.X - a.X, b.Y - a.Y);
                    var length = MathF.Max(MathF.Sqrt(dl * dl + dy * dy), 1e-5f);
                    return new float2(-dy / length, dl / length);
                }

                // (On the ground: its toes and spill blending into it, as plain track's do: TrackMesh.GroundBed, ToeCode.)
                var seed = ballastSeed + TrackMesh.GroundBed;
                var sections = rings.Select(r => Profile(r.Out, r.Wide, r.Near)).ToList();
                var normals = sections.Select(p => TrackMesh.PointNormals(p, EdgeNormal)).ToList();
                for (var e = 0; e + 1 < sections[0].Length; e++)
                {
                    var first = (uint)vertices.Count;
                    for (var r = 0; r < rings.Count; r++)
                    {
                        var (centre, right, along, out_, wide, _) = rings[r];
                        var (profile, normal) = (sections[r], normals[r]);
                        var (a, b) = (profile[e], profile[e + 1]);
                        // (Textured across from the straight up to midway between the routes, from the reverse route (or the other track) past it.)
                        var far = Far(out_, wide);
                        var from = a.X + b.X > far ? far : 0f;
                        vertices.Add(new TrackVertex(centre + right * (h * a.X) + new float3(0f, a.Y, 0f), right * (h * normal[e].X) + new float3(0f, normal[e].Y, 0f),
                            new float2(along, h * (a.X - from)), new float2(TrackMesh.ToeCode(profile, a.X), seed)));
                        vertices.Add(new TrackVertex(centre + right * (h * b.X) + new float3(0f, b.Y, 0f), right * (h * normal[e + 1].X) + new float3(0f, normal[e + 1].Y, 0f),
                            new float2(along, h * (b.X - from)), new float2(TrackMesh.ToeCode(profile, b.X), seed)));
                    }

                    for (var r = 0; r + 1 < rings.Count; r++)
                    {
                        var i = first + (uint)r * 2;
                        TrackMesh.Quad(vertices, indices, i, i + 1, i + 3, i + 2);
                    }
                }
            }

            // The frog casting, as v2 fitted it: its length (the model's -z) along the line between the two routes from the frog, its width
            // (x, -1 to 1) as far as the rails on it have parted there, and a little more.
            if (kit.TryGetValue("FrogCasting", out var casting))
            {
                const float Edge = 0.16f;
                var first = (uint)vertices.Count;
                for (var k = 0; k < casting.Positions.Length; k++)
                {
                    var (p, n) = (casting.Positions[k], casting.Normals[k]);
                    var l = -p.Z;
                    var (an, wn, hn) = Along(plan.Normal, fn + l);
                    var (ar, wr, _) = Along(plan.Reverse, fr + l);
                    var (rn, rr) = (Right(wn), Right(wr));
                    var a = Local(an, hn + TieTop) + rn * (h * RailCentre);
                    var b2 = Local(ar, hn + TieTop) + rr * (-h * RailCentre);
                    var sum = rn + rr;
                    var across = sum * (1f / MathF.Max(MathF.Sqrt(sum.X * sum.X + sum.Z * sum.Z), 1e-3f));
                    var forward = new float3(across.Z, 0f, -across.X);
                    var d = a - b2;
                    var width = Edge + MathF.Sqrt(d.X * d.X + d.Z * d.Z) * 0.5f;
                    var normal = across * n.X + new float3(0f, n.Y, 0f) - forward * n.Z;
                    vertices.Add(new TrackVertex((a + b2) * 0.5f + across * (p.X * width) + new float3(0f, p.Y, 0f), normal, new float2(p.X * width, l),
                        new float2(2f, 0.5f)));
                }

                indices.AddRange(casting.Indices.Select(i => first + i));
            }
        }

        // At the points, as v2 fitted them: each stretcher from one switch point to the other where they are (so it moves with them), the
        // throw rod from the stand to the switch point on its side, and the stand beside the first stretcher on its side.
        {
            const float Rod = TieSpacing, Second = 1.5f;
            float3 BladeAt(List<Trackbed.Piece> route, double s, float across, float opened)
            {
                var (at, way, height) = Along(route, s);
                return Local(at, height + TieTop) + Right(way) * (across * (float)Swing(s, opened));
            }

            if (parts == TurnoutParts.Points && kit.TryGetValue("Stretcher", out var stretcher))
                foreach (var z in (ReadOnlySpan<float>)[Rod, Second])
                    Bar(vertices, indices, stretcher, BladeAt(plan.Normal, z, h, straightOpen), BladeAt(plan.Reverse, z, -h, reverseOpen));
            var (stand, outward) = StandOf(plan);
            var standPoint = Local((stand.X, stand.Z), stand.Y);
            // (Each rod from its jaw on the stand, toward the track from its rod point; a machine's lock rod and point detector rod beside
            // the throw rod, each to the switch point on its side as far along.)
            var (forward, left) = (new float3((float)outward.X, 0f, (float)outward.Z), new float3((float)outward.Z, 0f, (float)-outward.X));
            var rodWay = Along(plan.Normal, Rod).Way;
            var alongOf = forward.X * (float)rodWay.X + forward.Z * (float)rodWay.Z;
            if (parts == TurnoutParts.Points && kit.TryGetValue("ThrowRod", out var rod))
                foreach (var z in plan.Controlled ? (ReadOnlySpan<float>)[0f, LockAlong, DetectAlong] : [0f])
                    Bar(vertices, indices, rod, standPoint - left * JawIn + forward * z,
                        standAcross == h ? BladeAt(plan.Normal, Rod + alongOf * z, h, straightOpen) : BladeAt(plan.Reverse, Rod + alongOf * z, -h, reverseOpen));

            // The stand, on the head-block ties, out from the track (its model's x away from the track: turned to face out on its side),
            // its parts painted as they're named (or with their own UVs, a painted stand's: StandTexture); as it's thrown, a hand throw's targets turned (a quarter, set reverse) and its lever
            // swung up and over about its hub.
            if (parts == TurnoutParts.Stand)
            {
                var lever = new float3(LeverNormal.X + (LeverReverse.X - LeverNormal.X) * opened, LeverNormal.Y + (LeverReverse.Y - LeverNormal.Y) * opened,
                    LeverNormal.Z + (LeverReverse.Z - LeverNormal.Z) * opened);
                var painted = StandTexture(plan.Controlled) is not null;
                foreach (var (name, part) in plan.Controlled ? SwitchMachine.Value : HandThrow.Value)
                {
                    var words = name.Split('_');
                    var paint = words.Length > 1 ? Array.IndexOf(TrackMesh.Paints, words[1]) : 0;
                    var moved = words[0] != "Moving" ? part : name.Contains("Lever") ? Swung(part, lever) : Turned(part, Math.PI * 0.5 * opened);
                    if (painted)
                        Place(vertices, indices, moved, standPoint, outward, 1f, 0, 0f, 1f, false, 0f);
                    else
                        Place(vertices, indices, moved, standPoint, outward, 1f, 5, 0f, 1f, false, TrackMesh.PaintNumber(Math.Max(paint, 0)));
                }
            }
        }
    }

    /// A bar of a kit (its x from -1 to 1) stretched from one place to another, its z square to it, y up.
    private static void Bar(List<TrackVertex> vertices, List<uint> indices, ModelFile.Shape shape, float3 a, float3 b)
    {
        var d = b - a;
        var half = MathF.Sqrt(d.X * d.X + d.Z * d.Z) * 0.5f;
        var across = new float3(d.X, 0f, d.Z) * (1f / MathF.Max(half * 2f, 1e-4f));
        var forward = new float3(-across.Z, 0f, across.X);
        var middle = (a + b) * 0.5f;
        var first = (uint)vertices.Count;
        for (var k = 0; k < shape.Positions.Length; k++)
        {
            var (p, n) = (shape.Positions[k], shape.Normals[k]);
            var normal = across * n.X + new float3(0f, n.Y, 0f) + forward * n.Z;
            vertices.Add(new TrackVertex(middle + across * (p.X * half) + new float3(0f, p.Y, 0f) + forward * p.Z, normal, new float2(p.X * half, p.Z),
                new float2(2f, 0.5f)));
        }

        indices.AddRange(shape.Indices.Select(i => first + i));
    }

    /// A model turned about its origin (round its y, clockwise seen from above by an angle in radians).
    private static ModelFile.Shape Turned(ModelFile.Shape shape, double angle)
    {
        if (angle == 0.0)
            return shape;
        var (c, s) = ((float)Math.Cos(angle), (float)Math.Sin(angle));
        float3 Turn(float3 p) => new(p.X * c - p.Z * s, p.Y, p.X * s + p.Z * c);
        return shape with { Positions = [.. shape.Positions.Select(Turn)], Normals = [.. shape.Normals.Select(Turn)] };
    }

    /// The hand throw's lever turned about its hub by degrees: swung about the way along the track (out toward up), rolled about the
    /// way out from it, then yawed about the vertical.
    private static ModelFile.Shape Swung(ModelFile.Shape shape, float3 degrees)
    {
        if (degrees.X == 0f && degrees.Y == 0f && degrees.Z == 0f)
            return shape;
        var (swing, yaw, roll) = (degrees.X * MathF.PI / 180f, degrees.Y * MathF.PI / 180f, degrees.Z * MathF.PI / 180f);
        var (cs, ss, cy, sy, cr, sr) = (MathF.Cos(swing), MathF.Sin(swing), MathF.Cos(yaw), MathF.Sin(yaw), MathF.Cos(roll), MathF.Sin(roll));
        float3 Turn(float3 p)
        {
            var (x, y, z) = (p.X * cs - p.Y * ss, p.X * ss + p.Y * cs, p.Z);
            (y, z) = (y * cr - z * sr, y * sr + z * cr);
            return new float3(x * cy + z * sy, y, -x * sy + z * cy);
        }

        var hub = new float3(HubOut, HubUp, 0f);
        return shape with { Positions = [.. shape.Positions.Select(p => Turn(p - hub) + hub)], Normals = [.. shape.Normals.Select(Turn)] };
    }

    /// A model placed: its origin at a place, its z along a way, its x across to the left (sized by across, moved by shift), y up; of a
    /// category (TrackMesh's: 1 sleepers, 2 base plate, 5 painted, its paint the number given). Its texture where its own says, or (box)
    /// laid on in metres by where each corner is, from the side it faces most (the kits' parts have none of their own).
    private static void Place(List<TrackVertex> vertices, List<uint> indices, ModelFile.Shape shape, float3 at, (double X, double Z) way, float across,
        int category, float shift, float along = 1f, bool box = false, float number = 0.5f)
    {
        var forward = new float3((float)way.X, 0f, (float)way.Z);
        var left = new float3((float)way.Z, 0f, (float)-way.X);
        var first = (uint)vertices.Count;
        var material = new float2(category, number);
        for (var k = 0; k < shape.Positions.Length; k++)
        {
            var (p, n) = (shape.Positions[k], shape.Normals[k]);
            var position = at + left * (p.X * across + shift) + new float3(0f, p.Y, 0f) + forward * (p.Z * along);
            var normal = left * (n.X / across) + new float3(0f, n.Y, 0f) + forward * (n.Z / along);
            var length = MathF.Sqrt(normal.X * normal.X + normal.Y * normal.Y + normal.Z * normal.Z);
            var (x, z) = (p.X * across + shift, p.Z * along);
            var uv = box ? TrackMesh.BoxUv(new float3(x, p.Y, z), n) : shape.Uvs[k];
            vertices.Add(new TrackVertex(position, normal * (1f / MathF.Max(length, 1e-6f)), uv, material));
        }

        indices.AddRange(shape.Indices.Select(i => first + i));
    }
}
