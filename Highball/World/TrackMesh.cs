using System.Runtime.InteropServices;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using RailWerkz.Core.IO;
using RailWerkz.Core.Logging;
using RailWerkz.Vulkan;

namespace Highball.World;

[StructLayout(LayoutKind.Sequential)]
public struct TrackVertex(float3 position, float3 normal, float2 uv, float2 material)
{
    public float3 Position = position;
    public float3 Normal = normal;
    /// Where on its texture, in metres (track.frag scales them for each category); a model's, its own.
    public float2 Uv = uv;
    /// Its material code (MaterialLibrary.Code: track.frag's part, and its look, 0 for the part's own use) and a number from 0 to 1 that
    /// picks among the look's materials (a tie's from its instance). A
    /// model's: whether it's a lit lens, and its lamp; or, below zero, its material's roughness negated (PlacedModels' ownRoughness).
    public float2 Material = material;

    public static readonly VertexAttribute[] Layout = [new(0, 3, 0), new(1, 3, 12), new(2, 2, 24), new(3, 2, 32)];
}

/// One copy of a model where it lies (tie.vert): a tie, a turnout's or diamond's timber, or a plate. The middle of its top (metres from
/// its tile's south-west corner), the number that picks its variant, the way it's turned to (flat, a unit vector: x east, z south: the
/// way the track runs, or a plate's rail), and how much it's stretched across (a timber's length, a wide plate's width).
[StructLayout(LayoutKind.Sequential)]
public struct TieInstance(float3 top, float seed, float2 direction, float stretch = 1f, float roll = 0f)
{
    public float4 TopSeed = new(top.X, top.Y, top.Z, seed);
    public float2 Direction = direction;

    /// How much it's stretched across, and how far it's rolled (the sine of the angle; plus: its right end up, on canted track).
    public float2 Stretch = new(stretch, roll);

    /// Its tie's look and its plates' (MaterialLibrary: their segment's TrackMaterials), 0 for their uses' own.
    public float2 Looks;

    public static readonly VertexAttribute[] Layout = [new(4, 4, 0), new(5, 2, 16), new(6, 2, 24), new(7, 2, 32)];

    /// One at a place, turned a way, so stretched across: its variant picked by where it is.
    public static TieInstance At(float3 top, (double X, double Z) way, float stretch = 1f) =>
        new(top, TrackMesh.Hash((int)MathF.Round(top.X * 41f) * 73856093 ^ (int)MathF.Round(top.Z * 41f) * 19349663), new float2((float)way.X, (float)way.Z), stretch);
}

/// A tile's cells of copies (where each cell's start in its list, how many, and the box round them).
public sealed record InstanceCells(TieInstance[] Sorted, (int First, int Count, float3 Min, float3 Max)[] Cells);

/// A tile's track: its ballast and rails (vertices, indices, lowest and highest point); its plain track's ties, its turnouts' and
/// diamonds' timbers (ties stretched, no plates of their own), and their plates, each a cell of the tile at a time.
public sealed record BuiltTrack(TrackVertex[] Vertices, uint[] Indices, float Low, float High, InstanceCells Ties, InstanceCells Timbers, InstanceCells Plates);

/// The track's 3D shape, a tile at a time, built from its segments (each a Trackbed.Piece: its shape and the heights at its ends, which
/// are its formation's): North American standard track, 136 lb rail on 7 x 9 in by 8 ft 6 in wood ties every 19.5 in, on tie plates,
/// in 12 in of ballast under the ties, its crib nearly to their tops and its shoulders a foot past their ends, sloping 1 in 2 down to the
/// formation. Rails at standard gauge (4 ft 8.5 in between the heads' inner faces). A straight's ballast and rails are one piece each
/// end to end; a curve's go in pieces about 2 m long. Positions in metres from the tile's south-west corner (x east, z south), y up.
/// The ballast's texture is a trackbed's, laid along the track and across it by how far from the centreline a place is (one repeat,
/// centred on it, so its dark middle lies between the rails and its rusted bands under them).
///
/// The ties aren't built here, only where each lies (TieInstance): every TieSpacing along each segment from its start, so the ballast's
/// painted ties far off (track.frag) fall where they are. They're drawn as copies of one tie with its two plates (Assembly, from
/// Content/Meshes/Track), grouped by CellSize cells so only those near the camera are drawn at all.
public static class TrackMesh
{
    private enum Category { Ballast, Sleepers, BasePlate, RailBase, RailHead, Painted }

    // The track's dimensions, metres, across from its centreline and up from its formation.
    internal const float BallastUnder = 0.305f, TieDepth = 0.178f, TieSpacing = 0.495f;

    /// How high the plate model's rail seat is over its base (the flat between its shoulders, plate.glb's).
    private const float PlateSeat = 0.016f;
    internal const float TieLength = 2.591f, Crib = BallastUnder + TieDepth - 0.025f, Shoulder = TieLength * 0.5f + 0.305f;
    private const float RailHeight = 0.1857f, HeadWidth = 0.0746f, Gauge = 1.435f;
    private const float RailCentre = (Gauge + HeadWidth) * 0.5f;
    private const float TieTop = BallastUnder + TieDepth, RailFoot = TieTop + PlateSeat;

    /// How high the rail tops stand over the track's grade (its formation).
    internal const float RailTop = RailFoot + RailHeight;

    /// How big a cell of a tile's ties is (metres a side).
    public const float CellSize = 128f;

