using System.Collections.Concurrent;
using Brutal.VulkanApi;
using RailWerkz.Core.Logging;
using RailWerkz.Vulkan;

namespace Highball.World;

/// Textured models placed on the route (route objects, each by its model's name, its options after (RouteObject.Whole): looksOf gives its shapes, each with its material, at
/// the foot of it, facing +z; null where there's none), drawn as they come: a tile's at a time, a mesh for each texture there, each
/// placed where its object stands, turned to face the way it's set to; built again only where they've changed, in the background
/// (BackgroundBuilds: a tile's models drawn as they were until it's done, TakeIn; its textures decoded there too). Drawn with the models'
/// pipeline (model.frag: both sides, alpha cut at a half) and into the sun's shadows. The road signs' (SignMeshes) and the buildings'
/// (BuildingMeshes). Each object can bring shapes of its own besides its model's (extrasOf: a railway sign's text, in its model's axes).
/// With ownRoughness each material's roughness goes to the shader with its vertices (TrackVertex.Material's y, negated: model.frag),
/// so a matte one (shingles, brick) has no sheen; without, every one's drawn as the models' shader has them by default. With it too, a
/// material named as one in the material library (a building's siding, brick, shingles) has that one's look go with its vertices
/// (TrackVertex.Material's x: -1 - the look), its normals, occlusion and roughness read from there under its own colour (model.frag).
/// With painted (a folder) a material named Body|<x>.png is painted with that texture there and its maps (ModelMaps.Painted), one drawn
/// for all that share it; Lamp|<x>.png the same, its glass glowing as the lamps come on, and Lit|<x>.png glowing day and night.
public sealed class PlacedModels(string name, float reach, Func<string, List<(ModelFile.Shape Shape, ModelFile.Look Look)>?> looksOf,
    Func<RouteObject, List<(ModelFile.Shape Shape, ModelFile.Look Look)>?>? extrasOf = null, bool ownRoughness = false, string? painted = null) : IDisposable
{
    /// Each look's texture, by its key, while a tile drawn uses it (read in the background as the tile's built).
    private readonly KeptTextures<int> _textures = new(name + " textures");

    /// Each tile's meshes drawn, the models wanted there (those its meshes are being built from, once they differ), and how far from
    /// the tile's middle those drawn reach (metres: a long building stands well out past its tile's edges).
    private readonly Dictionary<Tile, (List<(KeptTexture Texture, Mesh Mesh)> Meshes, List<RouteObject> Placed, float Radius)> _tiles = [];

    /// How far from its middle a tile's taken to reach at least (metres): past its corners.
    private const float TileRadius = (float)Tiles.Size * 0.75f;

    /// A tile's models built in the background: from what (taken in only if they're still what's wanted there, and the looks are those
    /// they were built from: Generation), how far from the tile's middle they reach, each look's key, the look, and its mesh's vertices
    /// and indices (metres from the tile's corner).
    private sealed record Built(Tile Tile, List<RouteObject> Placed, int Generation, float Radius, List<(int Key, ModelFile.Look Look, TrackVertex[] Vertices, uint[] Indices)> Groups);

    private readonly BackgroundBuilds<Built> _builds = new(name);

    /// Counts the times the models' looks were let go (Unload): what was built from those before isn't taken in.
    private int _generation;

    /// Counts the times what's drawn changed (for the shadows' kept layers).
    public int Version { get; private set; }

    /// Every model placed.
    public IEnumerable<RouteObject> Placed => _tiles.Values.SelectMany(t => t.Placed);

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
            _tiles[tile] = (was.Meshes ?? [], here, was.Radius);
            due.Add((tile, here));
        }

        if (due.Count == 0)
            return;
        var generation = _generation;
        _builds.Start(() => [.. due.Select(d => Build(d.Tile, d.Placed, generation))]);
    }

    /// Once a frame: the tiles built in the background taken in, each in place of what was drawn there (if it's still what's wanted);
    /// and the textures no tile's used for a while let go.
    public void TakeIn()
    {
        foreach (var (tile, placed, generation, radius, groups) in _builds.Finished())
        {
            if (generation != _generation || !_tiles.TryGetValue(tile, out var now) || !ReferenceEquals(now.Placed, placed))
                continue;
            Free(now);
            _tiles[tile] = ([.. groups.Select(g => (_textures.Of(g.Key, () => Read(g.Look, painted, name)), Mesh.Create<TrackVertex>(g.Vertices, TrackVertex.Layout, g.Indices, later: true, name: "models.mesh")))],
                placed, radius);
            Version++;
        }

        _textures.TakeIn(() => _tiles.Values.SelectMany(t => t.Meshes).Select(m => m.Texture));
    }

    /// Every tile built again from scratch, its textures made again (the models' looks have changed: read at another size).
    public void Rebuild()
    {
        var all = _tiles.Values.SelectMany(t => t.Placed).ToList();
        Unload();
        Set(all);
    }

    /// A tile's models built (metres from its corner): each one's shapes placed at its foot, its +z turned the way it faces; each look
    /// with no texture yet read. In the background.
    private Built Build(Tile tile, List<RouteObject> placed, int generation)
    {
        var corner = (X: tile.I * Tiles.Size, Z: -tile.J * Tiles.Size);
        var builders = new Dictionary<int, (List<TrackVertex> Vertices, List<uint> Indices, ModelFile.Look Look)>();
        foreach (var o in placed)
        {
            if (looksOf(o.Whole) is not { } model)
                continue;
            var looks = extrasOf?.Invoke(o) is { Count: > 0 } extras ? [.. model, .. extras] : model;
            var (sin, cos) = Math.SinCos(o.Heading * Math.PI / 180.0);
            var zAxis = new float3((float)sin, 0f, (float)-cos);
            var xAxis = new float3(zAxis.Z, 0f, -zAxis.X);
            var foot = new float3((float)(o.X - corner.X), (float)o.Y, (float)(o.Z - corner.Z));
            foreach (var (shape, look) in looks)
            {
                var (key, material) = Painted(look, painted, ownRoughness);
                if (!builders.TryGetValue(key, out var b))
                    builders[key] = b = ([], [], look);
                var first = (uint)b.Vertices.Count;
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
        var furthest = TileRadius * TileRadius;
        foreach (var (_, (vertices, _, _)) in groups)
            foreach (var vertex in vertices)
            {
                var from = vertex.Position - new float3((float)Tiles.Size * 0.5f, 0f, (float)-Tiles.Size * 0.5f);
                furthest = MathF.Max(furthest, from.X * from.X + from.Y * from.Y + from.Z * from.Z);
            }

        foreach (var (key, (_, _, look)) in groups)
            _textures.Read(key, () => Read(look, painted, name));
        return new Built(tile, placed, generation, MathF.Sqrt(furthest), [.. groups.Select(b => (b.Key, b.Value.Look, b.Value.Vertices.ToArray(), b.Value.Indices.ToArray()))]);
    }

    /// model.frag's lamp glass: glowing as the lamps come on, and day and night.
    private const float NightGlass = 4f, LitGlass = 5f;

    /// A painted look's texture file; null for any other's.
    private static string? PaintedFile(ModelFile.Look look, string? painted) =>
        painted is not null && look.Name.IndexOf('|') is > 0 and var bar && look.Name.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
            ? Path.Combine(painted, look.Name[(bar + 1)..])
            : null;

    /// A look's texture's key, and what goes with each of its vertices (TrackVertex.Material).
    internal static (int Key, float2 Material) Painted(ModelFile.Look look, string? painted, bool ownRoughness)
    {
        var file = PaintedFile(look, painted);
        return (file is not null ? file.GetHashCode() : look.Image is { } image ? image.GetHashCode() : HashCode.Combine(look.Name, look.Colour),
            file is not null
                ? new float2(look.Name.StartsWith("Lamp|", StringComparison.Ordinal) ? NightGlass : look.Name.StartsWith("Lit|", StringComparison.Ordinal) ? LitGlass : 0f, -0.6f)
                : ownRoughness
                ? new float2(MaterialLibrary.Find(look.Name) is null ? 0f : -1f - MaterialLibrary.LookOf(look.Name, "Building"), -Math.Clamp(look.Roughness, 0.01f, 1f))
                : default);
    }

    /// A look's texture read: its painted file with its maps, or its own image (its colour, with none).
    internal static ModelMaps.Maps Read(ModelFile.Look look, string? painted, string name) =>
        PaintedFile(look, painted) is { } file ? ModelMaps.Painted(file) : new ModelMaps.Maps(name, ModelTextures.Decode(look, name));

    private static void Free((List<(KeptTexture Texture, Mesh Mesh)> Meshes, List<RouteObject> Placed, float Radius) built)
    {
        foreach (var (_, mesh) in built.Meshes)
            mesh.Dispose();
    }

    /// The offset of a tile's corner from the camera, and whether it's near enough (and, as sees says, where it's wanted) to draw.
    private (float3 Offset, bool Drawn) Where(Tile tile, float radius, Tile origin, double cx, double cy, double cz, Func<float3, float, bool> sees)
    {
        var offset = new float3((float)((tile.I - origin.I) * Tiles.Size - cx), (float)-cy, (float)(-(tile.J - origin.J) * Tiles.Size - cz));
        var centre = offset + new float3((float)Tiles.Size * 0.5f, 0f, (float)-Tiles.Size * 0.5f);
        var far = MathF.Sqrt(centre.X * centre.X + centre.Z * centre.Z) - radius;
        return (offset, far <= reach && sees(centre, radius));
    }

    /// Draws them in view within reach, with the models' pipeline bound (its layout's set 0 each texture; push each tile's offset).
    public void Draw(CommandBuffer cmd, VkPipelineLayout layout, Tile origin, double cx, double cy, double cz, ViewCone view, Action<float3> push)
    {
        foreach (var (tile, (meshes, _, radius)) in _tiles)
        {
            if (meshes.Count == 0 || Where(tile, radius, origin, cx, cy, cz, view.Sees) is not { Drawn: true } at)
                continue;
            push(at.Offset);
            foreach (var (texture, mesh) in meshes)
            {
                if (texture.Bind(cmd, layout))
                    mesh.Draw(cmd);
            }
        }
    }

    /// Draws them into the sun's shadows, those that could shade the cascade (with its casters' pipeline bound; push each tile's offset).
    public void DrawCasters(CommandBuffer cmd, Tile origin, double cx, double cy, double cz, Func<float3, float, bool> inCascade, Action<float3> push)
    {
        foreach (var (tile, (meshes, _, radius)) in _tiles)
        {
            if (meshes.Count == 0 || Where(tile, radius, origin, cx, cy, cz, inCascade) is not { Drawn: true } at)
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
        _textures.Clear();
        _generation++;
        Version++;
    }

    public void Dispose() => Unload();
}

/// The route's buildings (RouteObject, Kind Structure), drawn, its props with them (its vehicles and the props with options as copies of
/// their parts: PlacedParts): each the model of its name (PlacedFiles;
/// textured, at the foot of it), read the first time it's wanted (none where there's no
/// such file, or it won't read: a stand-in's drawn by the editor as its footprint). Their painted textures are PlacedFiles.Textures; a model's
/// lamps are nodes in it (lamp_<kind>_1a and lamp_<kind>_1b: where it is, and a point the way it faces), those inside its room (room_a and
/// room_b, two corners of it) lighting nothing past its walls (Tools/Buildings/car_shop.py), or each inside its own (lamp_<kind>_1c and
/// lamp_<kind>_1d, two corners) where a building has several (Tools/Buildings/steel_center.py).
public sealed class BuildingMeshes : IDisposable
{
    /// How far from the camera they're drawn (metres).
    public const float DrawReach = 2500f;

    private readonly ConcurrentDictionary<string, Lazy<List<(ModelFile.Shape Shape, ModelFile.Look Look)>?>> _models = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, IReadOnlyList<BuildingTrack>> _tracks = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, IReadOnlyList<BuildingSurface>> _surfaces = new(StringComparer.OrdinalIgnoreCase);
    private readonly PlacedModels _placed;

    /// Each model's lamps, in its own axes, once it's been read.
    private readonly ConcurrentDictionary<string, List<BuildingLamp>> _lamps = new(StringComparer.OrdinalIgnoreCase);

    /// Each model's rooms, in its own axes, once it's been read.
    private readonly ConcurrentDictionary<string, List<IndoorRooms.Room>> _rooms = new(StringComparer.OrdinalIgnoreCase);

    /// A building's lamp: its kind, where it is, the way it faces, and the room it's in (its least and most x and z from the lamp, across
    /// and along the room: IndoorRooms.TurnOf). Its light
    /// gets out of there by the rooms' open ways alone (shadows.glsl's lampReachesOut).
    internal readonly record struct BuildingLamp(LampKind Kind, float3 Place, float3 Facing, float4? Room, float2 Turn);

    /// A kind of lamp: its colour (kelvin), its light a metre away, how far it reaches (metres), its beam (degrees off the way it points:
    /// where it starts to fade, where it ends, and where it ends on the wall's side), and whether it's left on day and night.
    internal sealed record LampKind(float Kelvin, float Power, float Range, float Inner, float Outer, float WallSide, bool Always = false);

    private static readonly Dictionary<string, LampKind> LampKinds = new()
    {
        ["highbay"] = new LampKind(4200f, 150f, 22f, 45f, 75f, 75f, Always: true),
        ["crane"] = new LampKind(4200f, 450f, 28f, 45f, 75f, 75f, Always: true),
        ["flood"] = new LampKind(4000f, 300f, 35f, 30f, 55f, 34f),
        ["wallpack"] = new LampKind(4000f, 45f, 15f, 35f, 65f, 31f),
        ["mast"] = new LampKind(2900f, 1800f, 70f, 37f, 62f, 50f),
    };

    /// The vehicles, and the props with options (none without the parts to draw them from).
    private readonly PlacedParts? _copies;

    public BuildingMeshes(PartModels? parts = null)
    {
        _placed = new PlacedModels("buildings", DrawReach, StillLooksOf, ownRoughness: true, painted: PlacedFiles.Textures);
        _copies = parts is null ? null : new PlacedParts(parts, DrawReach);
    }

    public int Version => HashCode.Combine(_placed.Version, _copies?.Version);

    /// The buildings built in the background taken in (PlacedModels.TakeIn), and the vehicles whose parts are in (PlacedParts.TakeIn).
    public void TakeIn()
    {
        _placed.TakeIn();
        _copies?.TakeIn();
    }

    /// What stands still of a building, to draw with its tile: all of it but a bridge's moving parts (MovingBridgeMeshes).
    private List<(ModelFile.Shape Shape, ModelFile.Look Look)>? StillLooksOf(string name)
    {
        if (LooksOf(name) is not { } whole || MovingModels.Of(name) is null)
            return LooksOf(name);
        return _still.GetOrAdd(name, _ => ModelFile.ReadLooks(PlacedFiles.Find(name)!, n => n.StartsWith(MovingModels.Prefix, StringComparison.Ordinal)));
    }

    private readonly ConcurrentDictionary<string, List<(ModelFile.Shape Shape, ModelFile.Look Look)>> _still = new(StringComparer.OrdinalIgnoreCase);

    /// A building's shapes and materials, or a kind's with its options (RouteObject.Whole: its parts', each where it goes, painted as they
    /// are), read the first time they're wanted, once (on the main thread or in the background).
    public List<(ModelFile.Shape Shape, ModelFile.Look Look)>? LooksOf(string name) =>
        _models.GetOrAdd(name, n => new Lazy<List<(ModelFile.Shape Shape, ModelFile.Look Look)>?>(() => ReadLooks(n))).Value;

    private List<(ModelFile.Shape Shape, ModelFile.Look Look)>? ReadLooks(string name)
    {
        if (ModelKinds.Of(name) is { } whole)
            return [.. whole.Parts.SelectMany(PartLooks)];
        List<(ModelFile.Shape, ModelFile.Look)>? looks = null;
        try
        {
            if (PlacedFiles.Find(name) is { } path)
            {
                looks = ModelFile.ReadLooks(path);
                _lamps[name] = ReadLamps(path);
                _rooms[name] = IndoorRooms.Read(path);
            }
        }
        catch (Exception e) when (e is IOException or InvalidDataException or System.Text.Json.JsonException or KeyNotFoundException or IndexOutOfRangeException)
        {
            Log.Warn($"Buildings: {name}: {e.Message}");
        }

        return looks;
    }

    /// The files kinds' parts are, each read once.
    private readonly ConcurrentDictionary<string, Lazy<List<(ModelFile.Shape Shape, ModelFile.Look Look)>>> _parts = new(StringComparer.OrdinalIgnoreCase);

    /// A part's shapes where it goes, its paints swapped; none where its file isn't there or won't read.
    private IEnumerable<(ModelFile.Shape Shape, ModelFile.Look Look)> PartLooks(ModelKinds.Part part)
    {
        var looks = _parts.GetOrAdd(part.Model, model => new(() =>
        {
            try
            {
                if (PlacedFiles.Find(model) is { } path)
                    return ModelFile.ReadLooks(path);
                Log.Warn($"Models to place: there's no part named {model}");
            }
            catch (Exception e) when (e is IOException or InvalidDataException or System.Text.Json.JsonException or KeyNotFoundException or IndexOutOfRangeException)
            {
                Log.Warn($"Models to place: {model}: {e.Message}");
            }

            return [];
        })).Value;
        return looks.Select(l => (part.At.Equals(default(float3)) ? l.Shape : l.Shape with { Positions = [.. l.Shape.Positions.Select(p => p + part.At)] },
            l.Look.Name.Split('|') is [var kind, var file] && part.Paints.TryGetValue(Path.GetFileNameWithoutExtension(file), out var paint)
                ? l.Look with { Name = $"{kind}|{paint}.png" } : l.Look));
    }

    /// A model's lamps, out of its file (in the background).
    internal static List<BuildingLamp> ReadLamps(string path)
    {
        var at = new Dictionary<string, float3>();
        ModelFile.ReadNodes(path, n => n.StartsWith("lamp_", StringComparison.Ordinal) || n.StartsWith("room_", StringComparison.Ordinal) || n == IndoorRooms.Turned, at);
        var turn = IndoorRooms.TurnOf(at);
        float4? Between(string one, string other) => at.TryGetValue(one, out var p) && at.TryGetValue(other, out var q) && (IndoorRooms.InRoom(p, turn), IndoorRooms.InRoom(q, turn)) is var (a, b)
            ? new float4(Math.Min(a.X, b.X), Math.Min(a.Z, b.Z), Math.Max(a.X, b.X), Math.Max(a.Z, b.Z))
            : null;
        var whole = Between("room_a", "room_b");
        var lamps = new List<BuildingLamp>();
        foreach (var (node, place) in at)
        {
            if (node.Split('_') is not ["lamp", var kind, [.., 'a']] || !LampKinds.TryGetValue(kind, out var known) || !at.TryGetValue(node[..^1] + "b", out var toward))
                continue;
            var way = toward - place;
            way *= 1f / MathF.Max(MathF.Sqrt(way.X * way.X + way.Y * way.Y + way.Z * way.Z), 1e-6f);
            var room = Between(node[..^1] + "c", node[..^1] + "d") ?? whole;
            var its = IndoorRooms.InRoom(place, turn);
            var inside = room is { } r && its.X > r.X && its.X < r.Z && its.Z > r.Y && its.Z < r.W;
            var from = new float4(its.X, its.Z, its.X, its.Z);
            lamps.Add(new BuildingLamp(known, place, way, inside ? room!.Value - from : null, turn));
        }

        return lamps;
    }

    /// The buildings' lamps, and those of the props with options, where they are in the world (its metres, from the terrain's origin tile, as
    /// the camera's).
    public IEnumerable<Lamp> Lamps(Tile origin)
    {
        static float Cosine(float degrees) => MathF.Cos(degrees * MathF.PI / 180f);
        var (ox, oz) = (origin.I * Tiles.Size, -origin.J * Tiles.Size);
        // (Only models read already, in the background.)
        var lit = _placed.Placed.Where(o => _lamps.TryGetValue(o.Model, out var its) && its.Count > 0)
            .Select(o => (Lamps: (IReadOnlyList<BuildingLamp>)_lamps[o.Model], o.X, (double)o.Y, o.Z, Way: TrackNetwork.WayOf(o.Heading)));
        foreach (var (lamps, x, y, z, way) in _copies is null ? lit : lit.Concat(_copies.Lit()))
        {
            var along = new float3((float)way.X, 0f, (float)way.Z);
            var across = new float3((float)way.Z, 0f, (float)-way.X);
            foreach (var (kind, place, facing, room, turn) in lamps)
            {
                var at = across * place.X + along * place.Z;
                var aim = across * facing.X + new float3(0f, facing.Y, 0f) + along * facing.Z;
                // (Its wall's side: level, the other way from the one it's tipped.)
                var back = new float2(-aim.X, -aim.Z);
                var tipped = MathF.Sqrt(back.X * back.X + back.Y * back.Y);
                back = tipped > 0.05f ? back / tipped : default;
                yield return new Lamp(x - ox + at.X, y + place.Y, z - oz + at.Z, aim, kind.Range, LocalLights.ColourOf(kind.Kelvin) * kind.Power,
                    Cosine(kind.Inner), Cosine(kind.Outer), Cosine(kind.WallSide), back, Always: kind.Always, Room: room ?? default,
                    Across: room is null ? default : IndoorRooms.AcrossOf(new float2(across.X, across.Z), turn));
            }
        }
    }

    /// The rooms nearest the camera (its place in the world's metres, from the terrain's origin tile), for the sun's shadows and the light in them.
    public void Rooms(Tile origin, double cx, double cy, double cz, ref IndoorRooms rooms, IndoorLight light, float lamps)
    {
        rooms.Clear();
        var (ox, oz) = (origin.I * Tiles.Size, -origin.J * Tiles.Size);
        foreach (var o in _placed.Placed)
        {
            var (x, z) = (o.X - ox - cx, o.Z - oz - cz);
            if (x * x + z * z > IndoorRooms.Reach * IndoorRooms.Reach || !_rooms.TryGetValue(o.Model, out var its) || its.Count == 0)
                continue;
            var way = TrackNetwork.WayOf(o.Heading);
            foreach (var room in its)
                rooms.Add(room, new float3((float)x, (float)(o.Y - cy), (float)z), new float2((float)way.Z, (float)-way.X));
        }

        rooms.Finish(light, lamps);
    }

    /// The tracks a building's made to stand over, in its own axes (nodes in its model for each, track_1a and track_1b, at its line's
    /// ends inside; track_1a_stop, say, too, where that end's closed: BuildingTrack), in order; none where it has none. One that bends has
    /// more between, track_1_1 on: the middle of each part and where it ends, in turn; one in concrete, track_1_concrete, or sunk in dirt,
    /// track_1_dirt: its ends are its rails' tops. Read the first time they're wanted, once.
    public IReadOnlyList<BuildingTrack> TracksOf(string name) => _tracks.GetOrAdd(name, ReadTracks);

    internal static IReadOnlyList<BuildingTrack> ReadTracks(string name)
    {
        var ends = new Dictionary<string, float3>();
        try
        {
            if (PlacedFiles.Find(name) is { } path)
                ModelFile.ReadNodes(path, n => n.StartsWith("track_", StringComparison.Ordinal), ends);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or System.Text.Json.JsonException or KeyNotFoundException or IndexOutOfRangeException)
        {
            Log.Warn($"Buildings: {name}: {e.Message}");
        }

        var tracks = new List<BuildingTrack>();
        for (var k = 1; ends.TryGetValue($"track_{k}a", out var a) && ends.TryGetValue($"track_{k}b", out var b); k++)
        {
            var (stopA, stopB) = (ends.ContainsKey($"track_{k}a_stop"), ends.ContainsKey($"track_{k}b_stop"));
            var dirt = ends.ContainsKey($"track_{k}_dirt");
            var paved = dirt || ends.ContainsKey($"track_{k}_concrete");
            if (ends.ContainsKey($"track_{k}_1"))
            {
                var on = new List<(double X, double Z)> { (a.X, a.Z) };
                for (var n = 1; ends.TryGetValue($"track_{k}_{n}", out var p); n++)
                    on.Add((p.X, p.Z));
                on.Add((b.X, b.Z));
                if (on.Count % 2 == 0)
                    throw new InvalidDataException($"{name}: track {k}'s places aren't middles and ends in turn");
                tracks.Add(new BuildingTrack(a.X, a.Z, b.Z, stopA, stopB)
                {
                    Shape = [.. Enumerable.Range(0, on.Count / 2).Select(n => PartOf(on[n * 2], on[n * 2 + 1], on[n * 2 + 2]))], RailTop = paved ? a.Y : null, Dirt = dirt,
                });
                continue;
            }

            tracks.Add((a.Z <= b.Z ? new BuildingTrack(a.X, a.Z, b.Z, stopA, stopB) : new BuildingTrack(a.X, b.Z, a.Z, stopB, stopA)) with { RailTop = paved ? a.Y : null, Dirt = dirt });
        }

        // (Its switches, each on the track that's its reverse route: track_3_switch_10_Left_Right, its size, its hand and its stand's side.)
        foreach (var part in ends.Keys.Select(n => n.Split('_')).Where(p => p.Length == 6 && p[2] == "switch"))
            if (int.Parse(part[1]) is var of && of >= 1 && of <= tracks.Count)
                tracks[of - 1] = tracks[of - 1] with { Switch = new BuildingSwitch(int.Parse(part[3]), Enum.Parse<Hand>(part[4]), Enum.Parse<Hand>(part[5])) };
        return BuildingTrack.Joined(tracks);

        // (Its middle as good as in line: straight.)
        static TrackPart PartOf((double X, double Z) from, (double X, double Z) mid, (double X, double Z) to)
        {
            var (dx, dz) = (to.X - from.X, to.Z - from.Z);
            var off = Math.Abs((mid.X - from.X) * dz - (mid.Z - from.Z) * dx) / Math.Max(Math.Sqrt(dx * dx + dz * dz), 1e-6);
            return off < 0.002 ? TrackPart.Straight(from, to) : TrackPart.Through(from, mid, to);
        }
    }

    /// The surfaces a building brings with it, in its own axes (nodes in its model for each, in order: surface_1_Concrete_1, _2... its
    /// corners round it), in order; none where it has none. Read the first time they're wanted, once.
    public IReadOnlyList<BuildingSurface> SurfacesOf(string name) => _surfaces.GetOrAdd(name, ReadSurfaces);

    private static IReadOnlyList<BuildingSurface> ReadSurfaces(string name)
    {
        var at = new Dictionary<string, float3>();
        try
        {
            if (PlacedFiles.Find(name) is { } path)
                ModelFile.ReadNodes(path, n => n.StartsWith("surface_", StringComparison.Ordinal), at);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or System.Text.Json.JsonException or KeyNotFoundException or IndexOutOfRangeException)
        {
            Log.Warn($"Buildings: {name}: {e.Message}");
        }

        return [.. at.Select(n => (Parts: n.Key.Split('_'), At: n.Value)).Where(n => n.Parts.Length == 4)
            .GroupBy(n => (Of: int.Parse(n.Parts[1]), Surface: n.Parts[2])).OrderBy(g => g.Key.Of)
            .Select(g => new BuildingSurface(g.Key.Surface, [.. g.OrderBy(n => int.Parse(n.Parts[3])).Select(n => ((double)n.At.X, (double)n.At.Y, (double)n.At.Z))]))
            .Where(s => s.Corners.Length >= 3)];
    }

    /// A building's footprint in its own axes (x across, z its front's way): its least and most x and z; null where it has no model.
    public (double MinX, double MinZ, double MaxX, double MaxZ)? FootprintOf(string name)
    {
        if (LooksOf(name) is not { Count: > 0 } looks)
            return null;
        var points = looks.SelectMany(l => l.Shape.Positions).ToList();
        return points.Count == 0 ? null : (points.Min(p => p.X), points.Min(p => p.Z), points.Max(p => p.X), points.Max(p => p.Z));
    }

    /// The squares of ground, `size` metres a side (counted east and south over the route's metres), a building placed stands over any of, by its
    /// model seen from above: not those it only reaches round (a yard, the corner of an L).
    public HashSet<(int X, int Z)> StandsOver(RouteObject building, double size)
    {
        var over = new HashSet<(int X, int Z)>();
        var along = TrackNetwork.WayOf(building.Heading);
        Span<(double X, double Z)> c = stackalloc (double, double)[3];
        foreach (var (shape, _) in LooksOf(building.Whole) ?? [])
            for (var i = 0; i + 2 < shape.Indices.Length; i += 3)
            {
                for (var k = 0; k < 3; k++)
                    c[k] = shape.Positions[shape.Indices[i + k]] is var p
                        ? ((building.X + along.Z * p.X + along.X * p.Z) / size, (building.Z - along.X * p.X + along.Z * p.Z) / size) : default;
                var (x0, x1) = ((int)Math.Floor(Math.Min(c[0].X, Math.Min(c[1].X, c[2].X))), (int)Math.Floor(Math.Max(c[0].X, Math.Max(c[1].X, c[2].X))));
                var (z0, z1) = ((int)Math.Floor(Math.Min(c[0].Z, Math.Min(c[1].Z, c[2].Z))), (int)Math.Floor(Math.Max(c[0].Z, Math.Max(c[1].Z, c[2].Z))));
                for (var z = z0; z <= z1; z++)
                    for (var x = x0; x <= x1; x++)
                        if (!over.Contains((x, z)) && Meets(c, x, z))
                            over.Add((x, z));
            }

        return over;

        // (Whether a triangle meets the square from (x, z), one a side: no side of the triangle has the square all beyond it.)
        static bool Meets(ReadOnlySpan<(double X, double Z)> c, int x, int z)
        {
            for (var k = 0; k < 3; k++)
            {
                var (a, b, other) = (c[k], c[(k + 1) % 3], c[(k + 2) % 3]);
                var (nx, nz) = (b.Z - a.Z, a.X - b.X);
                var (from, to) = (a.X * nx + a.Z * nz, other.X * nx + other.Z * nz);
                var (least, most) = (x * nx + z * nz + Math.Min(nx, 0.0) + Math.Min(nz, 0.0), x * nx + z * nz + Math.Max(nx, 0.0) + Math.Max(nz, 0.0));
                if (most < Math.Min(from, to) || least > Math.Max(from, to))
                    return false;
            }

            return true;
        }
    }

    /// How far along a ray (the route's metres, from a point a way; in the way's own lengths) it first meets a building's surface, or none.
    public double? Hit(RouteObject building, (double X, double Y, double Z) from, (double X, double Y, double Z) way) =>
        LooksOf(building.Whole) is { } looks ? Hit(looks.Select(l => l.Shape), building, from, way) : null;

    public static double? Hit(IEnumerable<ModelFile.Shape> shapes, RouteObject building, (double X, double Y, double Z) from, (double X, double Y, double Z) way)
    {
        // (Into the building's own axes: x across, z its front's way.)
        var along = TrackNetwork.WayOf(building.Heading);
        float3 Turned(double x, double y, double z) => new((float)(x * along.Z - z * along.X), (float)y, (float)(x * along.X + z * along.Z));
        var (o, d) = (Turned(from.X - building.X, from.Y - building.Y, from.Z - building.Z), Turned(way.X, way.Y, way.Z));
        var nearest = double.MaxValue;
        foreach (var shape in shapes)
            for (var i = 0; i + 2 < shape.Indices.Length; i += 3)
            {
                var a = shape.Positions[shape.Indices[i]];
                var (u, v) = (shape.Positions[shape.Indices[i + 1]] - a, shape.Positions[shape.Indices[i + 2]] - a);
                var p = float3.Cross(d, v);
                var across = float3.Dot(u, p);
                if (MathF.Abs(across) < 1e-9f)
                    continue;
                var s = o - a;
                var q = float3.Cross(s, u);
                var (b, c, t) = (float3.Dot(s, p) / across, float3.Dot(d, q) / across, float3.Dot(v, q) / across);
                if (b >= 0f && c >= 0f && b + c <= 1f && t > 0f && t < nearest)
                    nearest = t;
            }

        return nearest < double.MaxValue ? nearest : null;
    }

    /// The buildings to draw (the route's structures) in the tiles given, in place of those there before.
    public void Set(IEnumerable<RouteObject> objects, IReadOnlySet<Tile> only)
    {
        var structures = objects.Where(o => o.Kind == ObjectKind.Structure).ToLookup(o => ModelKinds.PartsOf(o) is not null);
        _placed.Set(structures[false], only);
        _copies?.Set(structures[true], only);
    }

    public void Draw(CommandBuffer cmd, VkPipelineLayout layout, Tile origin, double cx, double cy, double cz, ViewCone view, Action<float3> push) =>
        _placed.Draw(cmd, layout, origin, cx, cy, cz, view, push);

    public void DrawCasters(CommandBuffer cmd, Tile origin, double cx, double cy, double cz, Func<float3, float, bool> inCascade, Action<float3> push) =>
        _placed.DrawCasters(cmd, origin, cx, cy, cz, inCascade, push);

    /// Draws the vehicles and the props with options (PlacedParts.Draw), and into the sun's shadows.
    public void DrawCopies(CommandBuffer cmd, VkPipelineLayout layout, Tile origin, double cx, double cy, double cz, ViewCone view, Action<float3> push) =>
        _copies?.Draw(cmd, layout, origin, cx, cy, cz, view, push);

    public void DrawCopyCasters(CommandBuffer cmd, Tile origin, double cx, double cy, double cz, Func<float3, float, bool> inCascade, Action<float3> push) =>
        _copies?.DrawCasters(cmd, origin, cx, cy, cz, inCascade, push);

    public void Dispose()
    {
        _placed.Dispose();
        _copies?.Dispose();
    }
}
