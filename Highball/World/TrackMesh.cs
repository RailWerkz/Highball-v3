using System.Runtime.InteropServices;
using Brutal;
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

    /// Its ballast's look, 0 for its use's own, for the loose stones round it (stone.vert); under 0 where it lies on none.
    public float Bed;

    /// Which of the worn wood ties it is (ties.glb's, from 1), below zero for one a timber's cut from (its plates anywhere along it);
    /// TrackMesh.CastShape for a cast concrete one; 0 for anything else: a plate, a light.
    public float Shape;

    /// 1 where its rails have anchors against it, either side (ties.glsl), else 0; and 2 more where an oil mat's laid over it between the
    /// rails, 4 more outside them (LayMat): its spikes driven right down, and no loose stones up through it (stones.glsl).
    public float Anchored;

    /// How far from its middle its ballast's shoulders are, to its left and its right (metres; under 0 where one's past its middle), for the
    /// loose stones round it; both 0 where a plain tie's (or level all along it, a diamond's timber's).
    public float2 Shoulders;

    public static readonly VertexAttribute[] Layout = [new(4, 4, 0), new(5, 2, 16), new(6, 2, 24), new(7, 2, 32), new(8, 1, 40), new(9, 1, 44), new(10, 1, 48), new(11, 2, 52)];

    /// One at a place, turned a way, so stretched across: its variant picked by where it is.
    public static TieInstance At(float3 top, (double X, double Z) way, float stretch = 1f) =>
        new(top, TrackMesh.Hash((int)MathF.Round(top.X * 41f) * 73856093 ^ (int)MathF.Round(top.Z * 41f) * 19349663), new float2((float)way.X, (float)way.Z), stretch);
}

/// A tile's cells of copies (where each cell's start in its list, how many, and the box round them), each cell's in the order of their
/// shapes (TieInstance.Shape).
public sealed record InstanceCells(TieInstance[] Sorted, (int First, int Count, float3 Min, float3 Max)[] Cells);

/// A tile's track: its ballast and rails (vertices, indices, lowest and highest point); its plain track's ties, its turnouts' and
/// diamonds' timbers (ties stretched, no plates of their own), and their plates, and jointed rail's joints, each a cell of the tile at a
/// time.
public sealed record BuiltTrack(TrackVertex[] Vertices, uint[] Indices, float Low, float High, InstanceCells Ties, InstanceCells Timbers, InstanceCells Plates,
    InstanceCells Joints);

/// The track's 3D shape, a tile at a time, built from its segments (each a Trackbed.Piece: its shape and the heights at its ends, which
/// are its formation's): North American standard track, 136 lb rail on 7 x 9 in by 8 ft 6 in wood ties every 19.5 in, on tie plates,
/// or clipped to cast concrete ones every 24 in (Cast),
/// in 12 in of ballast under the ties, its crib nearly to their tops and its shoulders a foot past their ends, sloping 1 in 2 down to the
/// formation. Rails at standard gauge (4 ft 8.5 in between the heads' inner faces). A straight's ballast and rails are one piece each
/// end to end; a curve's go in pieces about 2 m long. Positions in metres from the tile's south-west corner (x east, z south), y up.
/// The ballast's texture is laid from the world, not along the track, so it runs on through every joint, turnout and track beside
/// (track.frag); how far across from the centreline a place is dirties it between the rails.
///
/// The ties aren't built here, only where each lies (TieInstance): every TieSpacing along each segment from its start, so the ballast's
/// painted ties far off (track.frag) fall where they are. They're drawn as copies of one tie with its two plates (Assembly, from
/// Content/Meshes/Track), grouped by CellSize cells so only those near the camera are drawn at all.
public static class TrackMesh
{
    /// An oil mat's felt (LayMat): track.frag's Mat.
    private const int MatPart = 16;

    private enum Category { Ballast, Sleepers, BasePlate, RailBase, RailHead, Painted }

    // The track's dimensions, metres, across from its centreline and up from its formation.
    internal const float BallastUnder = 0.305f, TieDepth = 0.178f, TieSpacing = 0.495f;

    /// How far apart concrete ties are laid (24 in).
    internal const float CastSpacing = 0.61f;

    /// How high the rail's foot is over the ties' tops: the plates' seat (fastenings.glb's).
    internal const float PlateSeat = 0.016f;
    internal const float TieLength = 2.591f, Crib = BallastUnder + TieDepth - 0.025f, Shoulder = TieLength * 0.5f + 0.305f;
    internal const float RailHigh = 0.1857f, TieWidth = 0.229f;
    private const float RailHeight = RailHigh, HeadWidth = 0.0746f, Gauge = 1.435f;
    internal const float RailCentre = (Gauge + HeadWidth) * 0.5f;
    private const float TieTop = BallastUnder + TieDepth, RailFoot = TieTop + PlateSeat;

    /// How far over the track's grade the top of a tie is at its middle: a concrete tie's is waisted there (concrete_ties.py).
    public static float TieMiddle(bool cast) => cast ? TieTop - 0.035f : TieTop;

    /// How high the rail tops stand over the track's grade (its formation).
    internal const float RailTop = RailFoot + RailHeight;

    /// How big a cell of a tile's ties is (metres a side).
    public const float CellSize = 64f;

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

    /// And what's added to it under concrete ties, past those (track.frag's CastBed: painted far off as they're laid).
    internal const float CastBed = 8f;

    /// A bed under concrete ties dips between the rails, as low as they do there: how far out (metres) its top's points are and how far
    /// down (stones.glsl's bedDip: kept the same); and how far in from the ends of a stretch it's eased down from level, so it meets any
    /// other's there.
    private static readonly float2[] Dip = [new(0.62f, 0f), new(0.54f, 0.008f), new(0.34f, 0.032f), new(0.26f, 0.036f)];
    private const double DipEase = 0.3;

    /// A bed's section with those points put into its top, down as far as they dip or level still.
    private static float2[] WithDip(float2[] profile, bool dipped)
    {
        var half = profile.Length / 2;
        float2 At(float2 p, float side) => new(p.X * side, profile[half].Y - (dipped ? p.Y : 0f));
        var first = MathF.Sign(profile[0].X);
        return [.. profile[..half], .. Dip.Select(p => At(p, first)), .. Dip.Reverse().Select(p => At(p, -first)), .. profile[half..]];
    }

    /// Whether track's ties are cast concrete: set so for the ride, or made of nothing but concrete.
    internal static bool Cast(TieKind ties, TrackMaterials? look) => ties == TieKind.Concrete || look?.Ties is { } named && AllConcrete(named);

    private static bool AllConcrete(string materials)
    {
        var count = Math.Max(1, materials.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length);
        return Enumerable.Range(0, count).All(k => MaterialLibrary.Picked(materials, "Track.Ties", (k + 0.5f) / count) is { Kind: "Concrete" });
    }

    /// Where a segment's ties are along its run: from where, how far apart, and how many from there (each half a gap in). Wood ones as near
    /// TieSpacing apart as a whole number of them fits the whole run; concrete ones as near CastSpacing as fits the segment itself, so
    /// they keep clear of wood ones laid on from either end of it.
    internal static (double Start, double Spacing, int Count) TiesAlong(SegmentProfile profile, bool cast)
    {
        var length = cast ? Math.Abs(profile.S1 - profile.S0) : profile.RunLength;
        var count = (int)Math.Max(1.0, Math.Round(length / (cast ? CastSpacing : TieSpacing)));
        return (cast ? Math.Min(profile.S0, profile.S1) : 0.0, length / count, count);
    }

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

    /// Half of the 136RE rail's section, from its foot's edge up to its head's top (across from its middle and up from its foot, inches):
    /// its foot thin at its edges and thickening to the web, the web, the head's underside sloping out from it, its sides, and its
    /// corners rounding in to its running surface.
    private static readonly float2[] HalfRail =
    [
        new(3f, 0f), new(3f, 0.42f), new(0.62f, 1.19f), new(0.36f, 2.4f), new(0.40f, 5f), new(1.38f, 5.76f), new(1.47f, 6f), new(1.42f, 6.72f),
        new(1.18f, 7.14f), new(0.625f, 7.3125f),
    ];

    /// The rail's whole section (metres), counter-clockwise from its foot's left edge; and which of its edges are its head's top, from
    /// one side's upper corner round to the other's (track.frag shines those where the wheels run; the rest its sides, web and foot).
    private static readonly float2[] RailProfile =
    [
        new(-HalfRail[0].X * 0.0254f, 0f), .. HalfRail.Select(p => new float2(p.X * 0.0254f, p.Y * 0.0254f)),
        .. HalfRail.Skip(1).Reverse().Select(p => new float2(-p.X * 0.0254f, p.Y * 0.0254f)),
    ];

    /// How far round its section the middle of a rail's top is (track.frag's RailTopMiddle).
    internal const float RailTopMiddle = 0.4234f;

    /// Added to the right rail's sides' code, so its marks aren't the left's (track.frag's vToe).
    internal const float RightRail = 0.2f;

    private static bool HeadEdge(int k) => k >= HalfRail.Length - 2 && k <= HalfRail.Length + 2;

    /// The normals at each of the rail's edges' two ends: between it and the edge it meets there, where they turn only a little, so its
    /// head's corners and its web's foot shade round; its own where they turn sharply (under its head too, or the web'd shade as if it faced down).
    private static readonly (float2 A, float2 B)[] RailNormals = SectionNormals(RailProfile);

    private static (float2 A, float2 B)[] SectionNormals(float2[] profile)
    {
        var n = profile.Length;
        var edges = Enumerable.Range(0, n).Select(k =>
        {
            var (a, b) = (profile[k], profile[(k + 1) % n]);
            var (x, y) = (b.X - a.X, b.Y - a.Y);
            var l = MathF.Max(MathF.Sqrt(x * x + y * y), 1e-6f);
            return new float2(y / l, -x / l);
        }).ToArray();
        float2 Between(int own, int other)
        {
            var (a, b) = (edges[own], edges[(other + n) % n]);
            if (a.X * b.X + a.Y * b.Y < 0.65f)
                return a;
            var (x, y) = (a.X + b.X, a.Y + b.Y);
            var l = MathF.Sqrt(x * x + y * y);
            return new float2(x / l, y / l);
        }

        return [.. Enumerable.Range(0, n).Select(k => (Between(k, k - 1), Between(k, k + 1)))];
    }