    /// The ballast across, right to left over its top (counter-clockwise: outward is to the right of each edge as it goes): over a
    /// bridge's deck as it is; on the ground, its toes run on out over the formation as loose stones spilled past them (Spill).
    private static readonly float2[] BallastProfile =
        RoundBallast([new(Shoulder + Crib * 2f, 0f), new(Shoulder, Crib), new(-Shoulder, Crib), new(-Shoulder - Crib * 2f, 0f)]);
    private static readonly float2[] GroundBallastProfile =
        RoundBallast([new(Shoulder + Crib * 2f, 0f), new(Shoulder, Crib), new(-Shoulder, Crib), new(-Shoulder - Crib * 2f, 0f)], Spill);

    /// A bed on the ground (track.frag): how far past its toes its loose stones spill over the formation (metres), how high over the
    /// formation they're laid (clear of the ground's own surface there), and how far up its sides from its toes (metres across) is told
    /// apart, where the ground shows between its stones.
    internal const float Spill = 0.75f, SpillLift = 0.02f, ToeReach = 0.95f;

    /// What's added to a bed's number where it lies on the ground (track.frag's GroundBed: past its oil's whole numbers): its toes and
    /// its spill blend into the ground there.
    internal const float GroundBed = 4f;

    /// Where a place across a ground bed is (its profile's, as RoundBallast laid it with Spill; x across it) from its nearer toe, as
    /// track.frag reads it off its material's code: from its spill's outer edge (0) to ToeReach up from the toe (0.45, as far as it
    /// goes), so the code still rounds to its own.
    internal static float ToeCode(float2[] profile, float x)
    {
        var (a, b) = (profile[0].X, profile[^1].X);
        var fromEdge = MathF.Min((x - a) * MathF.Sign(profile[1].X - a), (x - b) * MathF.Sign(profile[^2].X - b));
        return 0.45f * Math.Clamp(fromEdge / (Spill + ToeReach), 0f, 1f);
    }

    /// How far back from each of a ballast bed's corners its rounding starts (metres), its top's shoulders and its toes.
    private const float BallastRound = 0.2f;

    /// A ballast bed's section rounded (either way across): each corner, its shoulders and its toes (where it meets the formation,
    /// as though the formation ran on out level), taken back as far as BallastRound either side and a point between, on the curve
    /// the corner pulls toward; corners it hardly turns at (the middle of a turnout's top) kept as they are. Drawn with each point's
    /// normal between its two edges' (PointNormals), so the light rolls over the shoulder instead of breaking at it.
    /// With spill, each toe run on out over the formation that far, a hair over it (SpillLift).
    internal static float2[] RoundBallast(float2[] corners, float spill = 0f)
    {
        static float2 Toward(float2 from, float2 to, float d)
        {
            var (x, y) = (to.X - from.X, to.Y - from.Y);
            var l = MathF.Sqrt(x * x + y * y);
            return new float2(from.X + x / l * d, from.Y + y / l * d);
        }

        // (Each toe given a neighbour beyond it, out on the level, so it's rounded like the rest.)
        var n = corners.Length;
        var all = new List<float2> { new(corners[0].X + MathF.Sign(corners[0].X - corners[1].X), corners[0].Y) };
        all.AddRange(corners);
        all.Add(new float2(corners[n - 1].X + MathF.Sign(corners[n - 1].X - corners[n - 2].X), corners[n - 1].Y));
        var result = new List<float2>();
        for (var k = 1; k < all.Count - 1; k++)
        {
            var (before, at, after) = (all[k - 1], all[k], all[k + 1]);
            var (ax, ay, bx, by) = (at.X - before.X, at.Y - before.Y, after.X - at.X, after.Y - at.Y);
            var turn = MathF.Abs(ax * by - ay * bx) / (MathF.Sqrt(ax * ax + ay * ay) * MathF.Sqrt(bx * bx + by * by));
            if (turn < 0.05f)
            {
                result.Add(at);
                continue;
            }

            var (a, b) = (Toward(at, before, BallastRound), Toward(at, after, BallastRound));
            result.Add(a);
            result.Add(new float2((a.X + b.X) * 0.25f + at.X * 0.5f, (a.Y + b.Y) * 0.25f + at.Y * 0.5f));
            result.Add(b);
        }

        if (spill > 0f)
        {
            var (first, last) = (corners[0], corners[n - 1]);
            result[0] = new float2(result[0].X, SpillLift);
            result[^1] = new float2(result[^1].X, SpillLift);
            result.Insert(0, new float2(first.X + MathF.Sign(first.X - corners[1].X) * spill, SpillLift));
            result.Add(new float2(last.X + MathF.Sign(last.X - corners[n - 2].X) * spill, SpillLift));
        }

        return [.. result];
    }

    /// Each point's normal of a section, between its edges' (each edge's given), so a curved section shades smooth.
    internal static float2[] PointNormals(float2[] points, Func<float2, float2, float2> edgeNormal)
    {
        var normals = new float2[points.Length];
        for (var k = 0; k < points.Length; k++)
        {
            var sum = new float2(0f, 0f);
            if (k > 0)
                sum += edgeNormal(points[k - 1], points[k]);
            if (k < points.Length - 1)
                sum += edgeNormal(points[k], points[k + 1]);
            var l = MathF.Max(MathF.Sqrt(sum.X * sum.X + sum.Y * sum.Y), 1e-6f);
            normals[k] = new float2(sum.X / l, sum.Y / l);
        }

        return normals;
    }

    /// 136RE rail across its middle, counter-clockwise from its foot's left edge, up from its foot: its foot thin at its edges and
    /// thickening to the web, the web, the head's underside sloping out from it, the head's sides drawing in to its flat running
    /// surface; and which of its edges is that running surface (the rest its sides, web and foot).
    private static readonly float2[] RailProfile =
    [
        new(-0.0762f, 0f), new(0.0762f, 0f), new(0.0762f, 0.011f), new(0.0084f, 0.032f), new(0.0084f, 0.1352f), new(0.041f, 0.1517f),
        new(0.032f, RailHeight), new(-0.032f, RailHeight), new(-0.041f, 0.1517f), new(-0.0084f, 0.1352f), new(-0.0084f, 0.032f),
        new(-0.0762f, 0.011f),
    ];

