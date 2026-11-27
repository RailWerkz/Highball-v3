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
    /// Its category (TrackTextures.Categories' index) and a number from 0 to 1 that picks its variant (a tie's from its instance).
    public float2 Material = material;

    public static readonly VertexAttribute[] Layout = [new(0, 3, 0), new(1, 3, 12), new(2, 2, 24), new(3, 2, 32)];
}

/// One tie where it lies (tie.vert): the middle of its top (metres from its tile's south-west corner), the number that picks its wood,
/// and the way the track runs there (flat, a unit vector: x east, z south).
[StructLayout(LayoutKind.Sequential)]
public struct TieInstance(float3 top, float seed, float2 direction)
{
    public float4 TopSeed = new(top.X, top.Y, top.Z, seed);
    public float2 Direction = direction;

    public static readonly VertexAttribute[] Layout = [new(4, 4, 0), new(5, 2, 16)];
}

/// A tile's track: its ballast and rails (vertices, indices, lowest and highest point), and its ties, a cell of the tile at a time
/// (Cells: where each cell's ties start in Ties, how many, and the box round them).
public sealed record BuiltTrack(TrackVertex[] Vertices, uint[] Indices, float Low, float High, TieInstance[] Ties, (int First, int Count, float3 Min, float3 Max)[] Cells);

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
    private enum Category { Ballast, Sleepers, BasePlate, RailBase, RailHead }

    // The track's dimensions, metres, across from its centreline and up from its formation.
    private const float BallastUnder = 0.305f, TieDepth = 0.178f, TieSpacing = 0.495f;

    /// How high the plate model's rail seat is over its base (the flat between its shoulders, plate.glb's).
    private const float PlateSeat = 0.016f;
    private const float TieLength = 2.591f, Crib = BallastUnder + TieDepth - 0.025f, Shoulder = TieLength * 0.5f + 0.305f;
    private const float RailHeight = 0.1857f, HeadWidth = 0.0746f, Gauge = 1.435f;
    private const float RailCentre = (Gauge + HeadWidth) * 0.5f;
    private const float TieTop = BallastUnder + TieDepth, RailFoot = TieTop + PlateSeat;

    /// How big a cell of a tile's ties is (metres a side).
    public const float CellSize = 128f;

    /// The ballast across, right to left over its top (counter-clockwise: outward is to the right of each edge as it goes).
    private static readonly float2[] BallastProfile =
        [new(Shoulder + Crib * 2f, 0f), new(Shoulder, Crib), new(-Shoulder, Crib), new(-Shoulder - Crib * 2f, 0f)];

    /// 136RE rail across its middle, counter-clockwise from its foot's left edge, up from its foot; and which of its edges are its
    /// head's running surface (the rest its sides, web and foot).
    private static readonly float2[] RailProfile =
    [
        new(-0.0762f, 0f), new(0.0762f, 0f), new(0.0762f, 0.011f), new(0.0088f, 0.035f), new(0.0088f, 0.130f), new(0.0373f, 0.143f),
        new(0.0373f, 0.180f), new(0.030f, RailHeight), new(-0.030f, RailHeight), new(-0.0373f, 0.180f), new(-0.0373f, 0.143f),
        new(-0.0088f, 0.130f), new(-0.0088f, 0.035f), new(-0.0762f, 0.011f),
    ];

    private static bool HeadEdge(int k) => k is 6 or 7 or 8;

    /// A tile's track built (route tile; its pieces of track; the number that picks the ballast's variant).
    public static BuiltTrack Build(Tile tile, List<Trackbed.Piece> pieces, float ballastSeed)
    {
        var vertices = new List<TrackVertex>();
        var indices = new List<uint>();
        var ties = new List<TieInstance>();
        var (x0, z0) = (tile.I * Tiles.Size, -tile.J * Tiles.Size);
        for (var p = 0; p < pieces.Count; p++)
        {
            var (part, profile) = pieces[p];
            var length = part.Length;
            if (length < 0.05)
                continue;
            var rings = part.Curve ? Math.Max(2, (int)Math.Ceiling(length / 2.0) + 1) : 2;
            var frames = new (float3 Centre, float3 Side, float Along)[rings];
            for (var r = 0; r < rings; r++)
                frames[r] = Frame(part, r / (double)(rings - 1), profile, x0, z0, length);

            var seed = Hash(p * 7919 + 17);
            Extrude(vertices, indices, frames, BallastProfile, 0f, 0f, false, true, _ => Category.Ballast, ballastSeed);
            foreach (var side in (ReadOnlySpan<float>)[-RailCentre, RailCentre])
                Extrude(vertices, indices, frames, RailProfile, side, RailFoot, true, false, k => HeadEdge(k) ? Category.RailHead : Category.RailBase, seed);

            for (var k = 0; (k + 0.5) * TieSpacing < length; k++)
            {
                var t = (k + 0.5) * TieSpacing / length;
                var (centre, _, _) = Frame(part, t, profile, x0, z0, length);
                var (dx, dz) = part.DirectionAt(t);
                ties.Add(new TieInstance(centre + new float3(0f, TieTop, 0f), Hash(p * 104729 + k * 31 + 7), new float2((float)dx, (float)dz)));
            }
        }

        var (low, high) = (float.MaxValue, float.MinValue);
        foreach (var v in vertices)
            (low, high) = (MathF.Min(low, v.Position.Y), MathF.Max(high, v.Position.Y));
        var (sorted, cells) = Cells(ties);
        return new BuiltTrack([.. vertices], [.. indices], vertices.Count > 0 ? low : 0f, vertices.Count > 0 ? high : 0f, sorted, cells);
    }

    /// Ties sorted by the cell they're in, and each cell's run of them and the box round them (a tie's reach past its middle allowed).
    private static (TieInstance[] Sorted, (int First, int Count, float3 Min, float3 Max)[] Cells) Cells(List<TieInstance> ties)
    {
        static (int, int) CellOf(TieInstance t) => ((int)MathF.Floor(t.TopSeed.X / CellSize), (int)MathF.Floor(t.TopSeed.Z / CellSize));
        var sorted = ties.OrderBy(t => CellOf(t)).ToArray();
        var cells = new List<(int, int, float3, float3)>();
        var reach = new float3(TieLength * 0.5f, TieDepth, TieLength * 0.5f);
        for (var start = 0; start < sorted.Length;)
        {
            var cell = CellOf(sorted[start]);
            var end = start;
            var (min, max) = (new float3(float.MaxValue), new float3(float.MinValue));
            for (; end < sorted.Length && CellOf(sorted[end]) == cell; end++)
            {
                var at = new float3(sorted[end].TopSeed.X, sorted[end].TopSeed.Y, sorted[end].TopSeed.Z);
                (min, max) = (Min(min, at), Max(max, at));
            }

            cells.Add((start, end - start, min - reach, max + reach));
            start = end;
        }

        return (sorted, [.. cells]);
    }

    private static float3 Min(float3 a, float3 b) => new(MathF.Min(a.X, b.X), MathF.Min(a.Y, b.Y), MathF.Min(a.Z, b.Z));
    private static float3 Max(float3 a, float3 b) => new(MathF.Max(a.X, b.X), MathF.Max(a.Y, b.Y), MathF.Max(a.Z, b.Z));

    /// The mesh every tie's drawn with: a tie model (across x, along z; lowered so its top is at its origin, where the instance puts the
    /// tie's top) and, near, its two plates on that top under the rails (the plate model, its base at its origin, its seat centred). The
    /// tie's ground Sleepers, the plates' BasePlate; their variant from the instance.
    public static (TrackVertex[] Vertices, uint[] Indices) Assembly(string tie, string? plate)
    {
        var vertices = new List<TrackVertex>();
        var indices = new List<uint>();
        void Add(ModelFile.Shape shape, float3 move, Category category)
        {
            var first = (uint)vertices.Count;
            for (var k = 0; k < shape.Positions.Length; k++)
                vertices.Add(new TrackVertex(shape.Positions[k] + move, shape.Normals[k], shape.Uvs[k], new float2((float)category, 0f)));
            indices.AddRange(shape.Indices.Select(i => first + i));
        }

        var tieShape = ModelFile.Read(tie);
        Add(tieShape, new float3(0f, -tieShape.Positions.Max(p => p.Y), 0f), Category.Sleepers);
        if (plate is not null)
        {
            var plates = ModelFile.Read(plate);
            Add(plates, new float3(-RailCentre, 0f, 0f), Category.BasePlate);
            Add(plates, new float3(RailCentre, 0f, 0f), Category.BasePlate);
        }

        return ([.. vertices], [.. indices]);
    }

    /// Where a share t of the way along a part is (from the tile's corner, at its formation's height there), which way's to its right
    /// (a unit vector, flat), and how far along it that is.
    private static (float3 Centre, float3 Side, float Along) Frame(TrackPart part, double t, SegmentProfile profile, double x0, double z0, double length)
    {
        var (x, z) = part.At(t);
        var (dx, dz) = part.DirectionAt(t);
        return (new float3((float)(x - x0), (float)profile.HeightAt(t), (float)(z - z0)), new float3((float)-dz, 0f, (float)dx), (float)(length * t));
    }

    /// A profile drawn along the frames, so far to the side and so far up: each edge of it its own strip (flat across, so its corners
    /// stay sharp); a closed profile's last edge back to its first too, except its bottom (its first edge: what it stands on). Texture
    /// along in metres along the part, and across in metres round the profile (or, flat, how far to the side).
    private static void Extrude(List<TrackVertex> vertices, List<uint> indices, (float3 Centre, float3 Side, float Along)[] frames, float2[] profile,
        float offset, float lift, bool closed, bool flat, Func<int, Category> category, float seed)
    {
        var edges = closed ? profile.Length : profile.Length - 1;
        var round = 0f;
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
            var material = new float2((float)category(k), seed);
            var first = (uint)vertices.Count;
            var (acrossA, acrossB) = flat ? (offset + a.X, offset + b.X) : (round, round + edge);
            foreach (var (centre, side, along) in frames)
            {
                var normal = side * nx + new float3(0f, ny, 0f);
                vertices.Add(new TrackVertex(centre + side * (offset + a.X) + new float3(0f, lift + a.Y, 0f), normal, new float2(along, acrossA), material));
                vertices.Add(new TrackVertex(centre + side * (offset + b.X) + new float3(0f, lift + b.Y, 0f), normal, new float2(along, acrossB), material));
            }

            for (var r = 0; r + 1 < frames.Length; r++)
            {
                var i = first + (uint)r * 2;
                Quad(vertices, indices, i, i + 1, i + 3, i + 2);
            }

            round += edge;
        }
    }

    /// A quad's two triangles (its corners in order round it), wound counter-clockwise seen from the way its normal faces, as the
    /// terrain's are, so the pipeline culls their backs.
    private static void Quad(List<TrackVertex> vertices, List<uint> indices, uint a, uint b, uint c, uint d)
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
    private static float Hash(int n)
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
/// camera, the simpler tie alone (tie_far.glb) out to TieReach, a cell at a time; past that only painted on the ballast.
public sealed class TrackMeshes : IDisposable
{
    /// How far from the camera ties are drawn with their plates, and at all (track.frag paints them past TieReach: kept the same).
    public const float TieNear = 60f, TieReach = 300f;

