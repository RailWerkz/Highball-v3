using Brutal.StbApi;
using Brutal.VulkanApi;
using RailWerkz.Core.Logging;
using RailWerkz.Vulkan;

namespace Highball.World;

/// Textured models placed on the route (route objects, each by its model's name: looksOf gives its shapes, each with its material, at
/// the foot of it, facing +z; null where there's none), drawn as they come: a tile's at a time, a mesh for each texture there, each
/// placed where its object stands, turned to face the way it's set to; built again only where they've changed. Drawn with the models'
/// pipeline (model.frag: both sides, alpha cut at a half) and into the sun's shadows. The road signs' (SignMeshes) and the buildings'
/// (BuildingMeshes).
public sealed class PlacedModels(string name, float reach, Func<string, List<(ModelFile.Shape Shape, ModelFile.Look Look)>?> looksOf) : IDisposable
{
    private readonly Dictionary<int, TextureBinding> _textures = [];
    private readonly List<Texture2D> _images = [];
    private readonly Dictionary<Tile, (List<(TextureBinding Texture, Mesh Mesh)> Meshes, List<RouteObject> Placed)> _tiles = [];
    private List<RouteObject> _all = [];

    /// Counts the times what's drawn changed (for the shadows' kept layers).
    public int Version { get; private set; }

    /// The models to draw, in place of those before: each tile whose models changed built again.
    public void Set(IEnumerable<RouteObject> placed)
    {
        _all = [.. placed];
        var byTile = _all.GroupBy(o => o.Tile).ToDictionary(g => g.Key, g => g.OrderBy(o => o.Id).ToList());
        foreach (var tile in _tiles.Keys.Where(t => !byTile.ContainsKey(t)).ToList())
        {
            Free(_tiles[tile]);
            _tiles.Remove(tile);
            Version++;
        }

        foreach (var (tile, here) in byTile)
        {
            if (_tiles.TryGetValue(tile, out var was) && was.Placed.SequenceEqual(here))
                continue;
            if (was.Placed is not null)
                Free(was);
            _tiles[tile] = Build(tile, here);
            Version++;
        }
    }

    /// Every tile built again from scratch, its textures made again (the models' looks have changed: read at another size).
    public void Rebuild()
    {
        var all = _all;
        Unload();
        Set(all);
    }

    /// A tile's models built (metres from its corner): each one's shapes placed at its foot, its +z turned the way it faces.
    private (List<(TextureBinding, Mesh)>, List<RouteObject>) Build(Tile tile, List<RouteObject> placed)
    {
        var corner = (X: tile.I * Tiles.Size, Z: -tile.J * Tiles.Size);
        var builders = new Dictionary<int, (List<TrackVertex> Vertices, List<uint> Indices, ModelFile.Look Look)>();
        foreach (var o in placed)
        {
            if (looksOf(o.Model) is not { } looks)
                continue;
            var (sin, cos) = Math.SinCos(o.Heading * Math.PI / 180.0);
            var zAxis = new float3((float)sin, 0f, (float)-cos);
            var xAxis = new float3(zAxis.Z, 0f, -zAxis.X);
            var foot = new float3((float)(o.X - corner.X), (float)o.Y, (float)(o.Z - corner.Z));
            foreach (var (shape, look) in looks)
            {
                var key = look.Image is { } image ? image.GetHashCode() : HashCode.Combine(look.Name, look.Colour);
                if (!builders.TryGetValue(key, out var b))
                    builders[key] = b = ([], [], look);
                var first = (uint)b.Vertices.Count;
                for (var k = 0; k < shape.Positions.Length; k++)
                {
                    var (p, n) = (shape.Positions[k], shape.Normals[k]);
                    b.Vertices.Add(new TrackVertex(foot + xAxis * p.X + new float3(0f, p.Y, 0f) + zAxis * p.Z, xAxis * n.X + new float3(0f, n.Y, 0f) + zAxis * n.Z,
                        shape.Uvs[k], default));
                }

                foreach (var index in shape.Indices)
                    b.Indices.Add(first + index);
            }
        }

        var meshes = new List<(TextureBinding, Mesh)>();
        foreach (var (key, (vertices, indices, look)) in builders)
            if (indices.Count > 0)
                meshes.Add((TextureOf(key, look), Mesh.Create<TrackVertex>([.. vertices], TrackVertex.Layout, [.. indices], later: true)));
        return (meshes, placed);
    }

    /// A look's texture: its image (sRGB), or (none) its colour; made the first time it's wanted.
    private TextureBinding TextureOf(int key, ModelFile.Look look)
    {
        if (_textures.TryGetValue(key, out var known))
            return known;
        Texture2D image;
        try
        {
            if (look.Image is { } bytes)
            {
                using var decoded = Stb.LoadFromMemory(bytes, 4);
                image = Texture2D.FromPixels(decoded.Width, decoded.Height, decoded.AsSpan(), true, true, srgb: true, name: name);
            }
            else
            {
                static byte Of(float v) => (byte)Math.Clamp((int)MathF.Round(v * 255f), 0, 255);
                image = Texture2D.FromPixels(1, 1, [Of(look.Colour.X), Of(look.Colour.Y), Of(look.Colour.Z), 255], true, false, name: name);
            }
        }
        catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException)
        {
            Log.Warn($"{name}: {e.Message}");
            image = Texture2D.Solid(new byte4(255, 255, 255, 255));
        }