    private static bool HeadEdge(int k) => k == 6;

    /// A tile's track built (route tile; its pieces of track; the number that picks the ballast's variant).
    public static BuiltTrack Build(Tile tile, List<Trackbed.Piece> pieces, List<TurnoutPlan> turnouts, List<DiamondPlan> diamonds, float ballastSeed)
    {
        var vertices = new List<TrackVertex>();
        var indices = new List<uint>();
        var ties = new List<TieInstance>();
        var (timbers, plates) = (new List<TieInstance>(), new List<TieInstance>());
        var (x0, z0) = (tile.I * Tiles.Size, -tile.J * Tiles.Size);
        for (var p = 0; p < pieces.Count; p++)
        {
            var piece = pieces[p];
            var part = piece.Part;
            var clips = piece.Clips ?? [];
            var length = part.Length;
            if (length < 0.05)
                continue;
            // (Its ties as near TieSpacing apart as a whole number of them fits its run: so they run on evenly through the joints of
            // its run, and runs meet half a gap either side. Along measured on the run, scaled to that spacing: the painted ties far
            // off fall where these do.)
            var run = piece.Profile.Run.Length;
            var spacing = run / Math.Max(1.0, Math.Round(run / TieSpacing));
            var scale = TieSpacing / spacing;
            var frames = Frames(piece, 0.0, 1.0, x0, z0, length, scale);

            var seed = Hash(p * 7919 + 17);
            // (Through a turnout its own bed is laid instead, as wide as both routes; a turnout's inner rail over its stretch is its own:
            // only what's outside them here.)
            void Outside(IEnumerable<(double From, double To)> taken, float2[] profile, float offset, float lift, bool closed, bool flat, Func<int, float> category,
                float number, bool toes = false)
            {
                var gaps = Outsides(taken);
                if (gaps.Count == 1 && gaps[0] == (0.0, 1.0))
                    Extrude(vertices, indices, frames, profile, offset, lift, closed, flat, category, number, toes);
                else
                    foreach (var (t0, t1) in gaps)
                        if ((t1 - t0) * length > 0.05)
                            Extrude(vertices, indices, Frames(piece, t0, t1, x0, z0, length, scale), profile, offset, lift, closed, flat, category, number, toes);
            }

            // (What it's made of where it's been set (TrackMaterials): its looks; the ballast's number carries how much oil's on it, whole
            // numbers (track.frag), as its pick's the rest.)
            var look = piece.Look;
            int LookOf(string? set, string use) => set is null ? 0 : MaterialLibrary.LookOf(set, use);
            var ballastCode = MaterialLibrary.Code((int)Category.Ballast, LookOf(look?.Ballast, "Track.Ballast"));
            var railBase = MaterialLibrary.Code((int)Category.RailBase, LookOf(look?.Rail, "Track.RailBase"));
            var head = MaterialLibrary.Code((int)Category.RailHead, 0);
            var tieLooks = new float2(LookOf(look?.Ties, "Track.Ties"), LookOf(look?.Plates, "Track.TiePlates"));
            // (On the ground, its toes and spill blending into it; over a bridge, plain.)
            var (beds, bridged, oil) = (piece.Ballast ?? [], piece.Bridged ?? [], (int)(look?.Oil ?? Grime.None));
            if (!piece.RailsOnly)
                Outside([.. beds, .. bridged.Where(b => piece.Decked?.Contains(b) != true)], GroundBallastProfile, 0f, 0f, false, true, _ => ballastCode, ballastSeed + oil + GroundBed, true);
            bridged = [.. bridged.Where(b => piece.Decked?.Contains(b) != true)];
            if (bridged.Length > 0 && !piece.RailsOnly)
                Outside([.. beds, .. Outsides(bridged)], BallastProfile, 0f, 0f, false, true, _ => ballastCode, ballastSeed + oil);
            foreach (var side in piece.Railless ? default : (ReadOnlySpan<float>)[-RailCentre, RailCentre])
            {
                var sign = MathF.Sign(side);
                Outside(clips.Where(c => c.Rail != 0f && MathF.Sign(c.Rail) == sign).Select(c => (c.From, c.To)), RailProfile, side, RailFoot, true, false,
                    k => HeadEdge(k) ? head : railBase, seed);
            }

            if (piece.Paved != Paving.None)
                PavedStrip.Build(piece, x0, z0, vertices, indices);
            if (piece.RailsOnly)
                continue;
            var (s0, s1) = (piece.Profile.S0, piece.Profile.S1);
            var (first, last) = ((int)Math.Ceiling(Math.Min(s0, s1) / spacing - 0.5), (int)Math.Floor(Math.Max(s0, s1) / spacing - 0.5));
            for (var k = first; k <= last; k++)
            {
                var t = ((k + 0.5) * spacing - s0) / (s1 - s0);
                if (t < 0.0 || t >= 1.0 || Array.Exists(clips, c => t >= c.From && t <= c.To))
                    continue;
                var (centre, side, _) = Frame(piece, t, x0, z0, scale);
                var (dx, dz) = part.DirectionAt(t);
                ties.Add(new TieInstance(centre + Up(side) * TieTop, Hash(p * 104729 + k * 31 + 7), new float2((float)dx, (float)dz), roll: side.Y) { Looks = tieLooks });
            }
        }

        foreach (var turnout in turnouts)
            TurnoutMesh.Build(turnout, x0, z0, vertices, indices, timbers, plates, ballastSeed);
        foreach (var diamond in diamonds)
            DiamondMesh.Build(diamond, x0, z0, vertices, indices, timbers, plates, ballastSeed);

        var (low, high) = (float.MaxValue, float.MinValue);
        foreach (var v in vertices)
            (low, high) = (MathF.Min(low, v.Position.Y), MathF.Max(high, v.Position.Y));
        return new BuiltTrack([.. vertices], [.. indices], vertices.Count > 0 ? low : 0f, vertices.Count > 0 ? high : 0f, Cells(ties), Cells(timbers), Cells(plates));
    }

