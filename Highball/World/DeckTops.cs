using System.Runtime.InteropServices;
using Brutal.VulkanApi;
using RailWerkz.Vulkan;

namespace Highball.World;

/// A corner of a deck's surface: the ground's (TerrainVertex), and how much of each of the ground's materials it's painted
/// (GroundTextures.Materials' order, a byte each).
[StructLayout(LayoutKind.Sequential)]
public struct DeckVertex(float3 position, float3 normal, DeckShares paint)
{
    public float3 Position = position;
    public float3 Normal = normal;
    public DeckShares Paint = paint;

    public static readonly VertexAttribute[] Layout =
    [
        new(0, 3, 0), new(1, 3, 12), new(2, 4, 24, VkFormat.R8G8B8A8UNorm), new(3, 4, 28, VkFormat.R8G8B8A8UNorm), new(4, 4, 32, VkFormat.R8G8B8A8UNorm),
        new(5, 4, 36, VkFormat.R8G8B8A8UNorm),
    ];
}

[System.Runtime.CompilerServices.InlineArray(GroundPaint.Most)]
public struct DeckShares
{
    private byte _first;
}

/// The surfaces of the bridges laid by outline, drawn as ground: with the terrain's own shader (terrain_deck), so they're lit, wetted and
/// textured as the ground at their ends is, but painted with the deck's own paint (DeckPaint, a place a metre; ballast where there's none).
public sealed class DeckTops : IDisposable
{
    /// How far from the camera they're drawn (metres): past it the slab's own top, just under, is seen.
    private const float DrawReach = 3000f;

    private readonly Dictionary<int, (Mesh Mesh, (double X, double Z) Corner, float3 Centre, float Radius)> _tops = [];

    /// What each was built from, for its paint alone to be changed: its corners, where each is (the route's metres), and its triangles.
    private readonly Dictionary<int, (DeckVertex[] Vertices, (double X, double Z)[] At, uint[] Indices)> _built = [];

    /// A deck's surface built again, in place of what it had.
    public void Set(int id, OutlineDeck deck, DeckPaint? paint, TerrainSource source)
    {
        Remove(id);
        var corner = (X: Math.Floor(deck.Bounds.X0), Z: Math.Floor(deck.Bounds.Z0));
        var (vertices, at, indices, known) = (new List<DeckVertex>(), new List<(double X, double Z)>(), new List<uint>(), new Dictionary<(double, double), uint>());
        uint At((double X, double Z) p)
        {
            var key = (Math.Round(p.X, 4), Math.Round(p.Z, 4));
            if (known.TryGetValue(key, out var index))
                return index;
            const double d = 0.5;
            var normal = new float3((float)(deck.Height(p.X - d, p.Z) - deck.Height(p.X + d, p.Z)), 1f, (float)(deck.Height(p.X, p.Z - d) - deck.Height(p.X, p.Z + d)));
            vertices.Add(new DeckVertex(new float3((float)(p.X - corner.X), (float)deck.Height(p.X, p.Z), (float)(p.Z - corner.Z)),
                normal / MathF.Sqrt(normal.X * normal.X + 1f + normal.Z * normal.Z), Painted(paint, p)));
            at.Add(p);
            return known[key] = (uint)(vertices.Count - 1);
        }

        foreach (var piece in deck.Pieces(deck.Floor, 1.0))
            for (var k = 1; k + 1 < piece.Length; k++)
            {
                var (p, q, r) = (piece[0], piece[k], piece[k + 1]);
                // (Counter-clockwise seen from above, as the terrain's: a negative turn in x and z.)
                var turn = (q.X - p.X) * (r.Z - p.Z) - (q.Z - p.Z) * (r.X - p.X);
                if (Math.Abs(turn) < 1e-9)
                    continue;
                indices.AddRange(turn < 0.0 ? [At(p), At(q), At(r)] : [At(p), At(r), At(q)]);
            }

        if (indices.Count == 0)
            return;
        var (low, high) = (vertices.Min(v => v.Position.Y), vertices.Max(v => v.Position.Y));
        var (wide, deep) = ((float)(deck.Bounds.X1 - corner.X), (float)(deck.Bounds.Z1 - corner.Z));
        var mesh = Mesh.Create<DeckVertex>(CollectionsMarshal.AsSpan(vertices), DeckVertex.Layout, CollectionsMarshal.AsSpan(indices), name: "track.decks");
        _built[id] = ([.. vertices], [.. at], [.. indices]);
        _tops[id] = (mesh, source.FromRoute(corner), new float3(wide * 0.5f, (low + high) * 0.5f, deep * 0.5f), MathF.Sqrt(wide * wide + deep * deep) * 0.5f + high - low + 1f);
    }

    /// A deck's paint changed, its surface as it was.
    public void Paint(int id, DeckPaint? paint)
    {
        if (!_built.TryGetValue(id, out var built) || !_tops.TryGetValue(id, out var top))
            return;
        for (var k = 0; k < built.Vertices.Length; k++)
            built.Vertices[k].Paint = Painted(paint, built.At[k]);
        top.Mesh.Dispose();
        _tops[id] = top with { Mesh = Mesh.Create<DeckVertex>(built.Vertices, DeckVertex.Layout, built.Indices, name: "track.decks") };
    }

    /// What a place is painted, evenly between the four places round it: the rest of it ballast.
    private static DeckShares Painted(DeckPaint? paint, (double X, double Z) p)
    {
        var shares = default(DeckShares);
        shares[GroundTextures.Ballast] = 255;
        if (paint is null)
            return shares;
        Span<float> sum = stackalloc float[GroundPaint.Most];
        sum.Clear();
        var (x, z) = ((int)Math.Floor(p.X), (int)Math.Floor(p.Z));
        var (tx, tz) = ((float)(p.X - x), (float)(p.Z - z));
        for (var k = 0; k < 4; k++)
        {
            var w = ((k & 1) == 1 ? tx : 1f - tx) * (k > 1 ? tz : 1f - tz);
            var cell = paint.At(x + (k & 1), z + (k >> 1));
            for (var s = 0; s < GroundPaint.Slots; s++)
                sum[cell.MaterialIn(s) & GroundPaint.Most - 1] += cell.AmountIn(s) * w;
        }

        var total = 0f;
        foreach (var share in sum)
            total += share;
        sum[GroundTextures.Ballast] += MathF.Max(255f - total, 0f);
        for (var m = 0; m < GroundPaint.Most; m++)
            shares[m] = (byte)Math.Clamp((int)MathF.Round(sum[m]), 0, 255);
        return shares;
    }

    public void Remove(int id)
    {
        _built.Remove(id);
        if (_tops.Remove(id, out var was))
            was.Mesh.Dispose();
    }

    public bool Any => _tops.Count > 0;

    /// Draws those in view, with their pipeline bound (push each one's offset).
    public void Draw(CommandBuffer cmd, double cx, double cy, double cz, ViewCone view, Action<float3> push)
    {
        foreach (var top in _tops.Values)
        {
            var offset = new float3((float)(top.Corner.X - cx), (float)-cy, (float)(top.Corner.Z - cz));
            var centre = offset + top.Centre;
            if (centre.X * centre.X + centre.Z * centre.Z > DrawReach * DrawReach || !view.Sees(centre, top.Radius))
                continue;
            push(offset);
            top.Mesh.Draw(cmd);
        }
    }

    public void Dispose()
    {
        foreach (var top in _tops.Values)
            top.Mesh.Dispose();
        _tops.Clear();
        _built.Clear();
    }
}
