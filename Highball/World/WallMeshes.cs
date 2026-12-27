using Brutal.VulkanApi;
using RailWerkz.Vulkan;

namespace Highball.World;

/// The retaining walls, drawn: each a mesh of its own (WallLine.Lay), in what it's made of (the bridges' deck concrete unless it's set),
/// with the track's pipeline, and into the sun's shadows. And the bridges laid by outline, the same way (each by its outline's number: a
/// store of their own, WorldRenderer.DeckMeshes).
public sealed class WallMeshes : IDisposable
{
    /// How far from the camera they're drawn (metres).
    private const float DrawReach = 3000f;

    private readonly Dictionary<int, (Mesh Mesh, Tile Tile, (double X, double Z) Middle, float Radius)> _walls = [];

    /// Counts the times what's drawn changed (for the shadows' kept layers).
    public int Version { get; private set; }

    /// A wall built again from its run's line (in the route's metres, measured; it's the index'th in it), in place of what it had.
    public void Set(int id, WallLine line, int index, WallLook look)
    {
        Remove(id);
        var tile = Tiles.Under(line.Cut[0]);
        var b = new MeshBuilder((tile.I * Tiles.Size, -tile.J * Tiles.Size));
        line.Lay(b, new float2(MaterialLibrary.Code(8, MaterialLibrary.LookOf(look.Material, "Bridge.Deck")), 0.5f),
            new float2(MaterialLibrary.Code(8, MaterialLibrary.LookOf(null, "Pole.Galvanized")), 0.5f), index);
        Keep(id, b, tile, line.Bounds, line.Foot.Min(), line.Top.Max());
    }

    /// A bridge laid by outline built again (groundAt: the ground's height, at the route's metres), in place of what it had.
    public void Set(int id, OutlineDeck deck, Func<(double X, double Z), double> groundAt)
    {
        Remove(id);
        var tile = Tiles.Under(deck.Corners[0]);
        var b = new MeshBuilder((tile.I * Tiles.Size, -tile.J * Tiles.Size));
        BridgeMeshes.OutlineBridge(b, deck, groundAt);
        var level = (float)deck.Ring.Average(p => p.Y);
        Keep(id, b, tile, deck.Bounds, level - 12f, level + 2f);
    }

    private void Keep(int id, MeshBuilder b, Tile tile, (double X0, double Z0, double X1, double Z1) bounds, float low, float high)
    {
        if (b.Build() is not { } mesh)
            return;
        var middle = (X: (bounds.X0 + bounds.X1) * 0.5, Z: (bounds.Z0 + bounds.Z1) * 0.5);
        _walls[id] = (mesh, tile, middle, (float)Math.Sqrt(Math.Pow(bounds.X1 - middle.X, 2) + Math.Pow(bounds.Z1 - middle.Z, 2)) + high - low + 2f);
        _heights[id] = (low + high) * 0.5f;
        Version++;
    }

    /// The height of each's middle.
    private readonly Dictionary<int, float> _heights = [];

    public void Remove(int id)
    {
        _heights.Remove(id);
        if (!_walls.Remove(id, out var was))
            return;
        was.Mesh.Dispose();
        Version++;
    }

    private void DrawSeen(CommandBuffer cmd, Tile origin, double cx, double cy, double cz, Func<float3, float, bool> sees, Action<float3> push)
    {
        foreach (var (id, wall) in _walls)
        {
            var centre = new float3((float)(wall.Middle.X - origin.I * Tiles.Size - cx), (float)(_heights[id] - cy), (float)(wall.Middle.Z + origin.J * Tiles.Size - cz));
            if (centre.X * centre.X + centre.Z * centre.Z > (DrawReach + wall.Radius) * (DrawReach + wall.Radius) || !sees(centre, wall.Radius))
                continue;
            push(new float3((float)((wall.Tile.I - origin.I) * Tiles.Size - cx), (float)-cy, (float)(-(wall.Tile.J - origin.J) * Tiles.Size - cz)));
            wall.Mesh.Draw(cmd);
        }
    }

    /// Draws them in view within DrawReach, with the track's pipeline and textures bound (push each one's offset).
    public void Draw(CommandBuffer cmd, Tile origin, double cx, double cy, double cz, ViewCone view, Action<float3> push) =>
        DrawSeen(cmd, origin, cx, cy, cz, view.Sees, push);

    /// Draws them into the sun's shadows, those that could shade the cascade.
    public void DrawCasters(CommandBuffer cmd, Tile origin, double cx, double cy, double cz, Func<float3, float, bool> inCascade, Action<float3> push) =>
        DrawSeen(cmd, origin, cx, cy, cz, inCascade, push);

    public void Dispose()
    {
        foreach (var wall in _walls.Values)
            wall.Mesh.Dispose();
        _walls.Clear();
        _heights.Clear();
    }
}
