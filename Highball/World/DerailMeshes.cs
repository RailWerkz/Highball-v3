using System.Numerics;
using Brutal.VulkanApi;
using RailWerkz.Vulkan;

namespace Highball.World;

/// The derails placed (TrackNetwork.DerailPlacements): each of their models (left or right hand, on the rail or flopped over off it)
/// loaded once as it's first wanted, and drawn on its rail as each stands now (OnOf), so nothing's built again as one's worked. Drawn, and
/// into the sun's shadows, as the moving bridges are (MovingBridgeMeshes).
public sealed class DerailMeshes : IDisposable
{
    /// How far from the camera they're drawn (metres).
    private const double DrawReach = 500.0;

    private sealed record Model(List<(KeptTexture Texture, Mesh Mesh)> Meshes, float Reach);

    /// A model read in the background: each look's key, the look and its vertices.
    private sealed record Built(string Name, float Reach, List<(int Key, ModelFile.Look Look, TrackVertex[] Vertices, uint[] Indices)> Groups);

    private readonly KeptTextures<int> _textures = new("derails textures");
    private readonly BackgroundBuilds<Built> _builds = new("derails");
    private readonly Dictionary<string, Model> _models = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _asked = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<Tile, List<DerailPlacement>> _tiles = [];

    /// Whether each is on its rail now (none: as it was placed).
    public Func<RouteObject, bool>? OnOf { get; set; }

    /// The one the pointer's over (drawn outlined), if there is one.
    public int? Hovered { get; set; }

    /// Those placed.
    public IEnumerable<DerailPlacement> Placed => _tiles.Values.SelectMany(t => t);

    /// The derails in the tiles given, in place of those there before.
    public void Set(IEnumerable<DerailPlacement> placements, IReadOnlySet<Tile> only)
    {
        foreach (var tile in only)
            _tiles.Remove(tile);
        foreach (var placed in placements)
        {
            if (!only.Contains(placed.Tile))
                continue;
            if (!_tiles.TryGetValue(placed.Tile, out var here))
                _tiles[placed.Tile] = here = [];
            here.Add(placed);
            Ask(placed.Object.Model);
            Ask(placed.Object.Model + TrackNetwork.DerailOff);
        }
    }

    private void Ask(string name)
    {
        if (_asked.Add(name) && PlacedFiles.Find(name) is { } file)
            _builds.Start(() => [Build(name, file)]);
    }

    private Built Build(string name, string file)
    {
        var groups = new List<(int, ModelFile.Look, TrackVertex[], uint[])>();
        var reach = 0f;
        foreach (var (shape, look) in ModelFile.ReadLooks(file))
        {
            var (key, material) = PlacedModels.Painted(look, PlacedFiles.Textures, ownRoughness: true);
            groups.Add((key, look, [.. shape.Positions.Select((p, k) => new TrackVertex(p, shape.Normals[k], shape.Uvs[k], material))], shape.Indices));
            foreach (var p in shape.Positions)
                reach = MathF.Max(reach, p.X * p.X + p.Y * p.Y + p.Z * p.Z);
            _textures.Read(key, () => PlacedModels.Read(look, PlacedFiles.Textures, "derails"));
        }

        return new Built(name, MathF.Sqrt(reach), groups);
    }

    /// Once a frame: the models read in the background taken in.
    public void TakeIn()
    {
        foreach (var built in _builds.Finished())
            _models[built.Name] = new Model([.. built.Groups.Select(g => (_textures.Of(g.Key, () => PlacedModels.Read(g.Look, PlacedFiles.Textures, "derails")),
                Mesh.Create<TrackVertex>(g.Vertices, TrackVertex.Layout, g.Indices, later: true, name: "derail.mesh")))], built.Reach);
        _textures.TakeIn(() => _models.Values.SelectMany(m => m.Meshes).Select(m => m.Texture));
    }

    /// Each near enough, and wanted, with its place from the camera and its turn.
    private IEnumerable<(int Id, Model Model, float3 Offset, Quaternion Turn)> Near(Tile origin, double cx, double cy, double cz, Func<float3, float, bool> sees)
    {
        foreach (var here in _tiles.Values)
            foreach (var placed in here)
            {
                var (x, y, z) = (placed.X - origin.I * Tiles.Size - cx, placed.Y - cy, placed.Z + origin.J * Tiles.Size - cz);
                if (x * x + z * z > DrawReach * DrawReach)
                    continue;
                var o = placed.Object;
                var on = OnOf?.Invoke(o) ?? !o.StartsOff;
                var offset = new float3((float)x, (float)y, (float)z);
                if (_models.TryGetValue(on ? o.Model : o.Model + TrackNetwork.DerailOff, out var model) && sees(offset, model.Reach))
                    yield return (o.Id, model, offset, placed.Turn);
            }
    }

    /// Draws them in view within reach, with the models' pipeline bound (MovingBridgeMeshes.Draw).
    public void Draw(CommandBuffer cmd, VkPipelineLayout layout, Tile origin, double cx, double cy, double cz, ViewCone view, Action<float3, Quaternion> push)
    {
        foreach (var (_, model, offset, turn) in Near(origin, cx, cy, cz, view.Sees))
        {
            push(offset, turn);
            foreach (var (texture, mesh) in model.Meshes)
                if (texture.Bind(cmd, layout))
                    mesh.Draw(cmd);
        }
    }

    /// Draws them into the sun's shadows, with the vehicles' casters' pipeline bound.
    public void DrawCasters(CommandBuffer cmd, Tile origin, double cx, double cy, double cz, Func<float3, float, bool> inCascade, Action<float4, Quaternion> push)
    {
        foreach (var (_, model, offset, turn) in Near(origin, cx, cy, cz, inCascade))
        {
            push(new float4(offset, 1f), turn);
            foreach (var (_, mesh) in model.Meshes)
                mesh.Draw(cmd);
        }
    }

    /// Draws the hovered one into the outline's mask (VehicleOutline.Record), and where it lies from the camera.
    public (float3 Min, float3 Max)? DrawSilhouette(CommandBuffer cmd, Tile origin, double cx, double cy, double cz, Action<float4, Quaternion> push)
    {
        foreach (var (id, model, offset, turn) in Near(origin, cx, cy, cz, static (_, _) => true))
        {
            if (id != Hovered)
                continue;
            push(new float4(offset, 1f), turn);
            foreach (var (_, mesh) in model.Meshes)
                mesh.Draw(cmd);
            var reach = new float3(model.Reach, model.Reach, model.Reach);
            return (offset - reach, offset + reach);
        }

        return null;
    }

    public void Dispose()
    {
        foreach (var (_, mesh) in _models.Values.SelectMany(m => m.Meshes))
            mesh.Dispose();
        _models.Clear();
        _tiles.Clear();
        _textures.Dispose();
    }
}
