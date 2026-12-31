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
    /// Whether its hand throw's the high stand (TrackJunction.HighStand), and which stand's drawn.
    public bool High { get; init; }

    /// Whether the tie before its points is its own too (the plain track's there left out), long enough for a low stand's lever's keeper.
    public bool TieBefore { get; init; }
    public StandKind Throws => Controlled ? StandKind.Machine : High ? StandKind.High : StandKind.Low;

    private List<(double U, double Along, double Out)>? _spread;

    /// How its reverse route runs out from its straight (TurnoutMesh.SpreadOf), worked out once: a lot of work, so shared with copies made
    /// of it (with), which only ever change its heights or how it's shared, never where its routes run.
    public List<(double U, double Along, double Out)> Spread => _spread ??= TurnoutMesh.SpreadOf(this);
}

/// Which stand throws a turnout's points: a hand throw, low or high, or a power switch machine.
public enum StandKind { Low, High, Machine }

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
/// height through it, its rails laid as v2 laid them. Its two outer rails are its routes' own. Its switch points (blades) bend from
/// their heels, where the routes' rails are 14 cm apart: the one of the route it's set to closed against its stock rail, the other open,
/// Throw off it at its tip (the stretchers tie them, so they move together), each planed to its stock rail's side, thin and low at its tip,
/// its foot over the stock rail's; sliding on a plate on each tie, its riser shone by it, the stock rail braced outside; bolted through
/// a block at its heel. Closure rails carry on
/// from the heels to the frog's throat, bent there into wing rails a flangeway off the other route's gauge line, flared at their ends; the
/// frog's middle cast in one between them, its flangeways and its point, bolted through, on one long plate on each tie; and past the
/// point, from where it's two rails wide, each route's inner rail runs on alone. Guard rails opposite
/// the frog on both outer rails, their ends flared in, blocked and bolted to them. Switch ties under it all, each long enough for both
/// routes, with a plate under every rail turned square to it (one long one under a guard rail and its rail together, and under two rails too
/// close for one each), until the routes are far enough apart for ties of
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


    /// The plate model's width across.
    private const float PlateWidth = 0.3556f;

    /// How far under its stock rail's top a switch point's tip is planed (3/4 in), how wide it is there (1/8 in), and how much its foot's
    /// raised over the stock rail's, on its slide plates' risers (1/4 in): the usual ones. By eye: how far out past the stock rail's middle its slide
    /// plates reach (under its braces), half their risers' width along it.
    private const double PointLow = 0.019, PointThin = 0.0032, Riser = 0.006, SlideOut = 0.235, RiserHalf = 0.075;

    /// How much a guard rail's foot's left toward the rail it guards (cut to clear that one's: the prop's 1.62 in, and a little).
    private const double GuardFoot = 0.045;

    /// How far apart the routes' middles are where they get ties of their own (a tie's length, and a little).
    public const double Apart = TieLength + 0.3;

    /// The stands (Tools/Models/blender/stands.py, high_stand.py): a hand throw (manual), low or high, and a power switch machine
    /// (controlled), each part named for whether it turns with the points and its paint.
    private static readonly Lazy<Dictionary<string, ModelFile.Shape>> HandThrow = new(() => ModelFile.ReadParts(ContentPath.Get("Meshes/Track/hand_throw.glb")));
    private static readonly Lazy<Dictionary<string, ModelFile.Shape>> HighStand = new(() => ModelFile.ReadParts(ContentPath.Get("Meshes/Track/high_stand.glb")));
    private static readonly Lazy<Dictionary<string, ModelFile.Shape>> SwitchMachine = new(() => ModelFile.ReadParts(ContentPath.Get("Meshes/Track/switch_machine.glb")));

    /// A stand's painted texture (Content/Meshes/Track/Textures/hand_throw.png, high_stand.png or switch_machine.png, its maps beside it: ModelMaps), if
    /// it has one: its parts are then placed with their own UVs and drawn with the models' pipeline (SwitchMeshes.DrawStands), else
    /// painted as they're named.
    public static string? StandTexture(StandKind stand) => (stand switch { StandKind.Machine => MachineTexture, StandKind.High => HighTexture, _ => HandTexture }).Value;

    private static readonly Lazy<string?> HandTexture = new(() => TextureOf("hand_throw")), MachineTexture = new(() => TextureOf("switch_machine")), HighTexture = new(() => TextureOf("high_stand"));

    private static string? TextureOf(string model) => ContentPath.Get($"Meshes/Track/Textures/{model}.png") is var path && File.Exists(path) ? path : null;

    /// The paints a stand's parts are named for, in the track shader's order (track.frag's PaintColour).

    /// How far out from the near rail each stand's rod meets it (the hand throw's spindle, the machine's rod housing), and how far past
    /// that it reaches out (its plate, its feet): the two head-block ties at the points run on out under it to there.
    private const float HandThrowOut = 1.0548f, HandThrowReach = 0.5f, MachineOut = 1.1548f, MachineReach = 0.58f;

    /// The high stand's further out, by 9 in: its targets, up at cars' height, reach out 0.27 m from its mast toward the track.
    private const float HighOut = HandThrowOut + 0.2286f;

    private static float OutOf(TurnoutPlan plan) => plan.Throws switch { StandKind.Machine => MachineOut, StandKind.High => HighOut, _ => HandThrowOut };

    /// The hand throw's lever's keepers (stands.py's keeper), on the ties a tie further on each side than the head-block ties: how far out
    /// from the spindle the block under the one before the points starts, and how far out it and the tie under the other reach.
    private const float KeeperFrom = 0.30f, KeeperReach = 0.62f;

    /// How far toward the track from a stand's rod point its rods' jaws take the rods (stands.py's JAW): the throw rod, and a machine's
    /// lock rod and point detector rod, each that far along the track from it (stands.py's LOCK_Z, DETECT_Z).
    private const float JawIn = 0.20f, LockAlong = 0.42f, DetectAlong = -0.42f;

    /// The parts of the stands' models that go out and in with the points (their rods and the jaws on their ends, modelled where they're drawn
    /// furthest in): how far each rod's inner end's drawn on in out of sight, so it still reaches out of its housing pushed out.
    private const float RodIn = 0.13f;

    /// The hand throw's lever hub, out from its spindle and up (Tools/Models/blender/stands.py's HUB): the lever lies along the track from it, one
    /// way normal and turned half round about it to lie the other way, set reverse.
    private const float HubOut = 0.45f, HubUp = 0.14f;

    /// The hand throw's lever's turn about its hub, normal and reverse, in degrees: swing (about the way along the track, out from it
    /// toward up), yaw (about the vertical), roll (about the way out from the track).
    private static readonly float3 LeverNormal = new(0f, 0f, 160f), LeverReverse = new(0f, 0f, 6f);

    /// The high stand's lever's hub and turns (high_stand.py's HUB, ROLL_NORMAL, ROLL_REVERSE).
    private const float HighHubOut = 0.185f, HighHubUp = 0.11f;
    private static readonly float3 HighNormal = new(0f, 0f, 150f), HighReverse = new(0f, 0f, 30f);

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

    /// How far past its point a frog's wing rails reach (Tools/Buildings/track_materials.py's No. 15: 3.26 m, longer the flatter; a small
    /// one's past where its rails part), and how they flare at their ends: over so far, by so much.
    private static double WingPast(int number) => Math.Max(0.217 * number, 0.135 * number + 0.9);
    private const double WingFlareLong = 0.45, WingFlare = 0.05;

    /// How deep a frog's flangeways are cut in its casting under the rails' tops (1.95 in, as the prop's), how high the casting's underside is
    /// over the rails' feet, and how far apart its bolts are.
    private const double FrogDeep = 0.0495, FrogUnder = 0.033, FrogBolts = 0.34;

    /// Two rails' middles nearer than this across a tie share one long plate; how far past them it reaches, and half its width along them.
    private const double PlateShared = 0.40, FrogPlateEdge = 0.16, FrogPlateHalf = 0.0984;

    /// A frog's casting's code, past its plates' own (track.frag's CastSteel).
    internal const float CastSteel = 2.2f;

    /// A switch point's slide plates' risers', the same way (track.frag's Greased).
    private const float Greased = 2.35f;

    /// Where a turnout's stand is (the route's metres, on the head-block ties' tops), and the way out from the track it faces.
    public static ((double X, double Y, double Z) At, (double X, double Z) Outward) StandOf(TurnoutPlan plan)
    {
        var (rodAt, rodWay, rodHeight) = Along(plan.Normal, TieSpacing);
        var across = plan.Stand == Hand.Right ? 1.0 : -1.0;
        var out_ = across * (RailCentre + OutOf(plan));
        var at = (rodAt.X - rodWay.Z * out_, rodHeight + TieTop, rodAt.Z + rodWay.X * out_);
        return (at, across > 0.0 ? (-rodWay.X, -rodWay.Z) : rodWay);
    }

    /// A turnout's parts added to a mesh (its origin's place in the route's metres; the number that picks the ballast's variant): its
    /// fixed track (a tile's), or its points or its stand as they are so far from set straight (opened: 0) to set reverse (1).
    public static void Build(TurnoutPlan plan, double x0, double z0, List<TrackVertex> vertices, List<uint> indices, List<TieInstance> timbers,
        List<TieInstance> plates, float ballastSeed, TurnoutParts parts = TurnoutParts.Fixed, float opened = 0f, List<TieInstance>? fittings = null)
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
        const float HeelSpread = 0.14f, FrogPoint = 0.0127f;
        const float HeadHalf = HeadWidth * 0.5f, Gauge = 2f * (RailCentre - HeadHalf), GuardOffset = HeadWidth + Flangeway;
        var bladeLength = Math.Clamp(Math.Sqrt(2.0 * JunctionGeometry.RadiusOf(plan.Number) * HeelSpread), 3.0, 16.0);
        double SpreadOn(double s) => OutAt(s);
        double SpreadOff(double u)
        {
            var at = Math.Clamp(u / 0.1, 0.0, spread.Count - 1.0);
            var k = Math.Min((int)at, spread.Count - 2);
            return k < 0 ? spread[0].Out : spread[k].Out + (spread[k + 1].Out - spread[k].Out) * (at - k);
        }

        var (fn, fr) = (frog.Along, frog.U);

        // How far apart the two inner rails' gauge lines are past where they cross (under nought before it), square to the straight at a
        // distance along it, and square to the reverse route along that (each across the angle between them).
        double Between((double X, double Z) a, (double X, double Z) b) => Math.Max(a.X * b.X + a.Z * b.Z, 0.5);
        double GapOn(double s) => SpreadOn(s) - Gauge * 0.5 / Between(Along(plan.Normal, s).Way, Along(plan.Reverse, AtAlong(spread, s).U).Way) - Gauge * 0.5;
        double GapOff(double u)
        {
            var along = spread[Math.Clamp((int)Math.Round(u / 0.1), 0, spread.Count - 1)].Along;
            return (SpreadOff(u) - Gauge * 0.5) / Between(Along(plan.Normal, along).Way, Along(plan.Reverse, u).Way) - Gauge * 0.5;
        }

        // Where they're first so far apart, from before the frog.
        static double Reached(Func<double, double> gap, double far, double from, double to)
        {
            var at = from;
            while (at < to && gap(at) < far)
                at += 0.25;
            var (lo, hi) = (Math.Max(from, at - 0.25), Math.Min(at, to));
            for (var k = 0; k < 12; k++)
                (lo, hi) = gap((lo + hi) * 0.5) < far ? ((lo + hi) * 0.5, hi) : (lo, (lo + hi) * 0.5);
            return hi;
        }

        // A rail along a route from one distance to another (rings so far apart), set across it by an offset to the route's right and
        // given a section: so much of its width, moved across so much (planed to one side), so much of its height.
        // (more: rings wanted besides, where it bends; run: how far to its right the wheels run on it from its middle.)
        void Rail(List<Trackbed.Piece> route, double from, double to, double step, Func<double, double> offset, Func<double, (float Thin, float Shift, float Low)> section,
            IEnumerable<double>? more = null, Func<double, float>? run = null)
        {
            if (to - from < 0.02)
                return;
            var rings = new List<(float3 Centre, float3 Side, float Along, float Scale, float Shift, float Low)>();
            var steps = Math.Max(2, (int)Math.Ceiling((to - from) / step) + 1);
            var at_ = Enumerable.Range(0, steps).Select(k => from + (to - from) * k / (steps - 1));
            foreach (var r in more is null ? at_ : at_.Concat(more.Where(r => r > from + 0.01 && r < to - 0.01)).Order())
            {
                var (at, way, height) = Along(route, r);
                var right = Right(way);
                var (thin, shift, low) = section(r);
                rings.Add((Local(at, height + RailFoot) + right * (float)offset(r), right, (float)r, thin, shift, low));
            }

            TrackMesh.ExtrudeRail(vertices, indices, rings, run: run is null ? null : [.. rings.Select(r => run(r.Along))]);
        }

        static (float, float, float) Whole(double _) => (1f, 0f, 1f);

        // Each switch point (blade) bends from its heel, Throw over at its tip: the straight route's inside the reverse route's stock
        // rail, closed against it set straight; the reverse route's inside the straight's stock rail, closed set reverse. (Bent, not swung:
        // so a wheel's flange clears behind the open one all along.)
        // How far out from a route's gauge line its stock rail's is, on its point's side; how far open its point is; and its web's middle's place.
        double StockOn(double s) => SpreadOn(s) + Gauge * 0.5 / Between(Along(plan.Normal, s).Way, Along(plan.Reverse, AtAlong(spread, s).U).Way) - Gauge * 0.5;
        double StockOff(double u) => (SpreadOff(u) + Gauge * 0.5) / Between(Along(plan.Normal, spread[Math.Clamp((int)Math.Round(u / 0.1), 0, spread.Count - 1)].Along).Way, Along(plan.Reverse, u).Way) - Gauge * 0.5;
        double OpenAt(double s, double opened) => Throw * opened * (1.0 - Math.Pow(Math.Clamp(s / bladeLength, 0.0, 1.0), 2.0));
        static double WebAt(double stock) => Math.Clamp(stock, 0.012, HeadHalf);
        double Swing(double s, double stock, float opened) => Gauge * 0.5 + WebAt(stock) - OpenAt(s, opened);

        // One side of a rail's section, out from its gauge line (its whole one's with none of it planed): the side its wheels run on (its web
        // middle so far out, its head's face moved in by some, its corners eased where its head's thin); and its back (its head cut off at so
        // far out, its foot at its own, both kept over a stock rail's foot whose edge is there). Raised at its foot, let down at its top.
        const float Slope = 0.3235f; // (its foot's top's)
        var whole = TrackMesh.RailHalf;
        float2 Up(double t, double y, double raise, double low) =>
            new((float)t, (float)(raise + y * (TrackMesh.RailHigh - raise) / TrackMesh.RailHigh - low * Math.Clamp((y - 0.1524) / (TrackMesh.RailHigh - 0.1524), 0.0, 1.0)));
        float2[] Front(double web, double head, double inward, double raise, double low)
        {
            var ease = Math.Min(1.0, head / 0.05);
            return [.. whole.Select((p, k) => Up(k < 5 ? web - p.X : (HeadHalf - p.X) * ease - inward, p.Y, raise, low))];
        }

        float2[] Back(double web, double head, double inward, double foot, double raise, double low)
        {
            var corner = Math.Clamp((head - 0.060) / (HeadWidth - 0.060), 0.0, 1.0);
            var root = web + whole[2].X;
            var rootUp = Math.Max(whole[2].Y, whole[1].Y + (root - foot) * Slope);
            var edgeUp = Math.Min(whole[1].Y + (web + whole[1].X - foot) * Slope, Math.Max(whole[1].Y, whole[2].Y - (root - foot) * Slope));
            return [Up(foot, 0.0, raise, low), Up(foot, edgeUp, raise, low), Up(root, rootUp, raise, low), Up(web + whole[3].X, whole[3].Y, raise, low), Up(web + whole[4].X, 0.120, raise, low),
                .. whole.Skip(5).Select(p => Up(head - inward - corner * (HeadHalf - p.X), p.Y, raise, low))];
        }

        // A switch point, or its closure rail on from its heel till its foot clears its stock rail's: along a route on one side of it, open so far.
        void Point(List<Trackbed.Piece> route, int side, double from, double to, Func<double, double> stockAt, float open)
        {
            var rings = new List<(float3, float3, float, float2[], float2[], float)>();
            var steps = Math.Max(2, (int)Math.Ceiling((to - from) / 0.2) + 1);
            // (A section just where its planed foot's edge comes out past its web's: under it before, over it after.)
            var root = Reached(stockAt, whole[0].X + whole[2].X + 0.0025, from, to);
            foreach (var s in Enumerable.Range(0, steps).Select(k => from + (to - from) * k / (steps - 1)).Append(root).Distinct().Order())
            {
                var (at, way, height) = Along(route, s);
                var stock = stockAt(s);
                var inward = Math.Max(PointThin * (1.0 - s / (bladeLength * 0.25)), 0.0);
                var head = Math.Min(HeadWidth, Math.Max(stock - 0.0005, 0.0) + inward);
                var low = PointLow * Math.Pow(Math.Max(1.0 - s / (bladeLength * 0.5), 0.0), 1.5);
                var raise = s <= bladeLength ? Riser : Riser * (to - s) / (to - bladeLength);
                var (web, foot) = (WebAt(stock), Math.Min(WebAt(stock) + whole[0].X, stock + HeadHalf - whole[0].X - 0.0025));
                if (s == root && root > from && root < to)
                    foot = web + whole[2].X;
                float2[] Sided(float2[] half) => side > 0 ? half : [.. half.Select(p => new float2(-p.X, p.Y))];
                var (front, back) = (Sided(Front(web, head, inward, raise, low)), Sided(Back(web, head, inward, foot, raise, low)));
                var right = Right(way);
                rings.Add((Local(at, height + RailFoot) + right * (float)(side * (Gauge * 0.5 - OpenAt(s, open))), right, (float)s, side > 0 ? back : front, side > 0 ? front : back,
                    low > 0.007 ? float.NaN : (float)(side * (Math.Min(HeadHalf, head * 0.5) - inward))));
            }

            TrackMesh.ExtrudeSections(vertices, indices, rings);
        }

        var (straightOpen, reverseOpen) = (opened, 1f - opened);
        var standAcross = plan.Stand == Hand.Right ? 1f : -1f;

        // Each inner rail is two whole pieces, so no two meet end to end (where their ends would show). The first: from its tip a
        // switch point to its heel, then on as a closure rail to the frog's throat, and bent there into its wing rail: along the
        // other route's gauge line, a flangeway off it, past the frog's point, flared away at its end.
        // (Its points, tip to heel, apart from the rest: at the heel a point's where it is however it's thrown, so the two meet.)
        var (tipOn, tipOff) = parts == TurnoutParts.Fixed ? (Reached(GapOn, FrogPoint, bladeLength, fn + 1.0), Reached(GapOff, FrogPoint, bladeLength, fr + 1.0)) : (fn, fr);
        var wingPast = WingPast(plan.Number);
        var wingOn = Math.Min(tipOn + wingPast, Math.Min(zone.Normal, plan.Facing?.Until ?? double.MaxValue) - 0.05);
        var wingOff = Math.Min(tipOff + wingPast, zone.Reverse - 0.05);
        // (Rounded a little where it's bent. How far out it is there; and where the wheels run on it: straight on, so nearer and nearer its
        // gauge side, till the frog's point carries them.)
        double WingOut(double gap, double left)
        {
            var (off, round) = (gap + Flangeway, 0.15 / plan.Number);
            return (off + Math.Sqrt(off * off + round * round)) * 0.5 + WingFlare * Math.Pow(Math.Max(0.0, 1.0 - left / WingFlareLong), 1.5);
        }

        static float Runs(double gap) => (float)(Math.Clamp(gap + Flangeway, 0.0, 0.036) + 0.05 * Math.Clamp((gap - 0.05) / 0.03, 0.0, 1.0));
        double[] Bends(double tip, double end) => [.. Enumerable.Range(-6, 13).Select(k => tip - (Flangeway + FrogPoint) * plan.Number + k * 0.05),
            .. Enumerable.Range(1, 6).Select(k => end - WingFlareLong * k / 6.0)];
        if (parts == TurnoutParts.Points)
        {
            Point(plan.Normal, h, 0.0, bladeLength, StockOn, straightOpen);
            Point(plan.Reverse, -h, 0.0, bladeLength, StockOff, reverseOpen);
        }

        if (parts == TurnoutParts.Fixed)
        {
            // (From each heel, first till its foot's clear of its stock rail's.)
            const double Clear = 2.0 * 0.0762 + 0.0035;
            var (clearOn, clearOff) = (Reached(StockOn, Clear, bladeLength, fn - 1.0), Reached(StockOff, Clear, bladeLength, fr - 1.0));
            Point(plan.Normal, h, bladeLength, clearOn, StockOn, 0f);
            Point(plan.Reverse, -h, bladeLength, clearOff, StockOff, 0f);
            Rail(plan.Normal, clearOn, wingOn, 0.25, s => h * (RailCentre + WingOut(GapOn(s), wingOn - s)), Whole, Bends(tipOn, wingOn), s => -h * Runs(GapOn(s)));
            Rail(plan.Reverse, clearOff, wingOff, 0.25, u => -h * (RailCentre + WingOut(GapOff(u), wingOff - u)), Whole, Bends(tipOff, wingOff), u => h * Runs(GapOff(u)));

            // The second: from the back of the frog's cast point, where the two routes' are side by side, whole, on as its route's inner
            // rail to the turnout's end.
            var (heelOn, heelOff) = (Reached(GapOn, 2.0 * HeadWidth, tipOn, zone.Normal), Reached(GapOff, 2.0 * HeadWidth, tipOff, zone.Reverse));
            Rail(plan.Normal, heelOn, plan.Facing is { SameSide: true } same ? Math.Min(zone.Normal, same.Until) : zone.Normal, 0.2, _ => h * RailCentre, Whole);
            Rail(plan.Reverse, heelOff, zone.Reverse, 0.2, _ => -h * RailCentre, Whole);
            Frog();

            // The frog, cast in one between its rails: a floor a flangeway's depth down from web to web, from before the throat to past where
            // the routes' own rails begin; and the point standing on it, half an inch wide and low at its tip, up to the rails' height and as wide
            // as both by there, each side of its top run on by its own route's wheels. Then blocks between the wing rails and the routes'
            // own at the heel, and bolts through it all. Across: metres out from the straight's middle, the reverse route's side.
            void Frog()
            {
                const double G = Gauge * 0.5, Web = HeadHalf - 0.006;
                const float Deck = TrackMesh.RailHigh - (float)FrogDeep, RoundTo = TrackMesh.RailTopMiddle;
                float3 At(double s, double across, double up)
                {
                    var (at, way, height) = Along(plan.Normal, s);
                    return Local(at, height + RailFoot + up) + Right(way) * (float)(h * across);
                }

                // (A solid through sections, each as many corners in order round it: every face flat, one's top run on shone as a rail's.)
                void Solid(List<(double S, (double Y, double Up)[] Ring)> sections, Func<int, int, float2, float2>? run = null)
                {
                    var n = sections[0].Ring.Length;
                    void Face(float3[] p, float2[] uv, float3 middle, float code)
                    {
                        var (a, b) = (p[2] - p[0], p[3] - p[1]);
                        var normal = new float3(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
                        var size = MathF.Sqrt(normal.X * normal.X + normal.Y * normal.Y + normal.Z * normal.Z);
                        if (size < 1e-7f)
                            return;
                        normal *= 1f / size;
                        var out_ = (p[0] + p[1] + p[2] + p[3]) * 0.25f - middle;
                        if (normal.X * out_.X + normal.Y * out_.Y + normal.Z * out_.Z < 0f)
                            normal *= -1f;
                        var first = (uint)vertices.Count;
                        for (var k = 0; k < 4; k++)
                            vertices.Add(new TrackVertex(p[k], normal, uv[k], new float2(code, 0.5f)));
                        TrackMesh.QuadOut(vertices, indices, first, first + 1, first + 2, first + 3);
                    }

                    var placed = sections.ConvertAll(c => c.Ring.Select(q => At(c.S, q.Y, q.Up)).ToArray());
                    float3 Middle(int k) => placed[k].Aggregate((a, b) => a + b) * (1f / n);
                    for (var k = 0; k + 1 < sections.Count; k++)
                        for (var i = 0; i < n; i++)
                        {
                            var j = (i + 1) % n;
                            var (a, b) = (sections[k], sections[k + 1]);
                            float2 Uv((double S, (double Y, double Up)[] Ring) c, int e) => run?.Invoke(i, sections.IndexOf(c), new float2((float)c.S, (float)c.Ring[e].Y))
                                ?? new float2((float)c.S, (float)(c.Ring[e].Y + c.Ring[e].Up));
                            var top = run is not null && i is 2 or 3 && n == 7;
                            Face([placed[k][i], placed[k][j], placed[k + 1][j], placed[k + 1][i]], [Uv(a, i), Uv(a, j), Uv(b, j), Uv(b, i)], (Middle(k) + Middle(k + 1)) * 0.5f,
                                top ? 4f : CastSteel);
                        }

                    // (Its ends, closed: fans from its first corner.)
                    foreach (var (end, next) in (ReadOnlySpan<(int, int)>)[(0, 1), (sections.Count - 1, sections.Count - 2)])
                        for (var i = 1; i + 1 < n; i += 2)
                        {
                            int[] c = [0, i, i + 1, Math.Min(i + 2, n - 1)];
                            Face([.. c.Select(e => placed[end][e])], [.. c.Select(e => new float2((float)sections[end].Ring[e].Y, (float)sections[end].Ring[e].Up))], Middle(next), CastSteel);
                        }
                }

                static (double Y, double Up)[] Box(double a, double b, double under, double top) => [(a, under), (b, under), (b, top), (a, top)];
                static List<double> Steps(double from, double to) =>
                    [.. Enumerable.Range(0, Math.Max(1, (int)Math.Ceiling((to - from) / 0.2)) + 1).Select(k => from + (to - from) * k / Math.Max(1, (int)Math.Ceiling((to - from) / 0.2)))];

                var throat = Reached(GapOn, -Flangeway, bladeLength, tipOn);
                var floorTo = Math.Min(heelOn + 0.35, wingOn - 0.1);
                if (floorTo <= throat)
                    return;
                Solid(Steps(throat - 0.22, floorTo).ConvertAll(s =>
                {
                    var gap = GapOn(s);
                    return (s, Box(G + Math.Min(gap, -Flangeway) - Web, G + Math.Max(0.0, gap + Flangeway) + Web, FrogUnder, Deck));
                }));

                // (Its top in two halves down its middle, each shone along its own route's rail's line, dull where they're too thin to be run on.)
                var point = Steps(tipOn, heelOn + 0.02);
                if (heelOn > tipOn + 0.1)
                    Solid(point.ConvertAll(s =>
                    {
                        var gap = Math.Max(GapOn(s), FrogPoint);
                        var share = Math.Clamp((s - tipOn) / (heelOn - tipOn), 0.0, 1.0);
                        var top = TrackMesh.RailHigh - 0.0005 - 0.014 * Math.Pow(1.0 - share, 2.0);
                        var lean = Math.Min(0.006, gap * 0.2);
                        return (s, new (double, double)[] { (G, Deck - 0.01), (G, top - lean), (G + lean, top), (G + gap * 0.5, top), (G + gap - lean, top), (G + gap, top - lean), (G + gap, Deck - 0.01) });
                    }), (side, k, p) => side is 2 or 3
                        ? new float2(p.X, RoundTo + HeadHalf - (float)(side == 2 ? p.Y - G : G + Math.Max(GapOn(point[k]), FrogPoint) - p.Y))
                        : p);

                foreach (var s in (ReadOnlySpan<double>)[wingOn - 0.85, wingOn - 0.45])
                    if (s - 0.09 > floorTo + 0.05)
                        foreach (var far in (ReadOnlySpan<bool>)[false, true])
                            Solid(new List<double> { s - 0.09, s + 0.09 }.ConvertAll(x =>
                            {
                                var gap = GapOn(x);
                                var (a, b) = far ? (gap - HeadHalf, gap + Flangeway + HeadHalf) : (-Flangeway - HeadHalf, HeadHalf);
                                return (x, Box(G + a + 0.006, G + b - 0.006, 0.040, 0.127));
                            }));

                // (The bolts: a nut on the outside of each wing rail's web.)
                for (var s = throat - 0.05; s < wingOn - 0.3; s += FrogBolts)
                {
                    var (way, reverseWay) = (Along(plan.Normal, s).Way, Along(plan.Reverse, AtAlong(spread, s).U).Way);
                    var bent = GapOn(s) > -Flangeway;
                    foreach (var far in (ReadOnlySpan<bool>)[false, true])
                    {
                        var across = far ? G + WingAcross(s) : G + GapOn(s) - WingBack(s);
                        Fitting(-1f, At(s, across, 0.0), far == bent ? reverseWay : way, far ? h : -h);
                    }
                }
            }

            // A bolt or a pair of spikes (TrackMesh.Fittings), at a rail's foot, out to one side of it (+1: its right).
            void Fitting(float shape, float3 at, (double X, double Z) way, int side) =>
                fittings?.Add(TieInstance.At(at, side < 0 ? way : (-way.X, -way.Z)) with { Shape = shape });

            // How far out from the straight's gauge line its own wing rail's middle is, square across from a distance along it; and how far in
            // from the reverse route's its is.
            double WingAcross(double s) => HeadHalf + WingOut(GapOn(s), wingOn - s);
            double WingBack(double s) => HeadHalf + WingOut(GapOn(s), wingOff - AtAlong(spread, s).U);

            // A guard rail inside each route's outer rail facing the frog, a flangeway off it, its foot cut to clear that one's, its ends flared in; the
            // side of its head the wheels' backs rub shone, not its top; and blocks between the two, bolted through.
            const double GuardHalf = GuardLength * 0.5;
            static double GuardFlare(double s, double centre) => 0.05 * Math.Max(0.0, (Math.Abs(s - centre) - (GuardHalf - 0.6)) / 0.6);
            void Guard(List<Trackbed.Piece> route, int side, double centre)
            {
                float2[] full = [.. whole.Select(p => new float2(side * -p.X, p.Y))], cut = [.. whole.Select((p, k) => new float2(side * (k < 2 ? (float)GuardFoot : p.X), k == 1 ? p.Y + (whole[1].X - (float)GuardFoot) * Slope : p.Y))];
                var rings = new List<(float3, float3, float, float2[], float2[], float)>();
                var flank = new List<float>();
                foreach (var d in (ReadOnlySpan<double>)[-GuardHalf, -GuardHalf + 0.3, -GuardHalf + 0.6, -1.5, -1.0, -0.5, 0.0, 0.5, 1.0, 1.5, GuardHalf - 0.6, GuardHalf - 0.3, GuardHalf])
                {
                    var (at, way, height) = Along(route, centre + d);
                    var right = Right(way);
                    rings.Add((Local(at, height + RailFoot) + right * (float)(side * (RailCentre - GuardOffset - GuardFlare(centre + d, centre))), right, (float)(centre + d), side > 0 ? cut : full, side > 0 ? full : cut, float.NaN));
                    flank.Add(side * (float)Math.Clamp((GuardHalf - 0.3 - Math.Abs(d)) / 0.5, 0.001, 1.0));
                }

                TrackMesh.ExtrudeSections(vertices, indices, rings, [.. flank]);
                foreach (var d in (ReadOnlySpan<double>)[-1.7, -0.85, 0.0, 0.85, 1.7])
                {
                    var (at, way, height) = Along(route, centre + d);
                    Fitting(-4f, Local(at, height + RailFoot) + Right(way) * (side * RailCentre), way, side);
                }
            }

            Guard(plan.Normal, -h, fn);
            Guard(plan.Reverse, h, fr);

            // The block at each point's heel, between it and its stock rail (the other route's outer rail).
            {
                var (at, way, height) = Along(plan.Normal, AtAlongReverse(bladeLength));
                Fitting(-5f, Local(at, height + RailFoot) + Right(way) * (-h * RailCentre), way, -h);
                (at, way, height) = Along(plan.Reverse, AtAlong(spread, bladeLength).U);
                Fitting(-5f, Local(at, height + RailFoot) + Right(way) * (h * RailCentre), way, h);
            }

            // How far along the straight is square across from a distance along the reverse route.
            double AtAlongReverse(double u) => spread[Math.Clamp((int)Math.Round(u / 0.1), 0, spread.Count - 1)].Along;

            // A flat plate on a tie, from so far to so far to the right of the straight's middle (or a switch point's riser on one).
            void FlatPlate((double X, double Z) at, (double X, double Z) way, double height, double from, double to, bool riser = false) =>
                PlateOn(vertices, indices, Local(at, height + TieTop), way, (float)from, (float)to, TrackMesh.Hash((int)Math.Round(at.X * 41.0) * 73856093 ^ (int)Math.Round(at.Z * 41.0) * 19349663), riser);

            // Switch ties, square to the straight, each from its far end to past the reverse route's, until the routes part; a plate under
            // each rail on each, turned square to its rail, set where the rail crosses the tie (one long one under two too close for both).
            // (A crossover's ends lay their ties to its middle, each running on under the other track too where they'd reach it: long ties
            // under both, as one, with plates for its rails; that track's own ties are left out there.)
            // (A turnout facing it on its straight: its ties to the split between them, reaching under the other's reverse route too.)
            var facing = plan.Facing;
            var tiesTo = Math.Min(plan.Beside > 0.0 ? plan.Half : zone.Normal, facing?.Until ?? double.MaxValue);

            // Its ballast (laid below): how far along it goes; where it widens under both of a crossover's tracks; where its own reverse
            // route's leaves it, and a facing turnout's joins it.
            var bedTo = facing is not null ? facing.Until : plan.Beside > 0.0 ? plan.Half : zone.BallastNormal;
            var widens = plan.Beside <= 0.0 ? double.MaxValue
                : plan.OtherBed >= 0.0 ? plan.Half - plan.OtherBed : Where(spread, plan.Beside - 2.0 * TrackMesh.Shoulder).Along;
            if (widens >= bedTo)
                widens = double.MaxValue;
            var (ownTo, otherFrom) = facing is not null ? (zone.BallastNormal, facing.BedFrom) : (double.MaxValue, double.MaxValue);

            // Where its shoulders are there from the middle of a timber reaching from so far to so far to the right of the straight's middle
            // (TieInstance.Shoulders).
            float2 ShouldersOf(double s, float low, float high)
            {
                var o = s >= otherFrom ? (float)facing!.OutAt(s) : 0f;
                var far = (s > widens ? (float)plan.Beside : MathF.Max(s <= ownTo ? (float)OutAt(s) : 0f, o)) + TrackMesh.Shoulder;
                var near = MathF.Min(o, 0f) - TrackMesh.Shoulder;
                var (left, right) = h > 0 ? (near, far) : (-far, -near);
                var middle = (low + high) * 0.5f;
                return new float2(middle - left, right - middle);
            }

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
                if (k < 2 || (k == 2 && plan.Throws == StandKind.Low))
                {
                    var reach = RailCentre + OutOf(plan) + (plan.Controlled ? MachineReach : k < 2 ? HandThrowReach : KeeperReach);
                    (low, high) = standAcross > 0f ? (low, MathF.Max(high, reach)) : (MathF.Min(low, -reach), high);
                }
                timbers.Add(TieInstance.At(top + right * ((low + high) * 0.5f), way, (high - low) / TieLength) with { Shoulders = ShouldersOf(s, low, high) });

                var rails = new List<(float Lateral, (double X, double Z) Way)>();
                var placed = new List<float>();

                // Each route's outer rail, and what's by it: at the points, a slide plate for the other route's point, its riser from the stock
                // rail's foot in to past the point's open, and a brace outside; on from the heel, one long plate under it and the closure rail
                // till they're far enough apart for their own; at the guard rail, one long one under both.
                var closed = false;
                foreach (var (side, lateral, railWay, onRoute, centre, inner, innerWay, stock) in (ReadOnlySpan<(int, double, (double X, double Z), double, double, double, (double X, double Z), double)>)
                    [(-h, -h * RailCentre, way, s, fn, h * (out_ - RailCentre / slant), reverseWay, StockOff(u)), (h, h * (out_ + RailCentre / slant), reverseWay, u, fr, h * RailCentre, way, StockOn(s))])
                {
                    var onTie = top + right * (float)lateral;
                    if (onRoute < bladeLength + 0.1)
                    {
                        var reach = side * (HeadHalf + stock + OpenAt(onRoute, 1.0) - WebAt(stock) + 0.0762 + 0.03);
                        FlatPlate(at, way, height, lateral + side * SlideOut, lateral - reach);
                        FlatPlate(at, way, height, lateral - side * 0.079, lateral - reach + side * 0.004, riser: true);
                        Fitting(onRoute < bladeLength - 0.42 ? -3f : -2f, onTie, railWay, side);
                    }
                    else if (Math.Abs(lateral - inner) < PlateWidth + 0.03 && s < fn)
                    {
                        FlatPlate(at, way, height, lateral + side * FrogPlateEdge, inner - side * FrogPlateEdge);
                        Fitting(-2f, onTie, railWay, side);
                        Fitting(-2f, top + right * (float)inner, innerWay, -side);
                    }
                    else if (Math.Abs(onRoute - centre) <= GuardLength * 0.5)
                    {
                        var guard = lateral - side * (GuardOffset + GuardFlare(onRoute, centre));
                        FlatPlate(at, way, height, lateral + side * FrogPlateEdge, guard - side * FrogPlateEdge);
                        Fitting(-2f, onTie, railWay, side);
                        Fitting(-2f, top + right * (float)guard, railWay, -side);
                        placed.Add((float)lateral);
                        continue;
                    }
                    else
                    {
                        rails.Add(((float)lateral, railWay));
                        continue;
                    }

                    closed = true;
                    placed.AddRange([(float)lateral, (float)inner]);
                }

                // (Its two inner rails', or where they're close by the frog, or its wing rails stand there too, one long flat plate under them all,
                // spiked outside the outermost.)
                var gap = GapOn(s);
                var (onWing, offWing) = (s > tipOn && s < wingOn, s > tipOn && u < wingOff);
                if (s > bladeLength && (onWing || offWing || Math.Abs(out_ - 2.0 * RailCentre) < PlateShared))
                {
                    const double G = Gauge * 0.5;
                    var crossed = gap > -Flangeway;
                    var near_ = s < tipOn || offWing ? G + gap - WingBack(s) : G + HeadHalf;
                    var far_ = s < tipOn || onWing ? G + WingAcross(s) : G + gap - HeadHalf;
                    FlatPlate(at, way, height, h * near_ - h * FrogPlateEdge, h * far_ + h * FrogPlateEdge);
                    Fitting(-2f, top + right * (float)(h * near_), crossed ? way : reverseWay, -h);
                    Fitting(-2f, top + right * (float)(h * far_), crossed ? reverseWay : way, h);
                }
                else if (!closed)
                    rails.AddRange([(h * RailCentre, way), (h * ((float)out_ - RailCentre / slant), reverseWay)]);

                if (both)
                    rails.AddRange([(h * ((float)plan.Beside - RailCentre), way), (h * ((float)plan.Beside + RailCentre), way)]);
                if (other is { } across)
                    rails.AddRange([(h * (across - RailCentre), way), (h * (across + RailCentre), way)]);
                foreach (var (lateral, railWay) in rails)
                {
                    if (!placed.TrueForAll(p => MathF.Abs(p - lateral) > 0.3f))
                        continue;
                    placed.Add(lateral);
                    plates.Add(TieInstance.At(top + right * lateral, railWay));
                }
            }

            // (The other keeper's, before the points: that tie one long one out under it, a plate under each rail; where the track there's not
            // one whose tie can be left out for it, a short block of one, as far before them.)
            if (plan.Throws == StandKind.Low)
            {
                var (at, way, height) = Along(plan.Normal, 0.0);
                var top = Local((at.X - way.X * TieSpacing * 0.5, at.Z - way.Z * TieSpacing * 0.5), height + TieTop);
                var (from, to) = (RailCentre + HandThrowOut + KeeperFrom, RailCentre + HandThrowOut + KeeperReach);
                if (plan.TieBefore)
                {
                    // (On the way the track's graded there.)
                    top += new float3(0f, (float)(height - Along(plan.Normal, TieSpacing * 0.5).Height), 0f);
                    from = TieLength * -0.5f;
                    foreach (var side in (ReadOnlySpan<float>)[-1f, 1f])
                        plates.Add(TieInstance.At(top + Right(way) * (side * RailCentre), way));
                }

                timbers.Add(TieInstance.At(top + Right(way) * (standAcross * (from + to) * 0.5f), way, (to - from) / TieLength)
                    with { Shoulders = ShouldersOf(0.0, MathF.Min(standAcross * from, standAcross * to), MathF.Max(standAcross * from, standAcross * to)) });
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
                void Ring(double s, bool wide, bool own = true, bool other = false)
                {
                    var (at, way, height) = Along(plan.Normal, s);
                    // (A facing turnout's reverse route taken in: out past it on its side, its own bed's edge.)
                    var o = other ? (float)facing!.OutAt(s) : 0f;
                    rings.Add((Local(at, height), Right(way), (float)AlongRun(s), MathF.Max(own ? (float)OutAt(s) : 0f, o), wide, MathF.Min(o, 0f)));
                }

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

        }

        // At the points: each stretcher from one switch point to the other where they are (so it moves with them), a flat bar between two ties
        // under the rails, bolted up to each point's web by a bracket over its foot; the throw rod from the stand, bent down to pass under the stock
        // rail, on to the switch point on its side; and the stand beside the first stretcher on its side.
        {
            const float Rod = TieSpacing, Second = 1.5f;
            // (The middle of a point's web, on the ties' tops, and the way to its stock rail; a bracket on it, its rod's end inside.)
            (float3 At, float3 Out, float3 On) WebOf(bool straight, double s)
            {
                var route = straight ? plan.Normal : plan.Reverse;
                var (at, way, height) = Along(route, s);
                var side = straight ? h : -h;
                var web = Swing(s, straight ? StockOn(s) : StockOff(s), straight ? straightOpen : reverseOpen);
                return (Local(at, height + TieTop) + Right(way) * (float)(side * web), Right(way) * side, new float3((float)way.X, 0f, (float)way.Z));
            }

            // (How far a point's moved from closed there, in from its stock rail; and the way.)
            float3 Moved(bool straight, double s) => WebOf(straight, s).Out * -(float)OpenAt(s, straight ? straightOpen : reverseOpen);

            void Bracket(bool straight, double s)
            {
                var (at, out_, on) = WebOf(straight, s);
                ReadOnlySpan<float2> ring = [new(-0.099f, -0.014f), new(-0.099f, 0.048f), new(-0.030f, 0.070f), new(-0.0145f, 0.115f), new(-0.0085f, 0.115f), new(-0.0085f, 0.060f), new(-0.065f, 0.028f), new(-0.065f, -0.014f)];
                var rings = new List<float3[]> { new float3[ring.Length], new float3[ring.Length] };
                for (var k = 0; k < ring.Length; k++)
                    (rings[0][k], rings[1][k]) = (at + out_ * ring[k].X + new float3(0f, ring[k].Y, 0f) - on * 0.045f, at + out_ * ring[k].X + new float3(0f, ring[k].Y, 0f) + on * 0.045f);
                TrackMesh.Loft(vertices, indices, rings, 2f, Moved(straight, s));
            }

            // (A flat bar through places, its middle at each, so wide and deep, moved so far from closed.)
            void Strap(ReadOnlySpan<float3> places, float wide, float deep, float3 moved)
            {
                var d = places[^1] - places[0];
                var across = new float3(-d.Z, 0f, d.X) * (0.5f * wide / MathF.Max(MathF.Sqrt(d.X * d.X + d.Z * d.Z), 1e-4f));
                var up = new float3(0f, deep * 0.5f, 0f);
                var rings = new List<float3[]>();
                foreach (var p in places)
                    rings.Add([p - across - up, p + across - up, p + across + up, p - across + up]);
                TrackMesh.Loft(vertices, indices, rings, 2f, moved);
            }

            var under = new float3(0f, -0.001f, 0f);
            if (parts == TurnoutParts.Points)
                foreach (var z in (ReadOnlySpan<float>)[Rod, Second])
                {
                    var (a, b) = (WebOf(true, z), WebOf(false, z));
                    Strap([a.At - a.Out * 0.08f + under, b.At - b.Out * 0.08f + under], 0.064f, 0.022f, Moved(true, z));
                    Bracket(true, z);
                    Bracket(false, z);
                }

            var (stand, outward) = StandOf(plan);
            var standPoint = Local((stand.X, stand.Z), stand.Y);
            // (Each rod from its jaw on the stand, toward the track from its rod point; a machine's lock rod and point detector rod beside
            // the throw rod, each to the switch point on its side as far along. Each one piece with its jaw, out and in as its point goes.)
            var (forward, left) = (new float3((float)outward.X, 0f, (float)outward.Z), new float3((float)outward.Z, 0f, (float)-outward.X));
            var rodWay = Along(plan.Normal, Rod).Way;
            var alongOf = forward.X * (float)rodWay.X + forward.Z * (float)rodWay.Z;
            if (parts == TurnoutParts.Points)
                foreach (var z in plan.Controlled ? (ReadOnlySpan<float>)[0f, LockAlong, DetectAlong] : [0f])
                {
                    var straight = standAcross == h;
                    var web = WebOf(straight, Rod + alongOf * z);
                    var moved = Moved(straight, Rod + alongOf * z);
                    var from = standPoint - left * JawIn + forward * z + new float3(0f, 0.024f, 0f) + moved;
                    // (Down under the stock rail, bent far enough out that it's clear of its foot pushed all the way in.)
                    var (at, way, height) = Along(plan.Normal, Rod + alongOf * z);
                    var stockAt = Local(at, height + TieTop) + Right(way) * (standAcross * RailCentre) + moved;
                    float3 Outside(float far) => stockAt + Right(way) * (standAcross * far);
                    Strap([from, Outside(0.31f) + new float3(0f, 0.024f, 0f), Outside(0.22f) + under, web.At - web.Out * 0.08f + under], 0.046f, 0.016f, moved);
                    if (z != 0f)
                        Bracket(straight, Rod + alongOf * z);
                }

            // The stand, on the head-block ties, out from the track (its model's x away from the track: turned to face out on its side),
            // its parts painted as they're named (or with their own UVs, a painted stand's: StandTexture); as it's thrown, a hand throw's targets turned (a quarter, set reverse) and its lever
            // swung up and over about its hub.
            if (parts == TurnoutParts.Stand)
            {
                var (normal, reversed, hub) = plan.Throws == StandKind.High ? (HighNormal, HighReverse, new float3(HighHubOut, HighHubUp, 0f)) : (LeverNormal, LeverReverse, new float3(HubOut, HubUp, 0f));
                var lever = normal + (reversed - normal) * opened;
                var painted = StandTexture(plan.Throws) is not null;
                // (Its rods, each as far out as its point's gone from closed.)
                float Out(float z) => (float)OpenAt(Rod + alongOf * z, standAcross == h ? straightOpen : reverseOpen);
                foreach (var (name, part) in (plan.Throws switch { StandKind.Machine => SwitchMachine, StandKind.High => HighStand, _ => HandThrow }).Value)
                {
                    var words = name.Split('_');
                    var paint = words.Length > 1 ? Array.IndexOf(TrackMesh.Paints, words[1]) : 0;
                    var moved = words[0] != "Moving" ? Slid(part, Out) : name.Contains("Lever") ? Swung(part, lever, hub) : Turned(part, Math.PI * 0.5 * opened);
                    if (painted)
                        Place(vertices, indices, moved, standPoint, outward, 1f, 0, 0f, 1f, false, 0f);
                    else
                        Place(vertices, indices, moved, standPoint, outward, 1f, 5, 0f, 1f, false, TrackMesh.PaintNumber(Math.Max(paint, 0)));
                }
            }
        }
    }

    /// A flat plate on a tie's top, from so far to so far to the right of a place on it, the way square across the tie; its number, for its
    /// shade; or a switch point's riser on one: a little higher and narrower, slid smooth and black with grease.
    internal static void PlateOn(List<TrackVertex> vertices, List<uint> indices, float3 tie, (double X, double Z) way, float from, float to, float seed, bool riser = false)
    {
        var (a, b) = (MathF.Min(from, to), MathF.Max(from, to));
        var (right, on) = (new float3((float)-way.Z, 0f, (float)way.X), new float3((float)way.X, 0f, (float)way.Z));
        var (half, code) = riser ? ((float)RiserHalf, Greased) : ((float)FrogPlateHalf, 2f);
        var middle = tie + new float3(0f, 0.0155f + (riser ? (float)Riser : 0f), 0f);
        void Side(float3 normal, (float X, float Z, float Down)[] corners)
        {
            var first = (uint)vertices.Count;
            foreach (var (x, z, down) in corners)
                vertices.Add(new TrackVertex(middle + right * x + on * z - new float3(0f, down, 0f), normal, down == 0f && normal.Y > 0.5f ? new float2(x, z) : new float2(x + z, down), new float2(code, seed)));
            TrackMesh.Quad(vertices, indices, first, first + 1, first + 2, first + 3);
        }

        const float Deep = 0.022f;
        Side(new float3(0f, 1f, 0f), [(a, -half, 0f), (b, -half, 0f), (b, half, 0f), (a, half, 0f)]);
        Side(on, [(a, half, 0f), (b, half, 0f), (b, half, Deep), (a, half, Deep)]);
        Side(on * -1f, [(a, -half, 0f), (b, -half, 0f), (b, -half, Deep), (a, -half, Deep)]);
        Side(right, [(b, -half, 0f), (b, half, 0f), (b, half, Deep), (b, -half, Deep)]);
        Side(right * -1f, [(a, -half, 0f), (a, half, 0f), (a, half, Deep), (a, -half, Deep)]);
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

    /// Which corners of a stand's model are its rods' and their jaws': how far along the track each one's rod is, and whether it's its inner end's;
    /// not a number for the rest. (Each piece of the model joined up that reaches out past the housings to where the jaws are.)
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ModelFile.Shape, (float Z, bool Inner)[]> Rods = [];

    private static (float Z, bool Inner)[] RodsOf(ModelFile.Shape shape)
    {
        var (points, joined) = (shape.Positions, Enumerable.Range(0, shape.Positions.Length).ToArray());
        int Root(int k)
        {
            while (joined[k] != k)
                k = joined[k] = joined[joined[k]];
            return k;
        }

        var first = new Dictionary<(int, int, int), int>();
        for (var k = 0; k < points.Length; k++)
        {
            var place = ((int)MathF.Round(points[k].X * 2e4f), (int)MathF.Round(points[k].Y * 2e4f), (int)MathF.Round(points[k].Z * 2e4f));
            if (first.TryGetValue(place, out var same))
                joined[Root(k)] = Root(same);
            else
                first[place] = k;
        }

        for (var k = 0; k + 2 < shape.Indices.Length; k += 3)
        {
            joined[Root((int)shape.Indices[k])] = Root((int)shape.Indices[k + 1]);
            joined[Root((int)shape.Indices[k + 1])] = Root((int)shape.Indices[k + 2]);
        }

        var rods = Enumerable.Repeat((float.NaN, false), points.Length).ToArray();
        foreach (var piece in Enumerable.Range(0, points.Length).GroupBy(Root))
        {
            var (low, high) = (piece.Min(k => points[k].X), piece.Max(k => points[k].X));
            // (Past the housings (0.11 m), in line with a rod and no wider than a jaw: not the base or its bolts, nor a case.)
            var (near, far) = (piece.Min(k => points[k].Z), piece.Max(k => points[k].Z));
            var middle = (near + far) * 0.5f;
            if (low > -0.17f || far - near > 0.12f || high > 0.05f || MathF.Min(MathF.Abs(middle), MathF.Min(MathF.Abs(middle - LockAlong), MathF.Abs(middle - DetectAlong))) > 0.02f)
                continue;
            foreach (var k in piece)
                rods[k] = (middle, high > -0.12f && points[k].X > high - 0.006f);
        }

        return rods;
    }

    /// A stand's model with its rods and jaws moved toward the track, each as far as it's to go by how far along the track it is.
    private static ModelFile.Shape Slid(ModelFile.Shape shape, Func<float, float> out_)
    {
        var rods = Rods.GetValue(shape, RodsOf);
        if (!Array.Exists(rods, r => !float.IsNaN(r.Z)))
            return shape;
        return shape with { Positions = [.. shape.Positions.Select((p, k) => float.IsNaN(rods[k].Z) ? p : p + new float3((rods[k].Inner ? RodIn : 0f) - out_(rods[k].Z), 0f, 0f))] };
    }

    /// The hand throw's lever turned about its hub by degrees: swung about the way along the track (out toward up), rolled about the
    /// way out from it, then yawed about the vertical.
    private static ModelFile.Shape Swung(ModelFile.Shape shape, float3 degrees, float3 hub)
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