    /// What's left of 0 to 1 outside some stretches (shares), in order.
    private static List<(double From, double To)> Outsides(IEnumerable<(double From, double To)> stretches)
    {
        var gaps = new List<(double, double)>();
        var at = 0.0;
        foreach (var (from, to) in stretches.Where(s => s.To > s.From).OrderBy(s => s.From))
        {
            if (from > at)
                gaps.Add((at, Math.Min(from, 1.0)));
            at = Math.Max(at, to);
        }

        if (at < 1.0)
            gaps.Add((at, 1.0));
        return gaps;
    }

    /// Copies sorted by the cell they're in, and each cell's run of them and the box round them (each one's reach past its middle
    /// allowed: a tie's half length, stretched as it is).
    private static InstanceCells Cells(List<TieInstance> ties)
    {
        static (int, int) CellOf(TieInstance t) => ((int)MathF.Floor(t.TopSeed.X / CellSize), (int)MathF.Floor(t.TopSeed.Z / CellSize));
        var sorted = ties.OrderBy(t => CellOf(t)).ToArray();
        var cells = new List<(int, int, float3, float3)>();
        for (var start = 0; start < sorted.Length;)
        {
            var cell = CellOf(sorted[start]);
            var end = start;
            var (min, max) = (new float3(float.MaxValue), new float3(float.MinValue));
            for (; end < sorted.Length && CellOf(sorted[end]) == cell; end++)
            {
                var half = TieLength * 0.5f * sorted[end].Stretch.X;
                var reach = new float3(half, TieDepth, half);
                var at = new float3(sorted[end].TopSeed.X, sorted[end].TopSeed.Y, sorted[end].TopSeed.Z);
                (min, max) = (Min(min, at - reach), Max(max, at + reach));
            }

            cells.Add((start, end - start, min, max));
            start = end;
        }

        return new InstanceCells(sorted, [.. cells]);
    }

    private static float3 Min(float3 a, float3 b) => new(MathF.Min(a.X, b.X), MathF.Min(a.Y, b.Y), MathF.Min(a.Z, b.Z));
    private static float3 Max(float3 a, float3 b) => new(MathF.Max(a.X, b.X), MathF.Max(a.Y, b.Y), MathF.Max(a.Z, b.Z));

    /// The mesh copies are drawn with: a tie model (across x, along z; lowered so its top is at its origin, where the instance puts the
    /// tie's top) and its two plates on that top under the rails (the plate model, its base at its origin, its seat centred); or a tie
    /// alone (a timber's), or a plate alone, centred (one of a turnout's or diamond's, under its rail). The tie's ground Sleepers, the
    /// plates' BasePlate; their variant from the instance.
    public static (TrackVertex[] Vertices, uint[] Indices) Assembly(string? tie, string? plate, bool pair = true)
    {
        var vertices = new List<TrackVertex>();
        var indices = new List<uint>();
        void Add(ModelFile.Shape shape, float3 move, Category category)
        {
            var first = (uint)vertices.Count;
            for (var k = 0; k < shape.Positions.Length; k++)
                vertices.Add(new TrackVertex(shape.Positions[k] + move, shape.Normals[k], BoxUv(shape.Positions[k], shape.Normals[k]), new float2((float)category, 0f)));
            indices.AddRange(shape.Indices.Select(i => first + i));
        }

        if (tie is not null)
        {
            var tieShape = ModelFile.Read(tie);
            Add(tieShape, new float3(0f, -tieShape.Positions.Max(p => p.Y), 0f), Category.Sleepers);
        }

        if (plate is not null)
        {
            var plates = ModelFile.Read(plate);
            foreach (var x in pair ? (ReadOnlySpan<float>)[-RailCentre, RailCentre] : [0f])
                Add(plates, new float3(x, 0f, 0f), Category.BasePlate);
        }

        return ([.. vertices], [.. indices]);
    }

    /// The frames from one share of the way along a part to another: about every 2 m on a curve; on a straight, as few as keep a
    /// straight line from one to the next within SectionSag of its height and its rails' (two, on a steady grade; more where it bends in
    /// height: a vertical curve, a reverse route easing off a straight's height, a diamond's level, or where a curve's cant's run off
    /// along it starts or ends), its ties being laid on its height itself.
    private static (float3 Centre, float3 Side, float Along)[] Frames(Trackbed.Piece piece, double t0, double t1, double x0, double z0, double length,
        double scale)
    {
        return [.. Stations(piece, t0, t1).Select(t => Frame(piece, t, x0, z0, scale))];
    }