    /// A rail's end closed, facing a way: its section (each corner's place given) filled straight across from side to side, level by level.
    private static void CapRail(List<TrackVertex> vertices, List<uint> indices, Func<float2, float3> place, float3 facing, float along, float code, float seed)
    {
        var first = (uint)vertices.Count;
        var half = HalfRail.Length;
        for (var k = 0; k < half; k++)
            foreach (var p in (ReadOnlySpan<float2>)[RailProfile[k == 0 ? 0 : 2 * half - k], RailProfile[k + 1]])
                vertices.Add(new TrackVertex(place(p), facing, new float2(along + p.X, p.Y), new float2(code, seed)));
        for (var k = 0; k + 1 < half; k++)
        {
            var i = first + (uint)k * 2;
            QuadOut(vertices, indices, i, i + 1, i + 3, i + 2);
        }
    }

    /// How far a bed runs on level past its track's end, before it slopes down to the ground as its sides do (metres).
    private const float EndRun = 0.3f;

    /// A ground bed finished past its track's end: on level a little way (EndRun), then down to the formation and spilling over it just as
    /// its sides do, its corners rounded. From the end's frame, onward the way out of the track there; its section where it leaves the
    /// track exactly the bed's own.
    private static void EndBed(List<TrackVertex> vertices, List<uint> indices, (float3 Centre, float3 Side, float Along) frame, float3 onward, float2[] profile,
        float code, float seed)
    {
        const int Corner = 5;
        var (centre, tipped, along) = frame;
        var side = Flat(tipped);
        // (One side of the section, from its spill's edge up to where its top's level; and as it goes round: the way out at each place.)
        var half = profile[..(profile.Length / 2)];
        var core = MathF.Abs(half[^1].X);
        var normals = PointNormals(profile, (a, b) =>
        {
            var (x, y) = (b.X - a.X, b.Y - a.Y);
            var l = MathF.Sqrt(x * x + y * y);
            return new float2(y / l, -x / l);
        });
        var sign = MathF.Sign(half[0].X);
        var round = new List<(float X, float Z, float OutX, float OutZ)> { (core, 0f, 1f, 0f) };
        for (var k = 0; k <= Corner; k++)
        {
            var (sin, cos) = MathF.SinCos(MathF.PI * 0.5f * k / Corner);
            round.Add((core, EndRun, cos, sin));
        }

        for (var k = Corner; k >= 0; k--)
        {
            var (sin, cos) = MathF.SinCos(MathF.PI * 0.5f * k / Corner);
            round.Add((-core, EndRun, -cos, sin));
        }

        round.Add((-core, 0f, -1f, 0f));
        // (Its texture runs on along the track, the way its distance does.)
        var ahead = new float3(side.Z, 0f, -side.X);
        var way = ahead.X * onward.X + ahead.Z * onward.Z >= 0f ? 1f : -1f;
        TrackVertex At(float x, float z, float y, float3 normal, float toe) =>
            new(centre + side * x + onward * z + new float3(0f, y + Regrade(tipped, true, x, y), 0f), normal, new float2(along + way * z, x), new float2(code + toe, seed));

        var first = (uint)vertices.Count;
        foreach (var (x, z, ox, oz) in round)
            for (var i = 0; i < half.Length; i++)
            {
                var past = MathF.Abs(half[i].X) - core;
                var n = normals[i];
                var normal = side * (ox * n.X * sign) + onward * (oz * n.X * sign) + new float3(0f, n.Y, 0f);
                vertices.Add(At(x + ox * past, z + oz * past, half[i].Y, normal, ToeCode(profile, half[i].X)));
            }

        for (var r = 0; r + 1 < round.Count; r++)
            for (var i = 0; i + 1 < half.Length; i++)
            {
                var a = first + (uint)(r * half.Length + i);
                var b = a + (uint)half.Length;
                QuadOut(vertices, indices, a, a + 1, b + 1, b);
            }

        // (Its top, inside them.)
        var (top, up) = ((uint)vertices.Count, new float3(0f, 1f, 0f));
        foreach (var (x, z) in (ReadOnlySpan<(float, float)>)[(core, 0f), (-core, 0f), (-core, EndRun), (core, EndRun)])
            vertices.Add(At(x, z, half[^1].Y, up, ToeCode(profile, half[^1].X)));
        QuadOut(vertices, indices, top, top + 1, top + 2, top + 3);
    }

    /// A quad wound as Quad does, one whose first triangle has no size (a corner come to a point) too: turned by its two diagonals.
    internal static void QuadOut(List<TrackVertex> vertices, List<uint> indices, uint a, uint b, uint c, uint d)
    {
        var (p, q) = (vertices[(int)c].Position - vertices[(int)a].Position, vertices[(int)d].Position - vertices[(int)b].Position);
        var face = new float3(p.Y * q.Z - p.Z * q.Y, p.Z * q.X - p.X * q.Z, p.X * q.Y - p.Y * q.X);
        var out_ = vertices[(int)a].Normal + vertices[(int)c].Normal;
        if (face.X * out_.X + face.Y * out_.Y + face.Z * out_.Z < 0f)
            Quad(vertices, indices, a, d, c, b);
        else
            Quad(vertices, indices, a, b, c, d);
    }

    /// A tile's track built (route tile; its pieces of track; the number that picks the ballast's variant).
    public static BuiltTrack Build(Tile tile, List<Trackbed.Piece> pieces, List<TurnoutPlan> turnouts, List<DiamondPlan> diamonds, float ballastSeed)
    {
        var vertices = new List<TrackVertex>();
        var indices = new List<uint>();
        var ties = new List<TieInstance>();
        // (Oil mats' own, put first, so the ballast under them's hidden before it's shaded.)
        var mats = new List<uint>();
        var (timbers, plates, joints) = (new List<TieInstance>(), new List<TieInstance>(), new List<TieInstance>());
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
            // (Its head's the rail's look too, for its corners past where the wheels shine it: track.frag.)
            var head = MaterialLibrary.Code((int)Category.RailHead, LookOf(look?.Rail, "Track.RailBase"));
            var wooden = WoodenTies(look?.Ties);
            var cast = piece.Concrete;
            var tieLooks = new float2(cast && (look?.Ties is not { } named || !AllConcrete(named)) ? MaterialLibrary.Look("Track.ConcreteTies") : LookOf(look?.Ties, "Track.Ties"), LookOf(look?.Plates, "Track.TiePlates"));
            var bedLook = piece.Railless ? -1f : LookOf(look?.Ballast, "Track.Ballast");
            // (On the ground, its toes and spill blending into it; over a bridge, plain.)
            var (beds, bridged, oil) = (piece.Ballast ?? [], piece.Bridged ?? [], (int)(look?.Oil ?? Grime.None));
            var bed = ballastSeed + oil + (cast ? CastBed : 0f);
            void Bed(IEnumerable<(double From, double To)> taken, float2[] profile, float number, bool toes)
            {
                if (!cast)
                {
                    Outside(taken, profile, 0f, 0f, false, true, _ => ballastCode, number, toes);
                    return;
                }

                var (level, dipped) = (WithDip(profile, false), WithDip(profile, true));
                foreach (var (t0, t1) in Outsides(taken))
                {
                    var stretch = (t1 - t0) * length;
                    if (stretch <= 0.05)
                        continue;
                    var ease = Math.Min(DipEase, stretch * 0.25) / length;
                    (float3, float3, float)[] all = [Frame(piece, t0, x0, z0, scale), .. Frames(piece, t0 + ease, t1 - ease, x0, z0, length, scale), Frame(piece, t1, x0, z0, scale)];
                    Extrude(vertices, indices, all, dipped, 0f, 0f, false, true, _ => ballastCode, number, toes, level);
                }
            }

            if (!piece.RailsOnly)
                Bed([.. beds, .. bridged.Where(b => piece.Decked?.Contains(b) != true)], GroundBallastProfile, bed + GroundBed, true);
            bridged = [.. bridged.Where(b => piece.Decked?.Contains(b) != true)];
            if (bridged.Length > 0 && !piece.RailsOnly)
                Bed([.. beds, .. Outsides(bridged)], BallastProfile, bed, false);
            foreach (var side in piece.Railless ? default : (ReadOnlySpan<float>)[-RailCentre, RailCentre])
            {
                var sign = MathF.Sign(side);
                Outside(clips.Where(c => c.Rail != 0f && MathF.Sign(c.Rail) == sign).Select(c => (c.From, c.To)), RailProfile, side, RailFoot, true, false,
                    k => HeadEdge(k) ? head : railBase + (side > 0f ? RightRail : 0f), seed);
            }

            // (Where the track ends: its rails' ends closed, and its bed finished past them.)
            foreach (var t in (ReadOnlySpan<double>)[0.0, 1.0])
            {
                if (!(t < 0.5 ? piece.Ends.From : piece.Ends.To))
                    continue;
                var end = Frame(piece, t, x0, z0, scale);
                var (dx, dz) = part.DirectionAt(t);
                var onward = new float3((float)dx, 0f, (float)dz) * (t < 0.5 ? -1f : 1f);
                bool Reaches(IEnumerable<(double From, double To)> taken) => Outsides(taken).Exists(g => t < 0.5 ? g.From <= 0.0 : g.To >= 1.0);
                foreach (var rail in piece.Railless ? default : (ReadOnlySpan<float>)[-RailCentre, RailCentre])
                    if (Reaches(clips.Where(c => c.Rail != 0f && MathF.Sign(c.Rail) == MathF.Sign(rail)).Select(c => (c.From, c.To))))
                        CapRail(vertices, indices, p => end.Centre + end.Side * (rail + p.X) + Up(end.Side) * (RailFoot + p.Y), onward, end.Along, railBase, seed);
                if (!piece.RailsOnly && Reaches([.. beds, .. piece.Bridged ?? []]))
                    EndBed(vertices, indices, end, onward, GroundBallastProfile, ballastCode, bed + GroundBed);
            }

            if (piece.Paved != Paving.None)
                PavedStrip.Build(piece, x0, z0, vertices, indices);
            if (piece.RailsOnly)
                continue;
            var (s0, s1) = (piece.Profile.S0, piece.Profile.S1);
            var (start, apart, count) = TiesAlong(piece.Profile, cast);
            var (first, last) = ((int)Math.Ceiling((Math.Min(s0, s1) - start) / apart - 0.5), (int)Math.Floor((Math.Max(s0, s1) - start) / apart - 0.5));
            var mat = look?.Mat ?? OilMat.None;
            var matted = mat switch { OilMat.Full => 6f, OilMat.Between => 2f, _ => 0f };
            if (mat != OilMat.None)
                foreach (var (t0, t1) in Outsides(clips.Select(c => (c.From, c.To))))
                    LayMat(vertices, mats, joints, piece, t0, t1, mat == OilMat.Full, start, apart, count, x0, z0, scale, (int)(look?.Oil ?? Grime.None), tieLooks);
            for (var k = first; k <= last; k++)
            {
                var t = (start + (k + 0.5) * apart - s0) / (s1 - s0);
                if (t < 0.0 || t >= 1.0 || Array.Exists(clips, c => t >= c.From && t <= c.To))
                    continue;
                var (centre, side, _) = Frame(piece, t, x0, z0, scale);
                var (dx, dz) = part.DirectionAt(t);
                var seed_ = Hash(p * 104729 + k * 31 + 7);
                var wood = !cast && wooden(seed_);
                ties.Add(new TieInstance(centre + Up(side) * TieTop, seed_, new float2((float)dx, (float)dz), roll: side.Y)
                    { Looks = tieLooks, Bed = bedLook, Shape = wood ? ShapeOf(seed_, TieShares) : CastShape, Anchored = (wood && (k & 1) == 0 ? 1f : 0f) + matted });
            }

            // (Jointed rail's joints: where the ride has them (TrackIrregularity), the right rail's half a rail on from the left's; none at a
            // segment's very ends, or where the rail's another's.)
            if (piece.Jointed && !piece.Railless && piece.Paved == Paving.None)
                foreach (var side in (ReadOnlySpan<float>)[-RailCentre, RailCentre])
                    for (var at = side > 0f ? Sim.TrackIrregularity.RailLength * 0.5 : Sim.TrackIrregularity.RailLength; at < part.Length - JointHalf; at += Sim.TrackIrregularity.RailLength)
                    {
                        var (t, half) = (at / part.Length, JointHalf / part.Length);
                        if (Array.Exists(clips, c => c.Rail != 0f && MathF.Sign(c.Rail) == MathF.Sign(side) && t + half >= c.From && t - half <= c.To))
                            continue;
                        var (centre, across, _) = Frame(piece, t, x0, z0, scale);
                        var (dx, dz) = part.DirectionAt(t);
                        joints.Add(new TieInstance(centre + across * side + Up(across) * RailFoot, Hash(p * 7919 + (int)(at * 8.0)), new float2((float)dx, (float)dz), roll: across.Y) { Looks = tieLooks });
                    }
        }