    private sealed record Built(Mesh? Mesh, float Low, float High, BufferEx Ties, (int First, int Count, float3 Min, float3 Max)[] Cells);

    private readonly Dictionary<Tile, Built> _tiles = [];
    private Mesh? _near, _far;
    private bool _assembled;

    /// The route tiles with track.
    public IEnumerable<Tile> Tiles => _tiles.Keys;

    /// What was drawn last frame: tiles of ballast and rails, cells of ties, and ties with their plates and without.
    public int TilesDrawn { get; private set; }
    public int CellsDrawn { get; private set; }
    public int TiesNear { get; private set; }
    public int TiesFar { get; private set; }

    /// A tile's track taken (null or nothing in it: none), in place of what it had.
    public void Set(Tile tile, BuiltTrack? built)
    {
        Remove(tile);
        if (built is not { } b || b.Vertices.Length == 0)
            return;
        var mesh = Mesh.Create<TrackVertex>(b.Vertices, TrackVertex.Layout, b.Indices, later: true);
        var ties = b.Ties.Length > 0 ? Buffers.UploadLater(MemoryMarshal.AsBytes(b.Ties.AsSpan()), VkBufferUsageFlags.VertexBufferBit, "track.ties") : default;
        _tiles[tile] = new Built(mesh, b.Low, b.High, ties, b.Cells);
    }

