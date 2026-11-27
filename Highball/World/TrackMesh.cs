using System.Runtime.InteropServices;
using RailWerkz.Vulkan;

namespace Highball.World;

[StructLayout(LayoutKind.Sequential)]
public struct TrackVertex(float3 position, float3 normal, float2 uv, float2 material)
{
    public float3 Position = position;
    public float3 Normal = normal;
    /// Where on its texture, in metres (track.frag scales them for each category).
    public float2 Uv = uv;
    /// Its category (TrackTextures.Categories' index) and a number from 0 to 1 that picks its variant.
    public float2 Material = material;

    public static readonly VertexAttribute[] Layout = [new(0, 3, 0), new(1, 3, 12), new(2, 2, 24), new(3, 2, 32)];
}

/// The track's 3D shape, a tile at a time, built from its segments (each a Trackbed.Piece: its shape and the heights at its ends, which
/// are its formation's): North American standard track, 136 lb rail on 7 x 9 in by 8 ft 6 in wood ties every 19.5 in, on tie plates,
/// in 12 in of ballast under the ties, its crib nearly to their tops and its shoulders a foot past their ends, sloping 1 in 2 down to the
/// formation. Rails at standard gauge (4 ft 8.5 in between the heads' inner faces). A straight's ballast and rails are one piece each
/// end to end; a curve's go in pieces about 2 m long. Positions in metres from the tile's south-west corner (x east, z south), y up.
/// The ballast's texture is a trackbed's, laid along the track and across it by how far from the centreline a place is (one repeat,
/// centred on it, so its dark middle lies between the rails and its rusted bands under them).
public static class TrackMesh
{
    private enum Category { Ballast, Sleepers, BasePlate, RailBase, RailHead }

    // The track's dimensions, metres, across from its centreline and up from its formation.
    private const float BallastUnder = 0.305f, TieDepth = 0.178f, TieLength = 2.591f, TieWidth = 0.229f, TieSpacing = 0.495f;
    private const float PlateDepth = 0.019f, PlateAcross = 0.356f, PlateAlong = 0.191f;
    private const float Crib = BallastUnder + TieDepth - 0.025f, Shoulder = TieLength * 0.5f + 0.305f;
    private const float RailHeight = 0.1857f, HeadWidth = 0.0746f, Gauge = 1.435f;
    private const float RailCentre = (Gauge + HeadWidth) * 0.5f;
    private const float TieTop = BallastUnder + TieDepth, RailFoot = TieTop + PlateDepth;

    /// The ballast across, right to left over its top (counter-clockwise: outward is to the left of each edge as it goes).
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

    /// A tile's track built (route tile; its pieces of track): its vertices and indices, and its lowest and highest point.
    public static (TrackVertex[] Vertices, uint[] Indices, float Low, float High) Build(Tile tile, List<Trackbed.Piece> pieces, float ballastSeed)
    {
        var vertices = new List<TrackVertex>();
        var indices = new List<uint>();
        var (x0, z0) = (tile.I * Tiles.Size, -tile.J * Tiles.Size);
        for (var p = 0; p < pieces.Count; p++)
        {
            var (part, y0, y1) = pieces[p];
            var length = part.Length;
            if (length < 0.05)
                continue;
            var rings = part.Curve ? Math.Max(2, (int)Math.Ceiling(length / 2.0) + 1) : 2;
            var frames = new (float3 Centre, float3 Side, float Along)[rings];
            for (var r = 0; r < rings; r++)
            {
                var t = r / (double)(rings - 1);
                frames[r] = Frame(part, t, y0, y1, x0, z0, length);
            }

            var seed = Hash(p * 7919 + 17);
            Extrude(vertices, indices, frames, BallastProfile, 0f, 0f, false, true, _ => Category.Ballast, ballastSeed);
            foreach (var side in (ReadOnlySpan<float>)[-RailCentre, RailCentre])
                Extrude(vertices, indices, frames, RailProfile, side, RailFoot, true, false, k => HeadEdge(k) ? Category.RailHead : Category.RailBase, seed);

            // (Ties evenly along it, as near 19.5 in apart as fit; a plate under each rail on each.)
            var ties = Math.Max(1, (int)Math.Round(length / TieSpacing));
            for (var k = 0; k < ties; k++)
            {
                var (centre, sideways, _) = Frame(part, (k + 0.5) / ties, y0, y1, x0, z0, length);
                var tieSeed = Hash(p * 104729 + k * 31 + 7);
                var along = new float3(sideways.Z, 0f, -sideways.X);
                Box(vertices, indices, centre, sideways, along, -TieLength * 0.5f, TieLength * 0.5f, BallastUnder, TieTop, TieWidth, Category.Sleepers, tieSeed);
                foreach (var side in (ReadOnlySpan<float>)[-RailCentre, RailCentre])
                    Box(vertices, indices, centre, sideways, along, side - PlateAcross * 0.5f, side + PlateAcross * 0.5f, TieTop, RailFoot, PlateAlong,
                        Category.BasePlate, tieSeed);
            }
        }

        var (low, high) = (float.MaxValue, float.MinValue);
        foreach (var v in vertices)
            (low, high) = (MathF.Min(low, v.Position.Y), MathF.Max(high, v.Position.Y));
        return ([.. vertices], [.. indices], vertices.Count > 0 ? low : 0f, vertices.Count > 0 ? high : 0f);
    }