    /// Where Frames puts them: shares of the way along the part.
    internal static double[] Stations(Trackbed.Piece piece, double t0, double t1)
    {
        var length = piece.Part.Length;
        if (piece.Part.Bends)
        {
            var rings = Math.Max(2, (int)Math.Ceiling((t1 - t0) * length / 2.0) + 1);
            return [.. Enumerable.Range(0, rings).Select(r => t0 + (t1 - t0) * r / (rings - 1))];
        }

        // (Its height every 5 m or so, then only the sections it takes: from each kept one, on to the furthest a line to which stays
        // within SectionSag of every height between.)
        var count = Math.Max(1, (int)Math.Ceiling((t1 - t0) * length / 5.0));
        var samples = Enumerable.Range(0, count + 1).Select(k => t0 + (t1 - t0) * k / count)
            .Select(t => (T: t, Y: piece.HeightAt(t), Rise: Math.Sin(piece.RollAt(t)) * TrackCant.RailCentres * 0.5)).ToArray();
        var kept = new List<double> { samples[0].T };
        var from = 0;
        while (from < count)
        {
            var to = from + 1;
            while (to < count && Fits(from, to + 1))
                to++;
            kept.Add(samples[to].T);
            from = to;
        }

        return [.. kept];

        bool Fits(int a, int b)
        {
            for (var k = a + 1; k < b; k++)
            {
                var share = (samples[k].T - samples[a].T) / (samples[b].T - samples[a].T);
                if (Math.Abs(samples[k].Y - (samples[a].Y + (samples[b].Y - samples[a].Y) * share)) > SectionSag
                    || Math.Abs(samples[k].Rise - (samples[a].Rise + (samples[b].Rise - samples[a].Rise) * share)) > SectionSag)
                    return false;
            }

            return true;
        }
    }

    /// The paints a painted model's parts are named for (Fixed_<Paint>), in track.frag's order; and the number that picks one.
    internal static readonly string[] Paints = ["Iron", "Yellow", "Red", "Teal", "Grey", "Brass", "Concrete", "Galv", "Black", "White", "Wood", "Green", "Lens",
        "SignalRed", "SignalYellow", "SignalGreen"];

    internal static float PaintNumber(int paint) => (paint + 0.5f) / 16f;

    /// How far a straight line between two sections along a track may leave its height (metres).
    private const double SectionSag = 0.005;


    /// A rail along rings of its own (a turnout's: each its foot's middle, the way to its right, how far along, and its section there:
    /// how much of its width, moved across how far (a switch point planed to its back), and how much of its height).
    public static void ExtrudeRail(List<TrackVertex> vertices, List<uint> indices,
        List<(float3 Centre, float3 Side, float Along, float Scale, float Shift, float Low)> rings, float slantStart = 0f, float slantEnd = 0f)
    {
        var profile = RailProfile;
        // (Its first and last sections cut on a slant: each corner moved along by so much for every metre it's to the right.)
        float3 Cut(int ring, float3 side, float across) =>
            ring == 0 ? new float3(side.Z, 0f, -side.X) * (slantStart * across) : ring == rings.Count - 1 ? new float3(side.Z, 0f, -side.X) * (slantEnd * across) : default;
        var round = profile.Length > 0 ? MathF.Sqrt(MathF.Pow(profile[1].X - profile[0].X, 2f) + MathF.Pow(profile[1].Y - profile[0].Y, 2f)) : 0f;
        for (var k = 1; k < profile.Length; k++)
        {
            var (a, b) = (profile[k], profile[(k + 1) % profile.Length]);
            var (ex, ey) = (b.X - a.X, b.Y - a.Y);
            var edge = MathF.Sqrt(ex * ex + ey * ey);
            var (nx, ny) = (ey / edge, -ex / edge);
            var material = new float2((float)(HeadEdge(k) ? Category.RailHead : Category.RailBase), 0.5f);
            var first = (uint)vertices.Count;
            for (var r = 0; r < rings.Count; r++)
            {
                var (centre, side, along, scale, shift, low) = rings[r];
                var normal = side * nx + new float3(0f, ny, 0f);
                var (ua, ub) = (a.X * scale + shift, b.X * scale + shift);
                vertices.Add(new TrackVertex(centre + side * ua + Cut(r, side, ua) + new float3(0f, a.Y * low, 0f), normal, new float2(along, round), material));
                vertices.Add(new TrackVertex(centre + side * ub + Cut(r, side, ub) + new float3(0f, b.Y * low, 0f), normal, new float2(along, round + edge), material));
            }

            for (var r = 0; r + 1 < rings.Count; r++)
            {
                var i = first + (uint)r * 2;
                Quad(vertices, indices, i, i + 1, i + 3, i + 2);
            }

            round += edge;
        }

        // (Its ends closed: a fan from the middle of its section, facing back along it at the start and on at the end. Its section's
        // seen whole from that middle, so the fan covers it.)
        if (rings.Count < 2)
            return;
        foreach (var (ring, next) in (ReadOnlySpan<(int, int)>)[(0, 1), (rings.Count - 1, rings.Count - 2)])
        {
            var (centre, side, along, scale, shift, low) = rings[ring];
            var d = centre - rings[next].Centre;
            var facing = d * (1f / MathF.Max(MathF.Sqrt(d.X * d.X + d.Y * d.Y + d.Z * d.Z), 1e-6f));
            var material = new float2((float)Category.RailBase, 0.5f);
            var middle = (uint)vertices.Count;
            vertices.Add(new TrackVertex(centre + side * shift + Cut(ring, side, shift) + new float3(0f, RailHeight * 0.5f * low, 0f), facing, new float2(along, 0f), material));
            foreach (var p in profile)
            {
                var u = p.X * scale + shift;
                vertices.Add(new TrackVertex(centre + side * u + Cut(ring, side, u) + new float3(0f, p.Y * low, 0f), facing, new float2(along + p.X, p.Y), material));
            }
            for (var k = 0; k < profile.Length; k++)
            {
                var (a, b) = (middle + 1 + (uint)k, middle + 1 + (uint)((k + 1) % profile.Length));
                var (pa, pb, pc) = (vertices[(int)middle].Position, vertices[(int)a].Position, vertices[(int)b].Position);
                var (e1, e2) = (pb - pa, pc - pa);
                var cross = new float3(e1.Y * e2.Z - e1.Z * e2.Y, e1.Z * e2.X - e1.X * e2.Z, e1.X * e2.Y - e1.Y * e2.X);
                indices.AddRange(cross.X * facing.X + cross.Y * facing.Y + cross.Z * facing.Z >= 0f ? [middle, a, b] : [middle, b, a]);
            }
        }
    }