    public void Remove(Tile tile)
    {
        if (!_tiles.Remove(tile, out var gone))
            return;
        gone.Mesh?.Dispose();
        if (!gone.Ties.IsNull())
        {
            var ties = gone.Ties;
            Gpu.Defer(ties.Dispose);
        }
    }

    /// A tile's corner relative to the camera (the terrain source's origin: which route tile is its (0, 0)).
    private static float3 OffsetOf(Tile tile, Tile origin, double cx, double cy, double cz) =>
        new((float)((tile.I - origin.I) * World.Tiles.Size - cx), (float)-cy, (float)(-(tile.J - origin.J) * World.Tiles.Size - cz));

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
                var near = TrackMesh.Assembly(ContentPath.Get("Meshes/Track/tie.glb"), ContentPath.Get("Meshes/Track/plate.glb"));
                var far = TrackMesh.Assembly(ContentPath.Get("Meshes/Track/tie_far.glb"), null);
                _near = Mesh.Create<TrackVertex>(near.Vertices, TrackVertex.Layout, near.Indices, later: true);
                _far = Mesh.Create<TrackVertex>(far.Vertices, TrackVertex.Layout, far.Indices, later: true);
            }
            catch (Exception e)
            {
                Log.Warn($"Track ties: {e.Message}");
            }
        }

        (CellsDrawn, TiesNear, TiesFar) = (0, 0, 0);
        if (_near is null || _far is null)
            return;
        var stride = Marshal.SizeOf<TieInstance>();
        foreach (var (tile, built) in _tiles)
        {
            if (built.Ties.IsNull())
                continue;
            var offset = OffsetOf(tile, origin, cx, cy, cz);
            var pushed = false;
            foreach (var (first, count, min, max) in built.Cells)
            {
                var (lo, hi) = (offset + min, offset + max);
                var d = new float3(MathF.Max(0f, MathF.Max(lo.X, -hi.X)), MathF.Max(0f, MathF.Max(lo.Y, -hi.Y)), MathF.Max(0f, MathF.Max(lo.Z, -hi.Z)));
                var distance = MathF.Sqrt(d.X * d.X + d.Y * d.Y + d.Z * d.Z);
                var size = hi - lo;
                if (distance > TieReach || !view.Sees((lo + hi) * 0.5f, MathF.Sqrt(size.X * size.X + size.Y * size.Y + size.Z * size.Z) * 0.5f))
                    continue;
                if (!pushed)
                {
                    push(offset);
                    pushed = true;
                }

                (distance < TieNear ? _near : _far).DrawInstances(cmd, built.Ties, (long)first * stride, count);
                CellsDrawn++;
                if (distance < TieNear)
                    TiesNear += count;
                else
                    TiesFar += count;
            }
        }
    }

    public void Dispose()
    {
        foreach (var tile in _tiles.Keys.ToList())
            Remove(tile);
        _near?.Dispose();
        _far?.Dispose();
    }
}
