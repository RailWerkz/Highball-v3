using System.Collections.Concurrent;
using Brutal.VulkanApi;
using RailWerkz.Core.Logging;
using RailWerkz.Vulkan;

namespace Highball.World;

/// Textured models placed on the route (route objects, each by its model's name: looksOf gives its shapes, each with its material, at
/// the foot of it, facing +z; null where there's none), drawn as they come: a tile's at a time, a mesh for each texture there, each
/// placed where its object stands, turned to face the way it's set to; built again only where they've changed, in the background
/// (BackgroundBuilds: a tile's models drawn as they were until it's done, TakeIn; its textures decoded there too). Drawn with the models'
/// pipeline (model.frag: both sides, alpha cut at a half) and into the sun's shadows. The road signs' (SignMeshes) and the buildings'
/// (BuildingMeshes). Each object can bring shapes of its own besides its model's (extrasOf: a railway sign's text, in its model's axes).
/// With ownRoughness each material's roughness goes to the shader with its vertices (TrackVertex.Material's y, negated: model.frag),
/// so a matte one (shingles, brick) has no sheen; without, every one's drawn as the models' shader has them by default. With it too, a
/// material named as one in the material library (a building's siding, brick, shingles) has that one's look go with its vertices
/// (TrackVertex.Material's x: -1 - the look), its normals, occlusion and roughness read from there under its own colour (model.frag).
public sealed class PlacedModels(string name, float reach, Func<string, List<(ModelFile.Shape Shape, ModelFile.Look Look)>?> looksOf,
    Func<RouteObject, List<(ModelFile.Shape Shape, ModelFile.Look Look)>?>? extrasOf = null, bool ownRoughness = false) : IDisposable
{
    /// Each look's texture, by its key (read in the background too: a look's decoded there if it has none yet).
    private readonly ConcurrentDictionary<int, TextureBinding> _textures = [];
    private readonly List<Texture2D> _images = [];

    /// Each tile's meshes drawn, and the models wanted there (those its meshes are being built from, once they differ).
    private readonly Dictionary<Tile, (List<(TextureBinding Texture, Mesh Mesh)> Meshes, List<RouteObject> Placed)> _tiles = [];

    /// A tile's models built in the background: from what (taken in only if they're still what's wanted there, and the looks are those
    /// they were built from: Generation), each look's key, the look, and its mesh's vertices and indices (metres from the tile's corner).
    private sealed record Built(Tile Tile, List<RouteObject> Placed, int Generation, List<(int Key, ModelFile.Look Look, TrackVertex[] Vertices, uint[] Indices)> Groups);

    /// The looks with no texture yet, decoded in the background, once each (by its key), until their textures are made.
    private readonly ConcurrentDictionary<int, Lazy<ModelTextures.Pixels>> _decoded = [];

    private readonly BackgroundBuilds<Built> _builds = new(name);

    /// Counts the times the models' looks were let go (Unload): what was built from those before isn't taken in.
    private int _generation;

    /// Counts the times what's drawn changed (for the shadows' kept layers).
    public int Version { get; private set; }

    /// The models to draw in the tiles given (only; every tile, none given), in place of those there before: each tile whose models
    /// changed built again (in the background; one left with none let go now).
    public void Set(IEnumerable<RouteObject> placed, IReadOnlySet<Tile>? only = null)
    {
        var byTile = placed.Where(o => only is null || only.Contains(o.Tile)).GroupBy(o => o.Tile).ToDictionary(g => g.Key, g => g.OrderBy(o => o.Id).ToList());
        foreach (var tile in _tiles.Keys.Where(t => (only is null || only.Contains(t)) && !byTile.ContainsKey(t)).ToList())
        {
            Free(_tiles[tile]);
            _tiles.Remove(tile);
            Version++;
        }

        var due = new List<(Tile Tile, List<RouteObject> Placed)>();
        foreach (var (tile, here) in byTile)
        {
            if (_tiles.TryGetValue(tile, out var was) && was.Placed.SequenceEqual(here))
                continue;
            _tiles[tile] = (was.Meshes ?? [], here);
            due.Add((tile, here));
        }

        if (due.Count == 0)
            return;
        var generation = _generation;
        _builds.Start(() => [.. due.Select(d => Build(d.Tile, d.Placed, generation))]);
    }

    /// Once a frame: the tiles built in the background taken in, each in place of what was drawn there (if it's still what's wanted).
    public void TakeIn()
    {
        foreach (var (tile, placed, generation, groups) in _builds.Finished())
        {
            if (generation != _generation || !_tiles.TryGetValue(tile, out var now) || !ReferenceEquals(now.Placed, placed))
                continue;
            Free(now);
            _tiles[tile] = ([.. groups.Select(g => (TextureOf(g.Key, g.Look), Mesh.Create<TrackVertex>(g.Vertices, TrackVertex.Layout, g.Indices, later: true)))],
                placed);
            Version++;
        }
    }

    /// Every tile built again from scratch, its textures made again (the models' looks have changed: read at another size).
    public void Rebuild()
    {
        var all = _tiles.Values.SelectMany(t => t.Placed).ToList();
        Unload();
        Set(all);
    }

    /// A tile's models built (metres from its corner): each one's shapes placed at its foot, its +z turned the way it faces; each look
    /// with no texture yet decoded. In the background.
    private Built Build(Tile tile, List<RouteObject> placed, int generation)
    {
        var corner = (X: tile.I * Tiles.Size, Z: -tile.J * Tiles.Size);
        var builders = new Dictionary<int, (List<TrackVertex> Vertices, List<uint> Indices, ModelFile.Look Look)>();
        foreach (var o in placed)
        {
            if (looksOf(o.Model) is not { } model)
                continue;
            var looks = extrasOf?.Invoke(o) is { Count: > 0 } extras ? [.. model, .. extras] : model;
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
                var material = ownRoughness
                    ? new float2(MaterialLibrary.Find(look.Name) is null ? 0f : -1f - MaterialLibrary.LookOf(look.Name, "Building"), -Math.Clamp(look.Roughness, 0.01f, 1f))
                    : default;
                for (var k = 0; k < shape.Positions.Length; k++)
                {
                    var (p, n) = (shape.Positions[k], shape.Normals[k]);
                    b.Vertices.Add(new TrackVertex(foot + xAxis * p.X + new float3(0f, p.Y, 0f) + zAxis * p.Z, xAxis * n.X + new float3(0f, n.Y, 0f) + zAxis * n.Z,
                        shape.Uvs[k], material));
                }

                foreach (var index in shape.Indices)
                    b.Indices.Add(first + index);
            }
        }

        var groups = builders.Where(b => b.Value.Indices.Count > 0).ToList();
        foreach (var (key, (_, _, look)) in groups)
            if (!_textures.ContainsKey(key))
                _ = _decoded.GetOrAdd(key, _ => new Lazy<ModelTextures.Pixels>(() => ModelTextures.Decode(look, name))).Value;
        return new Built(tile, placed, generation, [.. groups.Select(b => (b.Key, b.Value.Look, b.Value.Vertices.ToArray(), b.Value.Indices.ToArray()))]);
    }

    /// A look's texture (ModelTextures), made the first time it's wanted (from its pixels, if they were decoded in the background).
    private TextureBinding TextureOf(int key, ModelFile.Look look)
    {
        if (_textures.TryGetValue(key, out var known))
            return known;
        var image = ModelTextures.Make(_decoded.TryRemove(key, out var decoded) ? decoded.Value : ModelTextures.Decode(look, name), name);
        _images.Add(image);
        return _textures[key] = ModelMaps.Plain(image, _images);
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
        _decoded.Clear();
        _generation++;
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

    private readonly ConcurrentDictionary<string, Lazy<List<(ModelFile.Shape Shape, ModelFile.Look Look)>?>> _models = new(StringComparer.OrdinalIgnoreCase);
    private readonly PlacedModels _placed;

    public BuildingMeshes() => _placed = new PlacedModels("buildings", DrawReach, LooksOf, ownRoughness: true);

    public int Version => _placed.Version;

    /// The buildings built in the background taken in (PlacedModels.TakeIn).
    public void TakeIn() => _placed.TakeIn();

    /// A building's shapes and materials, read the first time they're wanted, once (on the main thread or in the background).
    public List<(ModelFile.Shape Shape, ModelFile.Look Look)>? LooksOf(string name) =>
        _models.GetOrAdd(name, n => new Lazy<List<(ModelFile.Shape Shape, ModelFile.Look Look)>?>(() => ReadLooks(n))).Value;

    private static List<(ModelFile.Shape Shape, ModelFile.Look Look)>? ReadLooks(string name)
    {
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

        return looks;
    }

    /// A building's footprint in its own axes (x across, z its front's way): its least and most x and z; null where it has no model.
    public (double MinX, double MinZ, double MaxX, double MaxZ)? FootprintOf(string name)
    {
        if (LooksOf(name) is not { Count: > 0 } looks)
            return null;
        var points = looks.SelectMany(l => l.Shape.Positions).ToList();
        return points.Count == 0 ? null : (points.Min(p => p.X), points.Min(p => p.Z), points.Max(p => p.X), points.Max(p => p.Z));
    }

    /// The buildings to draw (the route's structures) in the tiles given, in place of those there before.
    public void Set(IEnumerable<RouteObject> objects, IReadOnlySet<Tile> only) => _placed.Set(objects.Where(o => o.Kind == ObjectKind.Structure), only);

    public void Draw(CommandBuffer cmd, VkPipelineLayout layout, Tile origin, double cx, double cy, double cz, ViewCone view, Action<float3> push) =>
        _placed.Draw(cmd, layout, origin, cx, cy, cz, view, push);

    public void DrawCasters(CommandBuffer cmd, Tile origin, double cx, double cy, double cz, Func<float3, float, bool> inCascade, Action<float3> push) =>
        _placed.DrawCasters(cmd, origin, cx, cy, cz, inCascade, push);

    public void Dispose() => _placed.Dispose();
}