        foreach (var turnout in turnouts)
            TurnoutMesh.Build(turnout, x0, z0, vertices, indices, timbers, plates, ballastSeed, fittings: joints);
        foreach (var diamond in diamonds)
            DiamondMesh.Build(diamond, x0, z0, vertices, indices, timbers, plates, ballastSeed, joints);

        var woodenTimbers = WoodenTies(null);
        foreach (ref var timber in CollectionsMarshal.AsSpan(timbers))
            timber.Shape = woodenTimbers(timber.TopSeed.W) ? -ShapeOf(timber.TopSeed.W, TimberShares) : 0f;

        indices.InsertRange(0, mats);
        var (low, high) = (float.MaxValue, float.MinValue);
        foreach (var v in vertices)
            (low, high) = (MathF.Min(low, v.Position.Y), MathF.Max(high, v.Position.Y));
        return new BuiltTrack([.. vertices], [.. indices], vertices.Count > 0 ? low : 0f, vertices.Count > 0 ? high : 0f, Cells(ties), Cells(timbers), Cells(plates), Cells(joints));
    }

    /// An oil mat's bolts on each tie, metres across from the track's middle: between the rails, and outside them (track.frag's MatBolts).
    internal static readonly float[] MatBolts = [-0.52f, 0f, 0.52f], MatBoltsOutside = [-1.2f, -1.0f, 1.0f, 1.2f];

    /// An oil mat's cloth from the track's middle out: how far across (metres), and how high over the ties' tops it is there on a tie and
    /// midway between two. Up over the plates and spikes (fastenings.glb) and the rail's foot to its web; and from its other side out to
    /// short of the ties' ends. (The bed's 25 mm under the ties' tops.)
    private static readonly (float X, float Tie, float Gap)[] MatInside =
        [(0f, 0.0105f, -0.016f), (0.30f, 0.0105f, -0.016f), (0.55f, 0.012f, -0.006f), (0.59f, 0.037f, 0.008f), (0.665f, 0.060f, 0.050f), (0.70f, 0.062f, 0.056f), (0.744f, 0.0645f, 0.0645f)];
    private static readonly (float X, float Tie, float Gap)[] MatOutside =
        [(0.766f, 0.0645f, 0.0645f), (0.81f, 0.060f, 0.054f), (0.865f, 0.050f, 0.036f), (0.925f, 0.036f, 0.008f), (0.97f, 0.0107f, -0.006f), (1.10f, 0.0105f, -0.016f), (1.248f, 0.0105f, -0.016f)];

    /// The same on concrete ties: on a board laid between two of them, and on the tie midway to the next board, over its clips (concrete_tie.glb).
    private static readonly (float X, float Tie, float Gap)[] MatInsideCast =
        [(0f, 0.0105f, -0.024f), (0.28f, 0.0105f, -0.024f), (0.42f, 0.0105f, -0.002f), (0.54f, 0.012f, 0.018f), (0.585f, 0.030f, 0.075f), (0.665f, 0.060f, 0.077f), (0.705f, 0.062f, 0.077f), (0.744f, 0.0645f, 0.0645f)];
    private static readonly (float X, float Tie, float Gap)[] MatOutsideCast =
        [(0.766f, 0.0645f, 0.0645f), (0.804f, 0.060f, 0.077f), (0.865f, 0.050f, 0.077f), (0.925f, 0.036f, 0.077f), (0.97f, 0.0107f, 0.022f), (1.10f, 0.0105f, 0.0165f), (1.248f, 0.0105f, 0.0165f)];

    /// How thick an oil mat's edges are, and how far past the last tie's middle it's cut (metres). How much higher one roll's end lies over the
    /// last's, and over how many ties that's gone; how many ties a roll's laid over (100 ft), wood and concrete, and how many further on those
    /// outside the rails end.
    private const float MatThick = 0.008f, MatPast = 0.15f, MatLap = 0.006f, MatLapOver = 1.5f;
    private const int MatRoll = 62, MatRollCast = 50, MatRollOutside = 20;

    /// A board an oil mat's bolted to between concrete ties (a 4 x 6): how high its top is over the ties' and half how wide it is (metres).
    private const float BoardTop = 0.002f, BoardHalf = 0.07f;

    /// An oil mat laid on a piece's ties from one share of the way along it to another: flat over each tie, sagging between it and the next by
    /// its own amount, its edges turned down; cut just past a tie where the track's own ties stop, on to the segment's end elsewhere (the next
    /// one's meets it there: the ties run on through). On concrete ties it's bolted to boards laid between them instead (counted as the ties are
    /// here, half a tie on). A new roll every 100 ft, its end over the last's. Its texture along in ties (TieSpacing or CastSpacing each, one's
    /// middle at each whole number) and across from the track's middle, both in metres, so track.frag knows where its bolts are; its number how
    /// much oil's on it, 4 more on concrete ties, and its roll's own number past that. Its bolts and boards are copies (Fittings).
    private static void LayMat(List<TrackVertex> vertices, List<uint> indices, List<TieInstance> fittings, Trackbed.Piece piece, double t0, double t1, bool full, double start, double apart, int count,
        double x0, double z0, double scale, int oil, float2 looks)
    {
        var cast = piece.Concrete;
        if (cast)
            start -= apart * 0.5;
        var (roll, spacing) = cast ? (MatRollCast, CastSpacing) : (MatRoll, TieSpacing);
        var (s0, s1) = (piece.Profile.S0, piece.Profile.S1);
        double TieAt(double t) => (s0 + (s1 - s0) * t - start) / apart - 0.5;
        double ShareAt(double tie) => (start + (tie + 0.5) * apart - s0) / (s1 - s0);
        var (from, to) = (Math.Min(TieAt(t0), TieAt(t1)), Math.Max(TieAt(t0), TieAt(t1)));
        var (lowEnd, highEnd) = s1 > s0 ? (t0 <= 0.0, t1 >= 1.0) : (t1 >= 1.0, t0 <= 0.0);
        // (On concrete ties where the track itself ends, at the last board between two.)
        if (cast)
            (lowEnd, highEnd) = (lowEnd && !(s1 > s0 ? piece.Ends.From : piece.Ends.To), highEnd && !(s1 > s0 ? piece.Ends.To : piece.Ends.From));
        if (!lowEnd)
            from = Math.Ceiling(from + 0.01) - MatPast / apart;
        if (!highEnd)
            to = Math.Floor(to - 0.01) + MatPast / apart;
        if (to - from < MatPast / apart)
            return;

        // (How much one roll's end lifts it at a place along: from just before a tie's bolts, the tie's first edge, on.)
        var edge = (cast ? BoardHalf : 0.1145) / apart;
        // (The first half a roll along its run; none by its run's end, where another run's meets it.)
        double RollAt(double row, int later)
        {
            var at = (row + edge + 0.001 - later) / roll - 0.5;
            return (Math.Floor(at) + 0.5) * roll + later > count - 3 ? Math.Floor(at) - 1e-6 : at;
        }

        float Lap(double row, int later) => RollAt(row, later) is var at ? MatLap * MathF.Max(0f, 1f - (float)((at - Math.Floor(at)) * roll) / MatLapOver) : 0f;

        // (Its bolts, one set at each tie; on concrete ones a board under each, the last at a segment's end the next's to lay.)
        for (var k = (int)Math.Ceiling(from - 0.001); k <= to + 0.001; k++)
        {
            var t = ShareAt(k);
            if (cast && t > 0.999)
                continue;
            t = Math.Clamp(t, 0.0, 1.0);
            var (centre, side, _) = Frame(piece, t, x0, z0, scale);
            var (dx, dz) = piece.Part.DirectionAt(t);
            void Put(int shape, float up, float2 of) => fittings.Add(new TieInstance(centre + Up(side) * (TieTop + up), Hash(k * 7919 + (int)Math.Round(s0) * 31 + 5), new float2((float)dx, (float)dz), roll: side.Y) { Looks = of, Shape = shape });
            Put(-6, Lap(k, 0), looks);
            if (full)
                Put(-7, Lap(k, MatRollOutside), looks);
            if (cast)
                Put(full ? -9 : -8, 0f, default);
        }

        // (Where it's laid across at: each tie's edges and middle, and midway between it and the next; on concrete ties each board's, and each tie's.)
        var level = cast ? 0.18 / apart : 0.5;
        List<double> RowsOf(int later)
        {
            var rows = new List<double> { from };
            for (var k = Math.Floor(from); k <= Math.Ceiling(to); k++)
                foreach (var row in cast ? (ReadOnlySpan<double>)[k - edge, k, k + edge, k + level, k + 0.5, k + 1.0 - level] : [k - edge, k, k + edge, k + 0.5])
                    if (row > from + 0.01 && row < to - 0.01)
                    {
                        // (Where a roll starts, twice: the last one's, then its own.)
                        if (Math.Floor(RollAt(row, later)) > Math.Floor(RollAt(rows[^1], later)))
                            rows.Add(row - 1e-5 - 0.001);
                        rows.Add(row);
                    }
            rows.Add(to);
            return rows;
        }

        // (Counted from a whole number of ties and of its texture's repeats back, so its numbers stay fine far along a line.)
        var whole = Math.Floor(from / 300.0) * 300.0;
        float High((float X, float Tie, float Gap) at, int column, double row, int later) => Bare(at, column, row) + Lap(row, later);
        float Bare((float X, float Tie, float Gap) at, int column, double row)
        {
            var near = Math.Round(row);
            var off = Math.Abs(row - near);
            if (off <= edge)
                return at.Tie - (float)(1.0 - off / edge) * 0.001f * Math.Clamp((0.565f - MathF.Abs(at.X)) * 20f + 1f, 0f, 1f);
            var gap = (int)Math.Floor(row);
            // (None at its run's own ends, where another run's meets it.)
            var loose = gap < 0 || gap >= count - 1 ? 0f : Hash(gap * 7919 + column * 104729 + 31) * (cast ? 0.004f : 0.014f) * Math.Clamp((at.Tie - at.Gap) / 0.02f, 0f, 1f);
            return at.Tie + (at.Gap + loose - at.Tie) * (float)Math.Min(1.0, (off - edge) / (level - edge));
        }

        void Strip((float X, float Tie, float Gap)[] across, bool cutFirst, bool cutLast, int later)
        {
            var rows = RowsOf(later);
            var n = across.Length;
            float Down(int column, double row) => High(across[column], (int)MathF.Round(MathF.Abs(across[column].X) * 1000f), row, later);
            float3 Placed((float3 Centre, float3 Side, float Along) frame, float x, float y)
            {
                var p = frame.Centre + frame.Side * x + Up(frame.Side) * (TieTop + y);
                // (Canted, the bed's level past its low rail while the ties run on down into it: never under its stones, stones.glsl's bed.)
                var raised = MathF.Abs(frame.Side.Y) * (float)(TrackCant.RailCentres * 0.5);
                if (raised > 0.001f)
                    p.Y = MathF.Max(p.Y, frame.Centre.Y - raised + Crib + MathF.Max(0f, raised + x * frame.Side.Y) + 0.008f);
                return p;
            }

            uint Corner(float3 p, float3 normal, double row, float x)
            {
                vertices.Add(new TrackVertex(p, normal, new float2((float)((row - whole) * spacing), x),
                    new float2(MatPart, oil + (cast ? 4 : 0) + 0.1f + 0.8f * Hash((int)Math.Floor(RollAt(row, later)) * 613 + later))));
                return (uint)vertices.Count - 1;
            }

            var first = (uint)vertices.Count;
            var frames = rows.ConvertAll(row => Frame(piece, ShareAt(row), x0, z0, scale));
            var ahead = s1 > s0 ? 1f : -1f;
            var laps = new List<(int Row, int Column, float3 Outward)>();
            for (var r = 0; r < rows.Count; r++)
            {
                var (dx, dz) = piece.Part.DirectionAt(ShareAt(rows[r]));
                var along = new float3((float)dx, 0f, (float)dz) * ahead;
                for (var c = 0; c < n; c++)
                {
                    // (Its slope either way: over the rows and columns either side of it, the rows by the pitch, so one segment's end is as the next's.)
                    var step = rows[r] - Math.Floor(rows[r]) is var share && (share < 0.02 || share > 0.98) ? edge : 0.13;
                    // (But not over a roll's end.)
                    var (behind, before) = (rows[r] - step, rows[r] + step);
                    if (Math.Floor(RollAt(behind, later)) < Math.Floor(RollAt(rows[r], later)))
                        behind = rows[r];
                    if (Math.Floor(RollAt(before, later)) > Math.Floor(RollAt(rows[r], later)))
                        before = rows[r];
                    var slopeAlong = (Down(c, before) - Down(c, behind)) / (float)((before - behind) * apart);
                    var (a, b) = (Math.Max(c - 1, 0), Math.Min(c + 1, n - 1));
                    var slopeAcross = (Down(b, rows[r]) - Down(a, rows[r])) / (across[b].X - across[a].X);
                    var normal = Up(frames[r].Side) - along * slopeAlong - frames[r].Side * slopeAcross;
                    normal *= 1f / MathF.Sqrt(normal.X * normal.X + normal.Y * normal.Y + normal.Z * normal.Z);
                    Corner(Placed(frames[r], across[c].X, Down(c, rows[r])), normal, rows[r], across[c].X);
                }

                // (A roll's end stood on the last's: its edge.)
                var ends = r > 0 && Math.Floor(RollAt(rows[r], later)) > Math.Floor(RollAt(rows[r - 1], later));
                for (var c = 0; r > 0 && c + 1 < n; c++)
                {
                    if (ends)
                    {
                        laps.Add((r, c, along * -1f));
                        continue;
                    }

                    var at = first + (uint)((r - 1) * n + c);
                    QuadOut(vertices, indices, at, at + 1, at + 1 + (uint)n, at + (uint)n);
                }
            }

            // (Its edges: turned down where it's cut, along it and at its ends.)
            void Edge((int Row, int Column) a, (int Row, int Column) b, float3 outward)
            {
                Span<uint> at = stackalloc uint[4];
                var k = 0;
                foreach (var ((row, column), down) in (ReadOnlySpan<((int, int), float)>)[(a, 0f), (b, 0f), (b, MatThick), (a, MatThick)])
                    at[k++] = Corner(Placed(frames[row], across[column].X, Down(column, rows[row])) - Up(frames[row].Side) * down, outward, rows[row], across[column].X + down);
                QuadOut(vertices, indices, at[0], at[1], at[2], at[3]);
            }

            foreach (var (row, column, outward) in laps)
                Edge((row, column), (row, column + 1), outward);
            foreach (var (column, cut) in (ReadOnlySpan<(int, bool)>)[(0, cutFirst), (n - 1, cutLast)])
                for (var r = 1; cut && r < rows.Count; r++)
                    Edge((r - 1, column), (r, column), frames[r].Side * MathF.Sign(across[column].X));
            foreach (var (row, way) in (ReadOnlySpan<(int, float)>)[(0, -ahead), (rows.Count - 1, ahead)])
            {
                var (dx, dz) = piece.Part.DirectionAt(ShareAt(rows[row]));
                for (var c = 0; c + 1 < n; c++)
                    Edge((row, c), (row, c + 1), new float3((float)dx, 0f, (float)dz) * way);
            }
        }

        static (float X, float Tie, float Gap) Mirrored((float X, float Tie, float Gap) p) => (-p.X, p.Tie, p.Gap);
        var (inside, outside) = cast ? (MatInsideCast, MatOutsideCast) : (MatInside, MatOutside);
        Strip([.. inside.Skip(1).Reverse().Select(Mirrored), .. inside], false, false, 0);
        if (!full)
            return;
        Strip([.. outside.Reverse().Select(Mirrored)], true, false, MatRollOutside);
        Strip(outside, false, true, MatRollOutside);
    }

    /// How many of each hundred ties are each of the worn shapes (ties.glb's, in order: sound, checked, split, split wide, an edge gone,
    /// worn round its plates, hollowed, newer); and of the timbers, only the ones worn nowhere a plate could be.
    private static readonly int[] TieShares = [16, 20, 14, 12, 12, 14, 8, 4];
    internal static readonly int[] TimberShares = [34, 40, 12, 10, 0, 0, 0, 4];

    /// Which shape a tie's number makes it, from 1.
    internal static int ShapeOf(float seed, int[] shares)
    {
        var at = Hash((int)(seed * 16777216f) * 7919 + 13) * 100f;
        for (var k = 0; k < shares.Length; k++)
            if ((at -= shares[k]) < 0f)
                return k + 1;
        return 1;
    }

    /// Whether a tie of such a number is wood, its materials these (null: the use's own).
    private static Func<float, bool> WoodenTies(string? materials) =>
        seed => MaterialLibrary.Picked(materials, "Track.Ties", seed) is { Kind: "Wood" };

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
        var sorted = ties.OrderBy(t => CellOf(t)).ThenBy(t => t.Shape).ToArray();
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

    /// How many worn wood ties ties.glb has, and how much is drawn of each (IndexOf): whole, its plates with their simple fastenings; the
    /// simpler tie, the same; and the simpler tie, its plates bare.
    internal const int Shapes = 8, Levels = 3;

    /// The cast concrete tie's number (TieInstance.Shape), past the wood ones' (ties.glsl's: kept the same).
    internal const int CastShape = Shapes + 1;

    /// Half how long a rail joint's bars are.
    private const double JointHalf = 0.46;

    /// The fastenings at one rail (fastenings.glb: the pieces of it in full, or simple; bare, the simple plate alone, always drawn), or at
    /// a tie's two, the left's turned about so its field side's out; each piece's number in its code (ties.glsl's pieceOf).
    public static (TrackVertex[] Vertices, uint[] Indices) Fastenings(Dictionary<string, ModelFile.Shape> parts, bool pair, bool simple, bool bare = false)
    {
        var (vertices, indices) = (new List<TrackVertex>(), new List<uint>());
        void Add(string name, int piece)
        {
            var shape = parts[name];
            foreach (var side in pair ? (ReadOnlySpan<float>)[-1f, 1f] : [0f])
            {
                var first = (uint)vertices.Count;
                var turn = side < 0f ? -1f : 1f;
                for (var k = 0; k < shape.Positions.Length; k++)
                {
                    var (p, n) = (shape.Positions[k], shape.Normals[k]);
                    var (at, normal) = (new float3(p.X * turn + side * RailCentre, p.Y, p.Z * turn), new float3(n.X * turn, n.Y, n.Z * turn));
                    vertices.Add(new TrackVertex(at, normal, BoxUv(at, normal), new float2((float)Category.BasePlate + piece * 0.01f, 0f)));
                }

                indices.AddRange(shape.Indices.Select(i => first + i));
            }
        }

        var (tail, past) = simple ? ("_simple", 20) : ("", 0);
        Add("plate" + tail, bare ? 0 : 1 + past);
        for (var k = 1; k <= 8 && !bare; k++)
            Add($"spike{tail}_{k}", 1 + k + past);
        for (var k = 1; k <= 2 && !bare && pair; k++)
            Add($"anchor{tail}_{k}", 9 + k + past);
        return ([.. vertices], [.. indices]);
    }

    /// What holds the rails to a concrete tie (concrete_tie.glb): the shoulders, clips, insulators and pads at its two, in full, or simple;
    /// bare, the simple shoulders alone, always drawn. Pieces 13 to 16 (ties.glsl).
    public static (TrackVertex[] Vertices, uint[] Indices) Clips(Dictionary<string, ModelFile.Shape> parts, bool simple, bool bare = false)
    {
        var (vertices, indices) = (new List<TrackVertex>(), new List<uint>());
        (string Name, int Piece)[] pieces = bare ? [("shoulder_simple", 0)]
            : simple ? [("shoulder_simple", 33), ("clip_simple_1", 34), ("clip_simple_2", 34)]
            : [("shoulder", 13), ("clip_1", 14), ("clip_2", 14), ("insulator", 15), ("pad", 16)];
        foreach (var (name, piece) in pieces)
            foreach (var turn in (ReadOnlySpan<float>)[-1f, 1f])
            {
                var (shape, first) = (parts[name], (uint)vertices.Count);
                for (var k = 0; k < shape.Positions.Length; k++)
                {
                    var (p, n) = (shape.Positions[k], shape.Normals[k]);
                    var (at, normal) = (new float3((p.X + RailCentre) * turn, p.Y, p.Z * turn), new float3(n.X * turn, n.Y, n.Z * turn));
                    vertices.Add(new TrackVertex(at, normal, BoxUv(at, normal), new float2((float)Category.BasePlate + piece * 0.01f, 0f)));
                }

                indices.AddRange(shape.Indices.Select(i => first + i));
            }

        return ([.. vertices], [.. indices]);
    }

    /// A tie's model as it is, its top at its origin and its own texture's places, in metres.
    public static (TrackVertex[] Vertices, uint[] Indices) Tie(ModelFile.Shape model) =>
        ([.. model.Positions.Select((p, k) => new TrackVertex(p, model.Normals[k], model.Uvs[k], new float2((float)Category.Sleepers, 0f)))], [.. model.Indices.Select(k => (uint)k)]);

    /// A rail joint: its bars and bolts, and the gap between its rails' ends (ties.glsl's piece 12: track.frag blacks it).
    public static (TrackVertex[] Vertices, uint[] Indices) Joint(Dictionary<string, ModelFile.Shape> parts)
    {
        var (vertices, indices) = (new List<TrackVertex>(), new List<uint>());
        foreach (var (name, piece) in (ReadOnlySpan<(string, int)>)[("joint", 0), ("joint_gap", 12)])
        {
            var (shape, first) = (parts[name], (uint)vertices.Count);
            for (var k = 0; k < shape.Positions.Length; k++)
                vertices.Add(new TrackVertex(shape.Positions[k], shape.Normals[k], BoxUv(shape.Positions[k], shape.Normals[k]), new float2((float)Category.BasePlate + piece * 0.01f, 0f)));
            indices.AddRange(shape.Indices.Select(i => first + i));
        }

        return ([.. vertices], [.. indices]);
    }

    /// What's drawn at a turnout, told apart by a copy's shape: a rail joint (0), a bolt's nut on a rail's web (-1), a pair of spikes at
    /// a rail's foot, in full and simple (-2; ties.glsl's piece 17), a stock rail's brace (-3), a guard rail's block with its bolt (-4), and a
    /// switch point's heel's block with its bolts and bar (-5): each one's range of the one mesh's indices.
    public static (TrackVertex[] Vertices, uint[] Indices, (int First, int Count)[] Ranges) Fittings(Dictionary<string, ModelFile.Shape> parts)
    {
        var (vertices, indices) = Joint(parts);
        var (all, order) = (vertices.ToList(), indices.ToList());
        var ranges = new List<(int, int)> { (0, order.Count) };
        foreach (var pieces in (ReadOnlySpan<(string, int)[]>)[[("frog_bolt", 0)], [("spike_1", 17), ("spike_2", 17), ("spike_simple_1", 37), ("spike_simple_2", 37)],
            [("rail_brace", 0)], [("guard_block", 0)], [("heel_block", 0)]])
        {
            var start = order.Count;
            foreach (var (name, piece) in pieces)
            {
                var (shape, first) = (parts[name], (uint)all.Count);
                for (var k = 0; k < shape.Positions.Length; k++)
                    all.Add(new TrackVertex(shape.Positions[k], shape.Normals[k], BoxUv(shape.Positions[k], shape.Normals[k]), new float2((float)Category.BasePlate + piece * 0.01f, 0f)));
                order.AddRange(shape.Indices.Select(i => first + i));
            }

            ranges.Add((start, order.Count - start));
        }

        // (An oil mat's bolts on a tie: those between the rails, then those outside them.)
        var bolt = parts["mat_bolt"];
        foreach (var places in (ReadOnlySpan<float[]>)[MatBolts, MatBoltsOutside])
        {
            var start = order.Count;
            foreach (var x in places)
            {
                var (first, moved) = ((uint)all.Count, new float3(x, 0f, 0f));
                for (var k = 0; k < bolt.Positions.Length; k++)
                    all.Add(new TrackVertex(bolt.Positions[k] + moved, bolt.Normals[k], BoxUv(bolt.Positions[k] + moved, bolt.Normals[k]), new float2((float)Category.BasePlate + 0.18f, 0f)));
                order.AddRange(bolt.Indices.Select(i => first + i));
            }

            ranges.Add((start, order.Count - start));
        }

        // (The board under a mat between two concrete ties: under it between the rails, then out past its edges.)
        foreach (var half in (ReadOnlySpan<float>)[0.66f, 1.29f])
        {
            var start = order.Count;
            float3[] Ring(float x) => [new(x, BoardTop, -BoardHalf), new(x, BoardTop, BoardHalf), new(x, BoardTop - 0.089f, BoardHalf), new(x, BoardTop - 0.089f, -BoardHalf)];
            Loft(all, order, [Ring(-half), Ring(half)], (float)Category.Sleepers);
            ranges.Add((start, order.Count - start));
        }

        return ([.. all], [.. order], [.. ranges]);
    }

    /// The copies' models in one mesh, and each's range of its indices (IndexOf): the plain tie (0), each worn wood one and the concrete one, whole and
    /// as it's drawn further off (Levels), with its plates and without.
    public static (TrackVertex[] Vertices, uint[] Indices, (int First, int Count)[] Ranges) Assemblies(string tie, string ties, Dictionary<string, ModelFile.Shape> fastenings,
        Dictionary<string, ModelFile.Shape> concrete)
    {
        var worn = ModelFile.ReadParts(ties);
        var (vertices, indices, ranges) = (new List<TrackVertex>(), new List<uint>(), new (int, int)[(CastShape + 1) * Levels * 2]);
        for (var shape = 0; shape <= CastShape; shape++)
            for (var level = 0; level < Levels; level++)
                foreach (var plates in (ReadOnlySpan<bool>)[false, true])
                {
                    var start = indices.Count;
                    void Add((TrackVertex[] Vertices, uint[] Indices) model)
                    {
                        var from = (uint)vertices.Count;
                        vertices.AddRange(model.Vertices);
                        indices.AddRange(model.Indices.Select(k => from + k));
                    }

                    if (shape == 0)
                        Add(Assembly(tie, null));
                    if (plates)
                        Add(shape == CastShape ? Clips(concrete, true, level == 2) : Fastenings(fastenings, true, true, level == 2));
                    if (shape == CastShape)
                        Add(Tie(concrete[level > 0 ? "tie_mid" : "tie"]));
                    else if (shape > 0)
                        Add(Tie(worn[level > 0 ? $"tie_{shape}_mid" : $"tie_{shape}"]));

                    ranges[IndexOf(shape, level, plates)] = (start, indices.Count - start);
                }

        return ([.. vertices], [.. indices], ranges);
    }

    /// Which of Assemblies' ranges a copy of a shape's is.
    internal static int IndexOf(float shape, int level, bool plates) => ((int)MathF.Abs(shape) * Levels + level) * 2 + (plates ? 1 : 0);

    /// So many loose stones (stones.glsl places them), each its number in its texture's place: crushed rock, a twenty-sided ball with each
    /// corner pulled in or out and squashed its own way, its faces flat.
    internal static (TrackVertex[] Vertices, uint[] Indices) Stones(int count)
    {
        var g = (1f + MathF.Sqrt(5f)) * 0.5f;
        float3[] ball = [new(-1, g, 0), new(1, g, 0), new(-1, -g, 0), new(1, -g, 0), new(0, -1, g), new(0, 1, g), new(0, -1, -g), new(0, 1, -g), new(g, 0, -1), new(g, 0, 1), new(-g, 0, -1), new(-g, 0, 1)];
        int[] faces = [0, 11, 5, 0, 5, 1, 0, 1, 7, 0, 7, 10, 0, 10, 11, 1, 5, 9, 5, 11, 4, 11, 10, 2, 10, 7, 6, 7, 1, 8, 3, 9, 4, 3, 4, 2, 3, 2, 6, 3, 6, 8, 3, 8, 9, 4, 9, 5, 2, 4, 11, 6, 2, 10, 8, 6, 7, 9, 8, 1];
        var (vertices, indices) = (new List<TrackVertex>(), new List<uint>());
        for (var s = 0; s < count; s++)
        {
            float Random(int k) => Hash(s * 1327 + k * 37 + 11);
            var squash = new float3(0.75f + 0.5f * Random(50), 0.5f + 0.35f * Random(51), 0.7f + 0.3f * Random(52));
            var corners = ball.Select((p, k) => p * ((0.72f + 0.5f * Random(k)) / MathF.Sqrt(1f + g * g))).Select(p => new float3(p.X * squash.X, p.Y * squash.Y, p.Z * squash.Z)).ToArray();
            for (var f = 0; f < faces.Length; f += 3)
            {
                var (a, b, c) = (corners[faces[f]], corners[faces[f + 1]], corners[faces[f + 2]]);
                var (u, v) = (b - a, c - a);
                var n = new float3(u.Y * v.Z - u.Z * v.Y, u.Z * v.X - u.X * v.Z, u.X * v.Y - u.Y * v.X);
                n *= 1f / MathF.Max(MathF.Sqrt(n.X * n.X + n.Y * n.Y + n.Z * n.Z), 1e-9f);
                foreach (var p in (ReadOnlySpan<float3>)[a, b, c])
                {
                    indices.Add((uint)vertices.Count);
                    vertices.Add(new TrackVertex(p, n, new float2(s, 0f), default));
                }
            }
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
        List<(float3 Centre, float3 Side, float Along, float Scale, float Shift, float Low)> rings, float slantStart = 0f, float slantEnd = 0f, float[]? run = null)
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
            var (na, nb) = RailNormals[k];
            var material = new float2((float)(HeadEdge(k) ? Category.RailHead : Category.RailBase), 0.5f);
            var first = (uint)vertices.Count;
            for (var r = 0; r < rings.Count; r++)
            {
                var (centre, side, along, scale, shift, low) = rings[r];
                var (normalA, normalB) = (side * na.X + new float3(0f, na.Y, 0f), side * nb.X + new float3(0f, nb.Y, 0f));
                var (ua, ub) = (a.X * scale + shift, b.X * scale + shift);
                // (Where the wheels run on it, so far to its right: round its top's the other way.)
                var ran = run is not null && HeadEdge(k) ? run[r] : 0f;
                vertices.Add(new TrackVertex(centre + side * ua + Cut(r, side, ua) + new float3(0f, a.Y * low, 0f), normalA, new float2(along, round + ran), material));
                vertices.Add(new TrackVertex(centre + side * ub + Cut(r, side, ub) + new float3(0f, b.Y * low, 0f), normalB, new float2(along, round + edge + ran), material));
            }

            for (var r = 0; r + 1 < rings.Count; r++)
            {
                var i = first + (uint)r * 2;
                Quad(vertices, indices, i, i + 1, i + 3, i + 2);
            }

            round += edge;
        }

        // (Its ends closed, facing back along it at the start and on at the end.)
        if (rings.Count < 2)
            return;
        foreach (var (ring, next) in (ReadOnlySpan<(int, int)>)[(0, 1), (rings.Count - 1, rings.Count - 2)])
        {
            var (centre, side, along, scale, shift, low) = rings[ring];
            var d = centre - rings[next].Centre;
            var facing = d * (1f / MathF.Max(MathF.Sqrt(d.X * d.X + d.Y * d.Y + d.Z * d.Z), 1e-6f));
            CapRail(vertices, indices, p => centre + side * (p.X * scale + shift) + Cut(ring, side, p.X * scale + shift) + new float3(0f, p.Y * low, 0f), facing, along,
                (float)Category.RailBase, 0.5f);
        }
    }

    /// One side of the rail's section, from its foot's edge up to its head's top: how far out from its middle and up from its foot, metres.
    internal static readonly float2[] RailHalf = [.. HalfRail.Select(p => p * 0.0254f)];

    /// A rail along rings each with a section of its own (a switch point's, planed; a guard rail's, its foot cut): its right side and its left,
    /// as many corners as RailHalf in its order, across from the ring's middle; and where across its top the wheels shine it (Middle; not a
    /// number: nowhere). flank: how brightly they rub one side of its head too, that side's sign its own (a guard rail's), at each ring.
    internal static void ExtrudeSections(List<TrackVertex> vertices, List<uint> indices,
        List<(float3 Centre, float3 Side, float Along, float2[] Right, float2[] Left, float Middle)> rings, float[]? flank = null)
    {
        const float Dull = 0.08f;
        var (half, count) = (HalfRail.Length, RailProfile.Length);
        var sections = rings.ConvertAll(r => (float2[])[r.Left[0], .. r.Right, .. r.Left.Skip(1).Reverse()]);
        var normals = sections.ConvertAll(SectionNormals);
        var round = MathF.Abs(RailProfile[1].X - RailProfile[0].X);
        var rubbed = flank is null ? -1 : flank.Sum() > 0f ? half - 3 : half + 3;
        for (var k = 1; k < count; k++)
        {
            var next = (k + 1) % count;
            var (ex, ey) = (RailProfile[next].X - RailProfile[k].X, RailProfile[next].Y - RailProfile[k].Y);
            var edge = MathF.Sqrt(ex * ex + ey * ey);
            var material = new float2((float)(HeadEdge(k) || k == rubbed ? Category.RailHead : Category.RailBase), 0.5f);
            var first = (uint)vertices.Count;
            for (var r = 0; r < rings.Count; r++)
            {
                var (centre, side, along, _, _, middle) = rings[r];
                var (na, nb) = normals[r][k];
                foreach (var (p, n, at) in (ReadOnlySpan<(float2, float2, float)>)[(sections[r][k], na, round), (sections[r][next], nb, round + edge)])
                {
                    var across = k == rubbed ? RailTopMiddle + Dull * (1f - MathF.Abs(flank![r])) + p.Y - (HalfRail[6].Y + HalfRail[7].Y) * 0.0127f
                        : !HeadEdge(k) ? at : float.IsNaN(middle) ? RailTopMiddle + Dull - p.X : RailTopMiddle + middle - p.X;
                    vertices.Add(new TrackVertex(centre + side * p.X + new float3(0f, p.Y, 0f), side * n.X + new float3(0f, n.Y, 0f), new float2(along, across), material));
                }
            }

            for (var r = 0; r + 1 < rings.Count; r++)
            {
                var i = first + (uint)r * 2;
                QuadOut(vertices, indices, i, i + 1, i + 3, i + 2);
            }

            round += edge;
        }

        // (Its ends closed, level by level.)
        foreach (var (ring, next) in (ReadOnlySpan<(int, int)>)[(0, 1), (rings.Count - 1, rings.Count - 2)])
        {
            var (centre, side, along, right, left, _) = rings[ring];
            var d = centre - rings[next].Centre;
            var facing = d * (1f / MathF.Max(MathF.Sqrt(d.X * d.X + d.Y * d.Y + d.Z * d.Z), 1e-6f));
            var first = (uint)vertices.Count;
            for (var k = 0; k < half; k++)
                foreach (var p in (ReadOnlySpan<float2>)[left[k], right[k]])
                    vertices.Add(new TrackVertex(centre + side * p.X + new float3(0f, p.Y, 0f), facing, new float2(along + p.X, p.Y), new float2((float)Category.RailBase, 0.5f)));
            for (var k = 0; k + 1 < half; k++)
            {
                var i = first + (uint)k * 2;
                QuadOut(vertices, indices, i, i + 1, i + 3, i + 2);
            }
        }
    }

    /// A solid through rings of corners (each as many, an even number, going round it), every face flat, of a part's code; its ends closed in a
    /// strip from its first and last corners to its middle ones (so a bent section closes too). moved: how far it's been moved from where its
    /// texture was laid on it (so that moves with it).
    internal static void Loft(List<TrackVertex> vertices, List<uint> indices, List<float3[]> rings, float code, float3 moved = default)
    {
        static float3 Cross(float3 a, float3 b) => new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
        static float Dot(float3 a, float3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
        var n = rings[0].Length;
        var (turned, on) = (default(float3), rings[^1][0] - rings[0][0]);
        for (var i = 1; i + 1 < n; i++)
            turned += Cross(rings[0][i] - rings[0][0], rings[0][i + 1] - rings[0][0]);
        var sign = Dot(turned, on) < 0f ? -1f : 1f;
        void Face(float3 a, float3 b, float3 c, float3 d, float way)
        {
            var normal = Cross(c - a, d - b) * way;
            var size = MathF.Sqrt(Dot(normal, normal));
            if (size < 1e-7f)
                return;
            normal *= 1f / size;
            var first = (uint)vertices.Count;
            foreach (var p in (ReadOnlySpan<float3>)[a, b, c, d])
                vertices.Add(new TrackVertex(p, normal, BoxUv(p - moved, normal), new float2(code, 0.5f)));
            QuadOut(vertices, indices, first, first + 1, first + 2, first + 3);
        }

        for (var k = 0; k + 1 < rings.Count; k++)
            for (var i = 0; i < n; i++)
                Face(rings[k][i], rings[k][(i + 1) % n], rings[k + 1][(i + 1) % n], rings[k + 1][i], sign);
        foreach (var (ring, way) in (ReadOnlySpan<(float3[], float)>)[(rings[0], -sign), (rings[^1], sign)])
            for (var i = 0; i + 1 < n / 2; i++)
                Face(ring[i], ring[i + 1], ring[n - 2 - i], ring[n - 1 - i], way);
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
    /// each point's place from its nearer toe on its code (ToeCode). With ends, its section at its first and last frames, as many points.
    private static void Extrude(List<TrackVertex> vertices, List<uint> indices, (float3 Centre, float3 Side, float Along)[] frames, float2[] profile,
        float offset, float lift, bool closed, bool flat, Func<int, float> code, float seed, bool toes = false, float2[]? ends = null)
    {
        var edges = closed ? profile.Length : profile.Length - 1;
        var round = 0f;
        // (A bed's shaded smooth across its edges; a rail's as RailNormals has it.)
        var smooth = flat ? PointNormals(profile, (a, b) =>
        {
            var (x, y) = (b.X - a.X, b.Y - a.Y);
            var l = MathF.Sqrt(x * x + y * y);
            return new float2(y / l, -x / l);
        }) : null;
        float HeightAt(int point, int frame) => (ends is not null && (frame == 0 || frame == frames.Length - 1) ? ends : profile)[point].Y;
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

            var (materialA, materialB) = toes
                ? (new float2(code(k) + ToeCode(profile, a.X), seed), new float2(code(k) + ToeCode(profile, b.X), seed))
                : (new float2(code(k), seed), new float2(code(k), seed));
            var first = (uint)vertices.Count;
            var (acrossA, acrossB) = flat ? (offset + a.X, offset + b.X) : (round, round + edge);
            for (var r = 0; r < frames.Length; r++)
            {
                var (centre, tipped, along) = frames[r];
                var (highA, highB) = (HeightAt(k, r), HeightAt((k + 1) % profile.Length, r));
                // (Canted, a rail's turned with the track, rigid; a bed's regraded instead: flat across, its top raised to the ties'
                // slope on the high side, its low side and its toes left where they are.)
                var (side, up) = flat ? (Flat(tipped), new float3(0f, 1f, 0f)) : (tipped, Up(tipped));
                var (normalA, normalB) = smooth is null ? (side * RailNormals[k].A.X + up * RailNormals[k].A.Y, side * RailNormals[k].B.X + up * RailNormals[k].B.Y)
                    : (side * smooth[k].X + up * smooth[k].Y, side * smooth[k + 1].X + up * smooth[k + 1].Y);
                vertices.Add(new TrackVertex(centre + side * (offset + a.X) + up * (lift + highA + Regrade(tipped, flat, offset + a.X, highA)), normalA,
                    new float2(along, acrossA), materialA));
                vertices.Add(new TrackVertex(centre + side * (offset + b.X) + up * (lift + highB + Regrade(tipped, flat, offset + b.X, highB)), normalB,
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
/// culled against the view. Its ties drawn as copies of a few (TrackMesh.Assemblies: ties.glb's worn wood ones, tie.glb for the rest):
/// whole within TieWhole of the camera and simpler past it, with their plates (and rail joints) within TieNear, the simplest alone (tie_far.glb) out to
/// TieReach, a cell at a time; past that only painted on the ballast. Its turnouts'
/// and diamonds' timbers the same, stretched to their lengths, without plates of their own; their plates copies of the plate, within
/// TieNear.
public sealed class TrackMeshes : IDisposable
{
    /// How far from the camera ties are drawn at all (track.frag paints them past it: kept the same), and with their plates, unzoomed: a
    /// plate's a couple of pixels by there.
    public const float TieReach = 1024, PlatesReach = 256;

    /// How far they're drawn whole, every chip and split (unzoomed).
    private const float TieWhole = 24;

    /// How far their plates have spikes and anchors (unzoomed); and how far from the camera those are drawn in
    /// full, unzoomed and at most (however far it's zoomed in).
    private const float SpikesReach = 64;
    public const float FasteningsReach = 12, FasteningsMost = 30;

    /// How far they're drawn in full now (WorldRenderer.Render), as the ties' shader is told: nearer than that the simple ones aren't.
    public float FasteningsNear { get; set; } = FasteningsReach;

    /// How far they're drawn with their plates now: PlatesReach, further the more it's zoomed in (WorldRenderer.Render).
    public float TieNear { get; set; } = PlatesReach;

    /// A list of copies on the GPU, and its cells.
    private sealed record Copies(BufferEx Buffer, (int First, int Count, float3 Min, float3 Max)[] Cells, TieInstance[] Sorted);

    /// The copies near a place gathered: at most so many, copied up together; each run of them one mesh's, from one tile. A kind of
    /// copy's at a time: ties, timbers, plates.
    private sealed class Gathered(int most, string name)
    {
        public readonly TieInstance[] Copies = new TieInstance[most];
        public readonly List<(int Kind, float Shape, int First, int Count, float3 Offset)> Runs = [];
        public readonly BufferEx Buffer = Buffers.Create(most * Marshal.SizeOf<TieInstance>(),
            VkBufferUsageFlags.VertexBufferBit | VkBufferUsageFlags.TransferDstBit, MemoryPreference.PreferGpu, name);
    }

    /// Those for the track's fine shadow map (GatherTies), and the ties and timbers the loose stones are round (GatherStones).
    private readonly Gathered _shading = new(4096, "track.gathered"), _stony = new(1024, "track.stony"), _fastened = new(4096, "track.fastened");

    /// How far from the camera the loose stones reach (metres), and how many each tie has (stones.glsl's: kept the same).
    private const float StoneReach = 12f;
    private const int StonesEach = 96;
    private Mesh? _stones;

    private sealed record Built(Mesh? Mesh, float Low, float High, Copies? Ties, Copies? Timbers, Copies? Plates, Copies? Joints);

    private readonly Dictionary<Tile, Built> _tiles = [];
    private Mesh? _whole, _far, _farCast, _plate, _plateBare, _pair, _clipped, _one, _joint;
    private (int First, int Count)[] _ranges = [], _fittings = [];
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
            cells.Sorted.Length > 0 ? new Copies(Buffers.UploadLater(MemoryMarshal.AsBytes(cells.Sorted.AsSpan()), VkBufferUsageFlags.VertexBufferBit, name), cells.Cells, cells.Sorted) : null;
        _tiles[tile] = new Built(mesh, b.Low, b.High, Upload(b.Ties, "track.ties"), Upload(b.Timbers, "track.timbers"), Upload(b.Plates, "track.plates"), Upload(b.Joints, "track.joints"));
    }

    public void Remove(Tile tile)
    {
        if (!_tiles.Remove(tile, out var gone))
            return;
        Version++;
        gone.Mesh?.Dispose();
        foreach (var copies in (ReadOnlySpan<Copies?>)[gone.Ties, gone.Timbers, gone.Plates, gone.Joints])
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

    /// Gathers the ties, timbers and plates within reach of a place (relative to the camera) and copies them up, for DrawGathered. Outside
    /// any render pass.
    public void GatherTies(CommandBuffer cmd, Tile origin, double cx, double cy, double cz, float3 centre, float reach) =>
        Gather(cmd, _shading, [0, 1, 2], origin, cx, cy, cz, centre, reach);

    /// Gathers the ties and timbers near the camera for DrawStones, and the ties and plates whose fastenings are drawn in full (DrawTies),
    /// each frame, outside any render pass.
    public void GatherStones(CommandBuffer cmd, Tile origin, double cx, double cy, double cz)
    {
        Gather(cmd, _stony, [0, 1], origin, cx, cy, cz, default, StoneReach + TrackMesh.TieLength);
        Gather(cmd, _fastened, [0, 2], origin, cx, cy, cz, default, FasteningsNear + 0.1f);
    }

    private void Gather(CommandBuffer cmd, Gathered into, ReadOnlySpan<int> kinds, Tile origin, double cx, double cy, double cz, float3 centre, float reach)
    {
        into.Runs.Clear();
        var count = 0;
        foreach (var (tile, built) in _tiles)
        {
            var offset = OffsetOf(tile, origin, cx, cy, cz);
            var at = centre - offset;
            if (at.X < -reach || at.Z > reach || at.X > World.Tiles.Size + reach || at.Z < -World.Tiles.Size - reach)
                continue;
            foreach (var kind in kinds)
            {
                if ((kind == 0 ? built.Ties : kind == 1 ? built.Timbers : built.Plates) is not { } copies)
                    continue;
                var first = count;
                foreach (var (start, many, min, max) in copies.Cells)
                {
                    if (at.X < min.X - reach || at.X > max.X + reach || at.Y < min.Y - reach || at.Y > max.Y + reach || at.Z < min.Z - reach || at.Z > max.Z + reach)
                        continue;
                    foreach (ref readonly var copy in copies.Sorted.AsSpan(start, many))
                    {
                        var (x, y, z) = (copy.TopSeed.X - at.X, copy.TopSeed.Y - at.Y, copy.TopSeed.Z - at.Z);
                        if (x * x + y * y + z * z >= reach * reach || count >= into.Copies.Length)
                            continue;
                        // (A run's copies all of one shape.)
                        if (count > first && into.Copies[count - 1].Shape != copy.Shape)
                        {
                            into.Runs.Add((kind, into.Copies[first].Shape, first, count - first, offset));
                            first = count;
                        }

                        into.Copies[count++] = copy;
                    }
                }

                if (count > first)
                    into.Runs.Add((kind, into.Copies[first].Shape, first, count - first, offset));
            }
        }

        if (count == 0)
            return;
        // (The last ones drawn with first; and then these before they're drawn.)
        var before = new VkMemoryBarrier { SrcAccessMask = VkAccessFlags.VertexAttributeReadBit, DstAccessMask = VkAccessFlags.TransferWriteBit };
        cmd.PipelineBarrier(VkPipelineStageFlags.VertexInputBit, VkPipelineStageFlags.TransferBit, VkDependencyFlags.None, [before], [], []);
        var bytes = MemoryMarshal.AsBytes(into.Copies.AsSpan(0, count));
        for (var start = 0; start < bytes.Length; start += 65536)
            cmd.UpdateBuffer(into.Buffer.VkBuffer, ByteSize.Of(start), bytes.Slice(start, Math.Min(65536, bytes.Length - start)));
        var after = new VkMemoryBarrier { SrcAccessMask = VkAccessFlags.TransferWriteBit, DstAccessMask = VkAccessFlags.VertexAttributeReadBit };
        cmd.PipelineBarrier(VkPipelineStageFlags.TransferBit, VkPipelineStageFlags.VertexInputBit, VkDependencyFlags.None, [after], [], []);
    }

    /// Draws what GatherTies gathered, its pipeline bound (push as Draw's).
    public void DrawGathered(CommandBuffer cmd, Action<float3> push)
    {
        Assemble();
        if (_whole is null || _pair is null || _clipped is null || _one is null)
            return;
        foreach (var (kind, shape, first, count, offset) in _shading.Runs)
        {
            push(offset);
            var at = (long)first * Marshal.SizeOf<TieInstance>();
            if (kind == 2)
            {
                _one.DrawInstances(cmd, _shading.Buffer, at, count);
                continue;
            }

            var range = _ranges[TrackMesh.IndexOf(shape, 0, false)];
            _whole.DrawInstancesRange(cmd, _shading.Buffer, at, count, range.First, range.Count);
            if (kind == 0)
                (shape == TrackMesh.CastShape ? _clipped : _pair).DrawInstances(cmd, _shading.Buffer, at, count);
        }
    }

    /// Draws the loose stones round what GatherStones gathered, their pipeline bound (push as Draw's).
    public void DrawStones(CommandBuffer cmd, Action<float3> push)
    {
        if (_stony.Runs.Count == 0)
            return;
        if (_stones is null)
        {
            var (vertices, indices) = TrackMesh.Stones(StonesEach);
            _stones = Mesh.Create<TrackVertex>(vertices, TrackVertex.Layout, indices, later: true, name: "track.stones");
        }

        foreach (var (_, _, first, count, offset) in _stony.Runs)
        {
            push(offset);
            _stones.DrawInstances(cmd, _stony.Buffer, (long)first * Marshal.SizeOf<TieInstance>(), count);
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

    /// The meshes the copies are drawn with, read the first time they're wanted.
    private void Assemble()
    {
        if (_assembled)
            return;
        _assembled = true;
        try
        {
            Mesh Of((TrackVertex[] Vertices, uint[] Indices) model) => Mesh.Create<TrackVertex>(model.Vertices, TrackVertex.Layout, model.Indices, later: true, name: "track.mesh");
            var (tie, fastenings) = (ContentPath.Get("Meshes/Track/tie.glb"), ModelFile.ReadParts(ContentPath.Get("Meshes/Track/fastenings.glb")));
            var concrete = ModelFile.ReadParts(ContentPath.Get("Meshes/Track/concrete_tie.glb"));
            var (vertices, indices, ranges) = TrackMesh.Assemblies(tie, ContentPath.Get("Meshes/Track/ties.glb"), fastenings, concrete);
            _farCast = Of(TrackMesh.Tie(concrete["tie_far"]));
            _clipped = Of(TrackMesh.Clips(concrete, false));
            (_whole, _ranges) = (Of((vertices, indices)), ranges);
            _far = Of(TrackMesh.Assembly(ContentPath.Get("Meshes/Track/tie_far.glb"), null));
            _plate = Of(TrackMesh.Fastenings(fastenings, false, true));
            _plateBare = Of(TrackMesh.Fastenings(fastenings, false, true, true));
            _pair = Of(TrackMesh.Fastenings(fastenings, true, false));
            _one = Of(TrackMesh.Fastenings(fastenings, false, false));
            var fittings = TrackMesh.Fittings(fastenings);
            (_joint, _fittings) = (Of((fittings.Vertices, fittings.Indices)), fittings.Ranges);
        }
        catch (Exception e)
        {
            Log.Warn($"Track ties: {e.Message}");
        }
    }

    /// Draws a run of a moving bridge's copies, their pipeline bound and their part's place pushed: how far off the nearest of them is.
    internal void DrawOnBridge(CommandBuffer cmd, BufferEx copies, BridgeTrack.Run run, float distance)
    {
        Assemble();
        if (_whole is null || _far is null || _plate is null || _plateBare is null || _one is null || _joint is null)
            return;
        var at = (long)run.First * Marshal.SizeOf<TieInstance>();
        var (near, bare) = (distance < TieNear, distance * PlatesReach > SpikesReach * TieNear);
        if (run.Kind == BridgeTrack.Kind.Tie)
        {
            var range = _ranges[TrackMesh.IndexOf(run.Shape, distance * PlatesReach > TieWhole * TieNear ? 1 : 0, false)];
            if (near)
                _whole.DrawInstancesRange(cmd, copies, at, run.Count, range.First, range.Count);
            else
                _far.DrawInstances(cmd, copies, at, run.Count);
        }
        else if (run.Kind == BridgeTrack.Kind.Plate && near)
        {
            (bare ? _plateBare : _plate).DrawInstances(cmd, copies, at, run.Count);
            // (In full close by: each copy's own shader leaves out the simple ones there, and these past it.)
            if (distance < FasteningsNear)
                _one.DrawInstances(cmd, copies, at, run.Count);
        }
        else if (run.Kind == BridgeTrack.Kind.Spikes && !bare)
        {
            var range = _fittings[(int)-run.Shape];
            _joint.DrawInstancesRange(cmd, copies, at, run.Count, range.First, range.Count);
        }
    }

    /// And into the track's fine shadow map.
    internal void DrawOnBridgeCasters(CommandBuffer cmd, BufferEx copies, BridgeTrack.Run run)
    {
        Assemble();
        if (_whole is null || _one is null)
            return;
        var at = (long)run.First * Marshal.SizeOf<TieInstance>();
        if (run.Kind == BridgeTrack.Kind.Tie)
        {
            var range = _ranges[TrackMesh.IndexOf(run.Shape, 0, false)];
            _whole.DrawInstancesRange(cmd, copies, at, run.Count, range.First, range.Count);
        }
        else if (run.Kind == BridgeTrack.Kind.Plate)
            _one.DrawInstances(cmd, copies, at, run.Count);
    }

    /// Draws the ties of the cells within TieReach of the camera and in view: those within TieNear with their plates, the rest the
    /// simple tie. The ties' pipeline's bound; push as Draw's.
    public void DrawTies(CommandBuffer cmd, Tile origin, double cx, double cy, double cz, ViewCone view, Action<float3> push)
    {
        Assemble();
        (CellsDrawn, TiesNear, TiesFar) = (0, 0, 0);
        if (_whole is null || _far is null || _farCast is null || _plate is null || _plateBare is null || _pair is null || _clipped is null || _one is null || _joint is null)
            return;
        var stride = Marshal.SizeOf<TieInstance>();
        foreach (var (tile, built) in _tiles)
        {
            var offset = OffsetOf(tile, origin, cx, cy, cz);
            var pushed = false;
            // (A list's cells in view and within reach: near, a run of each shape at a time, with their plates or not, or each a plate; far,
            // the simplest tie (a plate not drawn that far).)
            void Draw(Copies? copies, bool plates, bool plate = false, bool joint = false)
            {
                if (copies is null)
                    return;
                foreach (var (first, count, min, max) in copies.Cells)
                {
                    var (lo, hi) = (offset + min, offset + max);
                    var d = new float3(MathF.Max(0f, MathF.Max(lo.X, -hi.X)), MathF.Max(0f, MathF.Max(lo.Y, -hi.Y)), MathF.Max(0f, MathF.Max(lo.Z, -hi.Z)));
                    var distance = MathF.Sqrt(d.X * d.X + d.Y * d.Y + d.Z * d.Z);
                    var size = hi - lo;
                    var near = distance < TieNear;
                    var bare = distance * PlatesReach > SpikesReach * TieNear;
                    if ((plate || joint) && !near || distance > TieReach || !view.Sees((lo + hi) * 0.5f, MathF.Sqrt(size.X * size.X + size.Y * size.Y + size.Z * size.Z) * 0.5f))
                        continue;
                    if (!pushed)
                    {
                        push(offset);
                        pushed = true;
                    }

                    if (joint)
                        // (Sorted by shape: a turnout's fittings, near only, then the joints.)
                        for (int start = first, end = first; start < first + count; start = end)
                        {
                            var shape = copies.Sorted[start].Shape;
                            while (end < first + count && copies.Sorted[end].Shape == shape)
                                end++;
                            var range = _fittings[(int)-shape];
                            if (shape == 0f || !bare)
                                _joint.DrawInstancesRange(cmd, copies.Buffer, (long)start * stride, end - start, range.First, range.Count);
                        }
                    else if (plate)
                        (bare ? _plateBare : _plate).DrawInstances(cmd, copies.Buffer, (long)first * stride, count);
                    else if (!near)
                    {
                        // (Sorted by shape, the concrete ones last.)
                        var wood = count;
                        while (wood > 0 && copies.Sorted[first + wood - 1].Shape == TrackMesh.CastShape)
                            wood--;
                        if (wood > 0)
                            _far.DrawInstances(cmd, copies.Buffer, (long)first * stride, wood);
                        if (wood < count)
                            _farCast.DrawInstances(cmd, copies.Buffer, (long)(first + wood) * stride, count - wood);
                    }
                    else
                    {
                        var level = bare ? 2 : distance * PlatesReach > TieWhole * TieNear ? 1 : 0;
                        for (int start = first, end = first; start < first + count; start = end)
                        {
                            var shape = copies.Sorted[start].Shape;
                            while (end < first + count && copies.Sorted[end].Shape == shape)
                                end++;
                            var range = _ranges[TrackMesh.IndexOf(shape, level, plates)];
                            _whole.DrawInstancesRange(cmd, copies.Buffer, (long)start * stride, end - start, range.First, range.Count);
                        }
                    }

                    CellsDrawn++;
                    if (joint)
                        continue;
                    if (near)
                        TiesNear += count;
                    else
                        TiesFar += count;
                }
            }

            Draw(built.Ties, true);
            Draw(built.Timbers, false);
            Draw(built.Plates, false, true);
            Draw(built.Joints, false, false, true);
        }

        // (The fastenings close by, in full.)
        foreach (var (kind, shape, first, count, offset) in _fastened.Runs)
        {
            push(offset);
            (kind != 0 ? _one : shape == TrackMesh.CastShape ? _clipped : _pair).DrawInstances(cmd, _fastened.Buffer, (long)first * stride, count);
        }
    }

    public void Dispose()
    {
        foreach (var tile in _tiles.Keys.ToList())
            Remove(tile);
        _whole?.Dispose();
        _far?.Dispose();
        foreach (var mesh in (ReadOnlySpan<Mesh?>)[_farCast, _plate, _plateBare, _pair, _clipped, _one, _joint])
            mesh?.Dispose();
        _stones?.Dispose();
        Gpu.Defer(_shading.Buffer.Dispose);
        Gpu.Defer(_stony.Buffer.Dispose);
        Gpu.Defer(_fastened.Buffer.Dispose);
    }
}