    /// Where a model's corner is on its texture, in metres, laid on from the side it faces most: its top and bottom along x and z, its
    /// sides along x (or z, its ends) and up. (The models' own coordinates are an atlas for their own images; the track's textures tile,
    /// so they're laid on by size, a tie's grain, its texture's u, along its length.)
    internal static float2 BoxUv(float3 p, float3 n)
    {
        var (ax, ay, az) = (MathF.Abs(n.X), MathF.Abs(n.Y), MathF.Abs(n.Z));
        return ay >= ax && ay >= az ? new float2(p.X, p.Z) : ax >= az ? new float2(p.Z, p.Y) : new float2(p.X, p.Y);
    }

    /// Where a share t of the way along a part is (from the tile's corner, at its formation's height there), which way's to its right
    /// (a unit vector: flat, or where it's canted tipped up or down with it), and how far along it that is. Canted, it's rolled about
    /// its low rail: its middle raised half the cant, its right tipped by the roll (Up: what's up across it then).
    private static (float3 Centre, float3 Side, float Along) Frame(Trackbed.Piece piece, double t, double x0, double z0, double scale)
    {
        var (x, z) = piece.Part.At(t);
        var (dx, dz) = piece.Part.DirectionAt(t);
        var along = (piece.Profile.S0 + (piece.Profile.S1 - piece.Profile.S0) * t) * scale;
        var roll = piece.RollAt(t);
        var (sin, cos) = (Math.Sin(roll), Math.Cos(roll));
        var raise = Math.Abs(sin) * TrackCant.RailCentres * 0.5;
        return (new float3((float)(x - x0), (float)(piece.HeightAt(t) + raise), (float)(z - z0)), new float3((float)(-dz * cos), (float)sin, (float)(dx * cos)),
            (float)along);
    }

    /// What's up across a frame whose right's tipped as a side is (TrackMesh.Frame): straight up where it's flat.
    private static float3 Up(float3 side)
    {
        var flat = MathF.Sqrt(side.X * side.X + side.Z * side.Z);
        return flat < 1e-6f ? new float3(0f, 1f, 0f) : new float3(-side.X * side.Y / flat, flat, -side.Z * side.Y / flat);
    }

    /// A profile drawn along the frames, so far to the side and so far up: each edge of it its own strip (flat across, so its corners
    /// stay sharp); a closed profile's last edge back to its first too, except its bottom (its first edge: what it stands on). Texture
    /// along in metres along the part, and across in metres round the profile (or, flat, how far to the side). With toes, a ground bed's:
    /// each point's place from its nearer toe on its code (ToeCode).
    private static void Extrude(List<TrackVertex> vertices, List<uint> indices, (float3 Centre, float3 Side, float Along)[] frames, float2[] profile,
        float offset, float lift, bool closed, bool flat, Func<int, float> code, float seed, bool toes = false)
    {
        var edges = closed ? profile.Length : profile.Length - 1;
        var round = 0f;
        // (A bed's shaded smooth across its edges; a rail's faces flat.)
        var smooth = flat ? PointNormals(profile, (a, b) =>
        {
            var (x, y) = (b.X - a.X, b.Y - a.Y);
            var l = MathF.Sqrt(x * x + y * y);
            return new float2(y / l, -x / l);
        }) : null;
        for (var k = 0; k < edges; k++)
        {
            var (a, b) = (profile[k], profile[(k + 1) % profile.Length]);
            var (ex, ey) = (b.X - a.X, b.Y - a.Y);
            var edge = MathF.Sqrt(ex * ex + ey * ey);
            if (closed && k == 0)
            {
                round += edge;
                continue;
            }

            // (Counter-clockwise, its outside is to the right of each edge as it goes.)
            var (nx, ny) = (ey / edge, -ex / edge);
            var (materialA, materialB) = toes
                ? (new float2(code(k) + ToeCode(profile, a.X), seed), new float2(code(k) + ToeCode(profile, b.X), seed))
                : (new float2(code(k), seed), new float2(code(k), seed));
            var first = (uint)vertices.Count;
            var (acrossA, acrossB) = flat ? (offset + a.X, offset + b.X) : (round, round + edge);
            foreach (var (centre, tipped, along) in frames)
            {
                // (Canted, a rail's turned with the track, rigid; a bed's regraded instead: flat across, its top raised to the ties'
                // slope on the high side, its low side and its toes left where they are.)
                var (side, up) = flat ? (Flat(tipped), new float3(0f, 1f, 0f)) : (tipped, Up(tipped));
                var normal = side * nx + up * ny;
                var (normalA, normalB) = smooth is null ? (normal, normal)
                    : (side * smooth[k].X + up * smooth[k].Y, side * smooth[k + 1].X + up * smooth[k + 1].Y);
                vertices.Add(new TrackVertex(centre + side * (offset + a.X) + up * (lift + a.Y + Regrade(tipped, flat, offset + a.X, a.Y)), normalA,
                    new float2(along, acrossA), materialA));
                vertices.Add(new TrackVertex(centre + side * (offset + b.X) + up * (lift + b.Y + Regrade(tipped, flat, offset + b.X, b.Y)), normalB,
                    new float2(along, acrossB), materialB));
            }

            for (var r = 0; r + 1 < frames.Length; r++)
            {
                var i = first + (uint)r * 2;
                Quad(vertices, indices, i, i + 1, i + 3, i + 2);
            }

            round += edge;
        }
    }