    /// Where a share t of the way along a part is (from the tile's corner, at its formation's height there), which way's to its right
    /// (a unit vector, flat), and how far along it that is.
    private static (float3 Centre, float3 Side, float Along) Frame(TrackPart part, double t, double y0, double y1, double x0, double z0, double length)
    {
        var (x, z) = part.At(t);
        var (dx, dz) = part.DirectionAt(t);
        return (new float3((float)(x - x0), (float)(y0 + (y1 - y0) * t), (float)(z - z0)), new float3((float)-dz, 0f, (float)dx), (float)(length * t));
    }

    /// A profile drawn along the frames, so far to the side and so far up: each edge of it its own strip (flat across, so its corners
    /// stay sharp), outward to its left; a closed profile's last edge back to its first too, except its bottom (its first edge: what it
    /// stands on). Texture along in metres along the part, and across in metres round the profile (or, flat, how far to the side).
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

    /// A box across the track (a tie, a plate): from across0 to across1 sideways, bottom to top up, width along it; its top and four
    /// sides (its bottom's never seen). Texture in metres: across it, and along it or up its sides.
    private static void Box(List<TrackVertex> vertices, List<uint> indices, float3 centre, float3 side, float3 along, float across0, float across1,
        float bottom, float top, float width, Category category, float seed)
    {
        var material = new float2((float)category, seed);
        var half = width * 0.5f;
        float3 At(float across, float forward, float up) => centre + side * across + along * forward + new float3(0f, up, 0f);
        void Quad(float3 a, float3 b, float3 c, float3 d, float3 normal, float2 uvA, float2 uvC)
        {
            var first = (uint)vertices.Count;
            vertices.Add(new TrackVertex(a, normal, uvA, material));
            vertices.Add(new TrackVertex(b, normal, new float2(uvC.X, uvA.Y), material));
            vertices.Add(new TrackVertex(c, normal, uvC, material));
            vertices.Add(new TrackVertex(d, normal, new float2(uvA.X, uvC.Y), material));
            TrackMesh.Quad(vertices, indices, first, first + 1, first + 2, first + 3);
        }

        var up = new float3(0f, 1f, 0f);
        var height = top - bottom;
        Quad(At(across0, -half, top), At(across1, -half, top), At(across1, half, top), At(across0, half, top), up, new float2(across0, -half), new float2(across1, half));
        Quad(At(across0, -half, bottom), At(across1, -half, bottom), At(across1, -half, top), At(across0, -half, top), -along, new float2(across0, 0f), new float2(across1, height));
        Quad(At(across1, half, bottom), At(across0, half, bottom), At(across0, half, top), At(across1, half, top), along, new float2(across0, 0f), new float2(across1, height));
        Quad(At(across0, half, bottom), At(across0, -half, bottom), At(across0, -half, top), At(across0, half, top), -side, new float2(-half, 0f), new float2(half, height));
        Quad(At(across1, -half, bottom), At(across1, half, bottom), At(across1, half, top), At(across1, -half, top), side, new float2(-half, 0f), new float2(half, height));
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
/// culled against the view.
public sealed class TrackMeshes : IDisposable
{
    private sealed record Built(Mesh? Mesh, float Low, float High);

    private readonly Dictionary<Tile, Built> _tiles = [];

    /// The route tiles with a mesh.
    public IEnumerable<Tile> Tiles => _tiles.Keys;

    /// A tile's track taken (null or nothing in it: none), in place of what it had.
    public void Set(Tile tile, (TrackVertex[] Vertices, uint[] Indices, float Low, float High)? built)
    {
        Remove(tile);
        if (built is not { } b || b.Vertices.Length == 0)
            return;
        _tiles[tile] = new Built(Mesh.Create<TrackVertex>(b.Vertices, TrackVertex.Layout, b.Indices, later: true), b.Low, b.High);
    }

    public void Remove(Tile tile)
    {
        if (_tiles.Remove(tile, out var gone))
            gone.Mesh?.Dispose();
    }

    /// Draws the tiles' track in view (the terrain source's origin: which route tile is its (0, 0)). The pipeline's bound; push writes
    /// each tile's corner relative to the camera.
    public void Draw(Brutal.VulkanApi.CommandBuffer cmd, Tile origin, double cx, double cy, double cz, ViewCone view, Action<float3> push)
    {
        foreach (var (tile, built) in _tiles)
        {
            if (built.Mesh is not { } mesh)
                continue;
            var (ox, oz) = ((tile.I - origin.I) * World.Tiles.Size, -(tile.J - origin.J) * World.Tiles.Size);
            var offset = new float3((float)(ox - cx), (float)-cy, (float)(oz - cz));
            var centre = offset + new float3((float)World.Tiles.Size * 0.5f, (built.Low + built.High) * 0.5f, (float)-World.Tiles.Size * 0.5f);
            if (!view.Sees(centre, (float)World.Tiles.Size * 0.75f + (built.High - built.Low)))
                continue;
            push(offset);
            mesh.Draw(cmd);
        }
    }

    public void Dispose()
    {
        foreach (var built in _tiles.Values)
            built.Mesh?.Dispose();
        _tiles.Clear();
    }
}