        _images.Add(image);
        return _textures[key] = new TextureBinding(image);
    }

    private static void Free((List<(TextureBinding Texture, Mesh Mesh)> Meshes, List<RouteObject> Placed) built)
    {
        foreach (var (_, mesh) in built.Meshes)
            mesh.Dispose();
    }

    /// The offset of a tile's corner from the camera, and whether it's near enough (and, as sees says, where it's wanted) to draw.
    private (float3 Offset, bool Drawn) Where(Tile tile, Tile origin, double cx, double cy, double cz, Func<float3, float, bool> sees)
    {
        var offset = new float3((float)((tile.I - origin.I) * Tiles.Size - cx), (float)-cy, (float)(-(tile.J - origin.J) * Tiles.Size - cz));
        var centre = offset + new float3((float)Tiles.Size * 0.5f, 0f, (float)-Tiles.Size * 0.5f);
        var far = MathF.Sqrt(centre.X * centre.X + centre.Z * centre.Z) - (float)Tiles.Size * 0.75f;
        return (offset, far <= reach && sees(centre, (float)Tiles.Size * 0.75f));
    }

    /// Draws them in view within reach, with the models' pipeline bound (its layout's set 0 each texture; push each tile's offset).
    public void Draw(CommandBuffer cmd, VkPipelineLayout layout, Tile origin, double cx, double cy, double cz, ViewCone view, Action<float3> push)
    {
        foreach (var (tile, (meshes, _)) in _tiles)
        {
            if (meshes.Count == 0 || Where(tile, origin, cx, cy, cz, view.Sees) is not { Drawn: true } at)
                continue;
            push(at.Offset);
            foreach (var (texture, mesh) in meshes)
            {
                texture.Bind(cmd, layout);
                mesh.Draw(cmd);
            }
        }
    }

    /// Draws them into the sun's shadows, those that could shade the cascade (with its casters' pipeline bound; push each tile's offset).
    public void DrawCasters(CommandBuffer cmd, Tile origin, double cx, double cy, double cz, Func<float3, float, bool> inCascade, Action<float3> push)
    {
        foreach (var (tile, (meshes, _)) in _tiles)
        {
            if (meshes.Count == 0 || Where(tile, origin, cx, cy, cz, inCascade) is not { Drawn: true } at)
                continue;
            push(at.Offset);
            foreach (var (_, mesh) in meshes)
                mesh.Draw(cmd);
        }
    }

    private void Unload()
    {
        foreach (var built in _tiles.Values)
            Free(built);
        _tiles.Clear();
        foreach (var binding in _textures.Values)
            binding.Dispose();
        foreach (var image in _images)
            image.Dispose();
        _textures.Clear();
        _images.Clear();
        Version++;
    }

    public void Dispose() => Unload();
}

/// The route's buildings (RouteObject, Kind Structure), drawn: each the model of its name in Content/Meshes/Buildings (<name>.glb, as
/// Tools/Trainz/import_buildings.py makes them: textured, at the foot of it), read the first time it's wanted (none where there's no
/// such file, or it won't read: a stand-in's drawn by the editor as its footprint).
public sealed class BuildingMeshes : IDisposable
{
    /// How far from the camera they're drawn (metres).
    private const float DrawReach = 2500f;

    private readonly Dictionary<string, List<(ModelFile.Shape Shape, ModelFile.Look Look)>?> _models = new(StringComparer.OrdinalIgnoreCase);
    private readonly PlacedModels _placed;

    public BuildingMeshes() => _placed = new PlacedModels("buildings", DrawReach, LooksOf);

    public int Version => _placed.Version;

    /// A building's shapes and materials, read the first time they're wanted.
    public List<(ModelFile.Shape Shape, ModelFile.Look Look)>? LooksOf(string name)
    {
        if (_models.TryGetValue(name, out var known))
            return known;
        List<(ModelFile.Shape, ModelFile.Look)>? looks = null;
        var path = RailWerkz.Core.IO.ContentPath.Get($"Meshes/Buildings/{name}.glb");
        try
        {
            if (File.Exists(path))
                looks = ModelFile.ReadLooks(path);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or System.Text.Json.JsonException or KeyNotFoundException or IndexOutOfRangeException)
        {
            Log.Warn($"Buildings: {name}: {e.Message}");
        }

        return _models[name] = looks;
    }

    /// A building's footprint in its own axes (x across, z its front's way): its least and most x and z; null where it has no model.
    public (double MinX, double MinZ, double MaxX, double MaxZ)? FootprintOf(string name)
    {
        if (LooksOf(name) is not { Count: > 0 } looks)
            return null;
        var points = looks.SelectMany(l => l.Shape.Positions).ToList();
        return points.Count == 0 ? null : (points.Min(p => p.X), points.Min(p => p.Z), points.Max(p => p.X), points.Max(p => p.Z));
    }

    /// The buildings to draw (the route's structures), in place of those before.
    public void Set(IEnumerable<RouteObject> objects) => _placed.Set(objects.Where(o => o.Kind == ObjectKind.Structure));

    public void Draw(CommandBuffer cmd, VkPipelineLayout layout, Tile origin, double cx, double cy, double cz, ViewCone view, Action<float3> push) =>
        _placed.Draw(cmd, layout, origin, cx, cy, cz, view, push);

    public void DrawCasters(CommandBuffer cmd, Tile origin, double cx, double cy, double cz, Func<float3, float, bool> inCascade, Action<float3> push) =>
        _placed.DrawCasters(cmd, origin, cx, cy, cz, inCascade, push);

    public void Dispose() => _placed.Dispose();
}