    /// A tipped side made flat again (a unit vector).
    private static float3 Flat(float3 side)
    {
        var flat = MathF.Max(MathF.Sqrt(side.X * side.X + side.Z * side.Z), 1e-6f);
        return new float3(side.X / flat, 0f, side.Z / flat);
    }

    /// How far a canted bed's point is raised (metres), so far across (to the right) and up from the formation: as far as the ties'
    /// slope lifts it on the high side, back to nothing at the formation (its toes), and nothing on the low side. (The frame's middle
    /// is already raised half the cant, so this is less that.)
    private static float Regrade(float3 tipped, bool flat, float across, float up)
    {
        if (!flat || MathF.Abs(tipped.Y) < 1e-6f)
            return 0f;
        var tan = tipped.Y / MathF.Max(MathF.Sqrt(tipped.X * tipped.X + tipped.Z * tipped.Z), 1e-6f);
        var half = MathF.Abs(tipped.Y) * (float)TrackCant.RailCentres * 0.5f;
        var top = MathF.Max(0f, half + across * tan);
        return top * Math.Clamp(up / Crib, 0f, 1f) - half;
    }

    /// A quad's two triangles (its corners in order round it), wound counter-clockwise seen from the way its normal faces, as the
    /// terrain's are, so the pipeline culls their backs.
    internal static void Quad(List<TrackVertex> vertices, List<uint> indices, uint a, uint b, uint c, uint d)
    {
        var (pa, pb, pc) = (vertices[(int)a].Position, vertices[(int)b].Position, vertices[(int)c].Position);
        var (e1, e2) = (pb - pa, pc - pa);
        var cross = new float3(e1.Y * e2.Z - e1.Z * e2.Y, e1.Z * e2.X - e1.X * e2.Z, e1.X * e2.Y - e1.Y * e2.X);
        var n = vertices[(int)a].Normal;
        if (cross.X * n.X + cross.Y * n.Y + cross.Z * n.Z >= 0f)
            indices.AddRange([a, b, c, a, c, d]);
        else
            indices.AddRange([a, c, b, a, d, c]);
    }

    /// A number from 0 to 1 from a whole one, the same every time.
    internal static float Hash(int n)
    {
        var h = (uint)n * 2654435761u;
        h ^= h >> 15;
        h *= 2246822519u;
        h ^= h >> 13;
        return (h & 0xFFFFFF) / (float)0x1000000;
    }
}

/// The track's meshes round the camera, a tile each (route tiles), drawn as the guides are: each tile's from its south-west corner,
/// culled against the view. Its ties drawn as copies of one (TrackMesh.Assembly): with their plates (tie.glb) within TieNear of the
/// camera, the simpler tie alone (tie_far.glb) out to TieReach, a cell at a time; past that only painted on the ballast. Its turnouts'
/// and diamonds' timbers the same, stretched to their lengths, without plates of their own; their plates copies of the plate, within
/// TieNear.
public sealed class TrackMeshes : IDisposable
{
    /// How far from the camera ties are drawn at all (track.frag paints them past it: kept the same), and with their plates, unzoomed: a
    /// plate's a couple of pixels by there.
    public const float TieReach = 1024, PlatesReach = 256;

    /// How far they're drawn with their plates now: PlatesReach, further the more it's zoomed in (WorldRenderer.Render).
    public float TieNear { get; set; } = PlatesReach;

    /// A list of copies on the GPU, and its cells.
    private sealed record Copies(BufferEx Buffer, (int First, int Count, float3 Min, float3 Max)[] Cells);

    private sealed record Built(Mesh? Mesh, float Low, float High, Copies? Ties, Copies? Timbers, Copies? Plates);

    private readonly Dictionary<Tile, Built> _tiles = [];
    private Mesh? _near, _far, _timber, _plate;
    private bool _assembled;

    /// The route tiles with track.
    public IEnumerable<Tile> Tiles => _tiles.Keys;

    /// What was drawn last frame: tiles of ballast and rails, cells of ties, and ties with their plates and without.
    public int TilesDrawn { get; private set; }
    public int CellsDrawn { get; private set; }
    public int TiesNear { get; private set; }
    public int TiesFar { get; private set; }

    /// Counts every change to the tiles' track (the snow field's ground has it drawn in).
    public int Version { get; private set; }

    /// A tile's track taken (null or nothing in it: none), in place of what it had.
    public void Set(Tile tile, BuiltTrack? built)
    {
        Remove(tile);
        Version++;
        if (built is not { } b || b.Vertices.Length == 0)
            return;
        var mesh = Mesh.Create<TrackVertex>(b.Vertices, TrackVertex.Layout, b.Indices, later: true, name: "track.mesh");
        static Copies? Upload(InstanceCells cells, string name) =>
            cells.Sorted.Length > 0 ? new Copies(Buffers.UploadLater(MemoryMarshal.AsBytes(cells.Sorted.AsSpan()), VkBufferUsageFlags.VertexBufferBit, name), cells.Cells) : null;
        _tiles[tile] = new Built(mesh, b.Low, b.High, Upload(b.Ties, "track.ties"), Upload(b.Timbers, "track.timbers"), Upload(b.Plates, "track.plates"));
    }

    public void Remove(Tile tile)
    {
        if (!_tiles.Remove(tile, out var gone))
            return;
        Version++;
        gone.Mesh?.Dispose();
        foreach (var copies in (ReadOnlySpan<Copies?>)[gone.Ties, gone.Timbers, gone.Plates])
            if (copies is { Buffer: var buffer })
                Gpu.Defer(buffer.Dispose);
    }

    /// A tile's corner relative to the camera (the terrain source's origin: which route tile is its (0, 0)).
    private static float3 OffsetOf(Tile tile, Tile origin, double cx, double cy, double cz) =>
        new((float)((tile.I - origin.I) * World.Tiles.Size - cx), (float)-cy, (float)(-(tile.J - origin.J) * World.Tiles.Size - cz));

    /// Draws the tiles that could reach into a map (SunShadows' snow field ground: inCascade a place relative to the camera and how far
    /// round it); push as Draw's.
    public void DrawCasters(CommandBuffer cmd, Tile origin, double cx, double cy, double cz, Func<float3, float, bool> inCascade, Action<float3> push)
    {
        foreach (var (tile, built) in _tiles)
        {
            if (built.Mesh is not { } mesh)
                continue;
            var offset = OffsetOf(tile, origin, cx, cy, cz);
            var centre = offset + new float3((float)World.Tiles.Size * 0.5f, (built.Low + built.High) * 0.5f, (float)-World.Tiles.Size * 0.5f);
            if (!inCascade(centre, (float)World.Tiles.Size * 0.75f + (built.High - built.Low)))
                continue;
            push(offset);
            mesh.Draw(cmd);
        }
    }

    /// Draws the tiles' ballast and rails in view. The pipeline's bound; push writes each tile's corner relative to the camera.
    public void Draw(CommandBuffer cmd, Tile origin, double cx, double cy, double cz, ViewCone view, Action<float3> push)
    {
        TilesDrawn = 0;
        foreach (var (tile, built) in _tiles)
        {
            if (built.Mesh is not { } mesh)
                continue;
            var offset = OffsetOf(tile, origin, cx, cy, cz);
            var centre = offset + new float3((float)World.Tiles.Size * 0.5f, (built.Low + built.High) * 0.5f, (float)-World.Tiles.Size * 0.5f);
            if (!view.Sees(centre, (float)World.Tiles.Size * 0.75f + (built.High - built.Low)))
                continue;
            push(offset);
            mesh.Draw(cmd);
            TilesDrawn++;
        }
    }

    /// Draws the ties of the cells within TieReach of the camera and in view: those within TieNear with their plates, the rest the
    /// simple tie. The ties' pipeline's bound; push as Draw's.
    public void DrawTies(CommandBuffer cmd, Tile origin, double cx, double cy, double cz, ViewCone view, Action<float3> push)
    {
        if (!_assembled)
        {
            _assembled = true;
            try
            {
                Mesh Of((TrackVertex[] Vertices, uint[] Indices) model) => Mesh.Create<TrackVertex>(model.Vertices, TrackVertex.Layout, model.Indices, later: true, name: "track.mesh");
                var (tie, plate) = (ContentPath.Get("Meshes/Track/tie.glb"), ContentPath.Get("Meshes/Track/plate.glb"));
                _near = Of(TrackMesh.Assembly(tie, plate));
                _far = Of(TrackMesh.Assembly(ContentPath.Get("Meshes/Track/tie_far.glb"), null));
                _timber = Of(TrackMesh.Assembly(tie, null));
                _plate = Of(TrackMesh.Assembly(null, plate, false));
            }
            catch (Exception e)
            {
                Log.Warn($"Track ties: {e.Message}");
            }
        }

        (CellsDrawn, TiesNear, TiesFar) = (0, 0, 0);
        if (_near is null || _far is null || _timber is null || _plate is null)
            return;
        var stride = Marshal.SizeOf<TieInstance>();
        foreach (var (tile, built) in _tiles)
        {
            var offset = OffsetOf(tile, origin, cx, cy, cz);
            var pushed = false;
            // (A list's cells in view and within reach, each drawn with the near mesh or the far (none: not drawn that far).)
            void Draw(Copies? copies, Mesh near, Mesh? far)
            {
                if (copies is null)
                    return;
                foreach (var (first, count, min, max) in copies.Cells)
                {
                    var (lo, hi) = (offset + min, offset + max);
                    var d = new float3(MathF.Max(0f, MathF.Max(lo.X, -hi.X)), MathF.Max(0f, MathF.Max(lo.Y, -hi.Y)), MathF.Max(0f, MathF.Max(lo.Z, -hi.Z)));
                    var distance = MathF.Sqrt(d.X * d.X + d.Y * d.Y + d.Z * d.Z);
                    var size = hi - lo;
                    var mesh = distance < TieNear ? near : far;
                    if (mesh is null || distance > TieReach || !view.Sees((lo + hi) * 0.5f, MathF.Sqrt(size.X * size.X + size.Y * size.Y + size.Z * size.Z) * 0.5f))
                        continue;
                    if (!pushed)
                    {
                        push(offset);
                        pushed = true;
                    }

                    mesh.DrawInstances(cmd, copies.Buffer, (long)first * stride, count);
                    CellsDrawn++;
                    if (mesh == near)
                        TiesNear += count;
                    else
                        TiesFar += count;
                }
            }

            Draw(built.Ties, _near, _far);
            Draw(built.Timbers, _timber, _far);
            Draw(built.Plates, _plate, null);
        }
    }

    public void Dispose()
    {
        foreach (var tile in _tiles.Keys.ToList())
            Remove(tile);
        _near?.Dispose();
        _far?.Dispose();
        _timber?.Dispose();
        _plate?.Dispose();
    }
}
