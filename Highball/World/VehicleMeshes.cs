using System.Numerics;
using Brutal.VulkanApi;
using RailWerkz.Core.Logging;
using RailWerkz.Vulkan;

namespace Highball.World;

/// Where a part of a vehicle is this frame (the route's metres: x east, y up, z south) and how it's turned (its model's +z its front,
/// +y up).
public readonly record struct PartPose((double X, double Y, double Z) At, Quaternion Turn);

/// A vehicle as it's to be drawn this frame: its model (a .glb: its Body, and its own Truck_Front and Truck_Rear where Trucks is none),
/// its materials left out, the shared freight trucks' model it rides on (if it does), where its body, trucks and couplers are, how far
/// each truck's axles have turned (radians), and how much further its weight presses a shared truck's springs than as modelled (metres:
/// its bolster and its springs' tops ride down by it; its body's put down by it already).
/// Key: which vehicle it is, the same from frame to frame (where its parts were last frame are kept by it, for temporal anti-aliasing).
public sealed record VehiclePose(long Key, string Model, string[] Hide, string? Trucks, string Coupler, PartPose Body, PartPose FrontTruck, PartPose RearTruck,
    double FrontSpin, double RearSpin, PartPose FrontCoupler, PartPose RearCoupler, double Sag, VehicleLights Lights = default);

/// What's pushed for a vehicle part as it's drawn: where its origin is from the camera (w how much of its height it keeps), its turn,
/// its lenses' glow (VehicleMeshes.Glow), and where its origin was last frame from where it is now and how it was turned then (for
/// temporal anti-aliasing: MotionVectors).
public readonly record struct PartPush(float4 Offset, Quaternion Turn, float2 Glow, float3 Moved, Quaternion Before);

/// How a vehicle's lamps are lit (its model's own ends: 0 off to 1 bright): its headlight at its front and at its rear, and its ditch
/// lights (at its front).
public readonly record struct VehicleLights(float Front, float Rear, bool Ditch)
{
    public bool Any => Front > 0f || Rear > 0f || Ditch;
}

/// The rail vehicles drawn: each vehicle's parts (its body, its two trucks, a shared truck's frame and axles, its couplers), each a mesh
/// for each of its materials about its own origin, put and turned where it is this frame (vehicle.vert), lit with its material's maps
/// (vehicle.frag: colour, normal, occlusion, roughness and metalness), and into the sun's shadows with what moves; its glass drawn after
/// everything else, seen through (vehicle_glass.frag; it casts no shadow). A material's maps are its texture set's (Textures/<its
/// colour image's name>/<size>/, beside its model's LOD0: Tools/Vehicles/texture_sets.py), at the Vehicle textures size (or the
/// biggest it has under it); with none, its model's own colour, and its roughness and metalness as its material says, flat. A model's
/// read the first time it's wanted, in the background (its files read and its maps decoded), its meshes and textures made once it's in;
/// till then it's not drawn. All read again at another size when the setting's changed.
public sealed class VehicleMeshes : IDisposable
{
    /// How far from the camera they're drawn (metres).
    private const float DrawReach = 3000f;

    /// A part's mesh for one of its materials, the material's maps, and whether it's glass, or a lamp's lens (it glows as its lamp's lit).
    private readonly record struct Piece(TextureBinding Maps, Mesh Mesh, bool Glass, bool Lens);

    /// What one of a model's lamps is: a headlight, or a ditch light.
    private enum LampKind { Headlight, Ditch }

    /// A model read: each part's pieces, by name, where each part's origin is in the whole model, how tall its springs stand (a shared
    /// truck's: over their node, at their foot), and its lamps (its nodes named for them: where each is, and whether it's at its front).
    private sealed class Kit
    {
        public readonly Dictionary<string, List<Piece>> Parts = [];
        public Dictionary<string, float3> Origins = [];
        public float SpringHeight;
        public List<(LampKind Kind, float3 At)> Lamps = [];
    }

    /// A material's maps decoded: its colour (its alpha its holes, or a glass's opacity), its normal map, and its occlusion, roughness and
    /// metalness; whether it's glass, and whether it's a lamp's lens (a material named for its light).
    private sealed record Maps(ModelTextures.Pixels Albedo, ModelTextures.Pixels Normal, ModelTextures.Pixels AoRoughMetal, bool Glass, bool Lens);

    /// A loco's lamps (Lamps): a headlight's light a metre off (as the sun's is measured: some 200,000 candela, a sealed beam's), its
    /// colour, how far it's drawn, and its beam (where it starts to fade and where it ends, degrees off its axis); a ditch light's; how much
    /// of it Dim leaves; and how far ahead of its node a lamp's light starts, and how far down its beam's tipped (a headlight's, a ditch
    /// light's, which is turned out a little to its side too).
    private const float HeadlightPower = 12000f, HeadlightKelvin = 4300f, HeadlightRange = 450f, HeadlightInner = 3f, HeadlightOuter = 10f;
    private const float DitchPower = 4000f, DitchRange = 160f, DitchInner = 6f, DitchOuter = 18f, DitchOut = 0.12f;
    public const float Dim = 0.22f;
    private const float LampAhead = 0.15f, HeadlightDown = 0.035f, DitchDown = 0.06f;

    /// A model's files read and its maps decoded, as they come back from the background.
    private sealed record Read(Dictionary<string, List<(ModelFile.Shape Shape, Maps Maps)>> Parts, Dictionary<string, float3> Origins);

    private readonly Dictionary<string, Kit?> _kits = [];
    private readonly Dictionary<string, Task<Read?>> _reading = [];
    private readonly List<Texture2D> _images = [];
    private readonly List<TextureBinding> _bindings = [];
    private List<VehiclePose> _poses = [];

    /// Where each vehicle's parts were drawn last frame and this (the world's metres, as the camera's; their turns), by the vehicle's key
    /// and the part's place among its parts.
    private Dictionary<(long Vehicle, int Part), ((double X, double Y, double Z) At, Quaternion Turn)> _before = [], _now = [];

    /// The size the maps are read at (the Vehicle textures setting's, when they were).
    private int _size = RailWerkz.Core.Settings.Settings.Current.VehicleTextures;

    private static readonly string[] BodyParts = ["Body", "Truck_Front", "Truck_Rear"], TruckParts = ["Frame", "Bolster", "Springs", "Axle_0", "Axle_1"],
        Axles = ["Axle_0", "Axle_1"];

    /// What of a vehicle's model is read: its body and trucks, and its lamps' nodes (any whose name says Headlight or DitchLight).
    private static bool BodyOrLamp(string name) => BodyParts.Contains(name) || LampOf(name) is not null;

    private static LampKind? LampOf(string node) =>
        node.Contains("DitchLight", StringComparison.OrdinalIgnoreCase) ? LampKind.Ditch
        : node.Contains("Headlight", StringComparison.OrdinalIgnoreCase) ? LampKind.Headlight : null;

    /// The vehicles to draw this frame.
    public void Set(List<VehiclePose> poses) => _poses = poses;

    /// The models read in the background made ready to draw (once a frame, before they're drawn): those read at another size than the
    /// setting's now let go, and all read again at it.
    public void Update()
    {
        (_before, _now) = (_now, _before);
        _now.Clear();
        if (RailWerkz.Core.Settings.Settings.Current.VehicleTextures is var size && size != _size)
        {
            Unload();
            _size = size;
        }

        foreach (var (key, task) in _reading.Where(r => r.Value.IsCompleted).ToList())
        {
            _reading.Remove(key);
            if (key.EndsWith(SizeKey, StringComparison.Ordinal))
                _kits[key] = task.IsCompletedSuccessfully && task.Result is { } read ? Make(read, key) : null;
        }
    }

    private string SizeKey => "|" + _size.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// A model's kit by its key (its file, the materials left out, and the size its maps are read at), asked for the first time it's
    /// wanted.
    private Kit? KitOf(string path, Func<string, bool> names, string[] hide, bool whole = false)
    {
        var key = path + "|" + string.Join(',', hide) + SizeKey;
        if (_kits.TryGetValue(key, out var kit))
            return kit;
        var size = _size;
        if (!_reading.ContainsKey(key))
            _reading[key] = Task.Run(() => ReadModel(path, names, hide, whole, size));
        return null;
    }

    private static Read? ReadModel(string path, Func<string, bool> names, string[] hide, bool whole, int size)
    {
        try
        {
            var origins = new Dictionary<string, float3>();
            var groups = whole ? new Dictionary<string, List<(ModelFile.Shape Shape, ModelFile.Look Look)>> { ["Whole"] = ModelFile.ReadLooks(path) } : ModelFile.ReadNodes(path, names, origins);
            var parts = groups.ToDictionary(g => g.Key, g => g.Value.Where(l => !hide.Contains(l.Look.Name) && l.Shape.Indices.Length > 0)
                .Select(l => (l.Shape, MapsOf(path, l.Look, size))).ToList());
            return new Read(parts, origins);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or System.Text.Json.JsonException or KeyNotFoundException or IndexOutOfRangeException)
        {
            Log.Warn($"Vehicles: {path}: {e.Message}");
            return null;
        }
    }

    /// A material's maps: its texture set's (Textures/<its colour image's name, less _Colour>/<size>/, beside the model's folder), at the
    /// size given or the biggest it has under it (else its smallest), its Opacity map its colour's alpha; with none, its model's own
    /// colour, a flat normal map, and its roughness and metalness as its material says. A glass's colour's alpha its material's.
    private static Maps MapsOf(string model, ModelFile.Look look, int size)
    {
        var name = look.ImageName is { } image && image.EndsWith("_Colour", StringComparison.Ordinal) ? image[..^"_Colour".Length] : look.ImageName;
        var set = name is null ? null : Path.GetFullPath(Path.Combine(Path.GetDirectoryName(model)!, "..", "Textures", name));
        var sizes = set is not null && Directory.Exists(set)
            ? GroundTextures.Sizes.Where(s => File.Exists(Path.Combine(set, GroundTextures.SizeName(s), $"{name}_Albedo.png"))).ToList()
            : [];
        Maps maps;
        if (sizes.Count > 0)
        {
            var folder = Path.Combine(set!, GroundTextures.SizeName(sizes.Where(s => s <= size).DefaultIfEmpty(sizes.Min()).Max()));
            var albedo = ModelTextures.Decode(Path.Combine(folder, $"{name}_Albedo.png"));
            var opacity = Path.Combine(folder, $"{name}_Opacity.png");
            if (File.Exists(opacity) && ModelTextures.Decode(opacity) is { } holes && holes.Width == albedo.Width && holes.Height == albedo.Height)
                for (var k = 0; k < albedo.Rgba.Length; k += 4)
                    albedo.Rgba[k + 3] = holes.Rgba[k];
            maps = new Maps(albedo, ModelTextures.Decode(Path.Combine(folder, $"{name}_Normal.png")),
                ModelTextures.Decode(Path.Combine(folder, $"{name}_AoRoughMetal.png")), look.Blend, IsLens(look));
        }
        else
            maps = new Maps(ModelTextures.Decode(look, Path.GetFileNameWithoutExtension(model)), ModelTextures.Solid(0.5f, 0.5f, 1f),
                ModelTextures.Solid(1f, look.Roughness, look.Metallic), look.Blend, IsLens(look));

        if (look.Blend)
            for (var k = 3; k < maps.Albedo.Rgba.Length; k += 4)
                maps.Albedo.Rgba[k] = (byte)Math.Clamp((int)MathF.Round(maps.Albedo.Rgba[k] * look.Colour.W), 0, 255);
        return maps;
    }

    /// Whether a material's a lamp's lens or reflector: its name ends with Light (the AC4400CW's Light and M-Light), its glass apart.
    private static bool IsLens(ModelFile.Look look) => !look.Blend && look.Name.EndsWith("Light", StringComparison.OrdinalIgnoreCase);

    private Kit Make(Read read, string key)
    {
        var kit = new Kit
        {
            Origins = read.Origins,
            SpringHeight = read.Parts.TryGetValue("Springs", out var springs) ? springs.SelectMany(l => l.Shape.Positions).Select(p => p.Y).DefaultIfEmpty().Max() : 0f,
            Lamps = [.. read.Origins.Where(o => LampOf(o.Key) is not null).Select(o => (LampOf(o.Key)!.Value, o.Value))],
        };
        var name = Path.GetFileNameWithoutExtension(key.Split('|')[0]);
        foreach (var (part, looks) in read.Parts)
        {
            var pieces = new List<Piece>();
            foreach (var (shape, maps) in looks)
            {
                var vertices = new TrackVertex[shape.Positions.Length];
                for (var k = 0; k < vertices.Length; k++)
                    vertices[k] = new TrackVertex(shape.Positions[k], shape.Normals[k], shape.Uvs[k], default);
                Texture2D[] images = [ModelTextures.Make(maps.Albedo, name), ModelTextures.Make(maps.Normal, name, colour: false),
                    ModelTextures.Make(maps.AoRoughMetal, name, colour: false)];
                var binding = new TextureBinding(images);
                _images.AddRange(images);
                _bindings.Add(binding);
                pieces.Add(new Piece(binding, Mesh.Create<TrackVertex>(vertices, TrackVertex.Layout, shape.Indices, later: true), maps.Glass, maps.Lens));
            }

            kit.Parts[part] = pieces;
        }

        return kit;
    }

    /// Each part of each vehicle that's drawn (near enough, and as sees says), with where its origin is from the camera (and, its w,
    /// how much of its height it keeps) and its turn.
    private IEnumerable<(List<Piece> Pieces, float4 Offset, Quaternion Turn, VehicleLights Lights, (long, int) Key)> Placed(Tile origin, double cx, double cy, double cz,
        Func<float3, float, bool> sees)
    {
        float3 Offset((double X, double Y, double Z) at) =>
            new((float)(at.X - origin.I * Tiles.Size - cx), (float)(at.Y - cy), (float)(at.Z + origin.J * Tiles.Size - cz));
        static float4 Whole(float3 at) => new(at, 1f);

        foreach (var pose in _poses)
        {
            var part = 0;
            var centre = Offset(pose.Body.At);
            if (MathF.Sqrt(centre.X * centre.X + centre.Z * centre.Z) > DrawReach || !sees(centre + new float3(0f, 2f, 0f), 18f))
                continue;
            if (KitOf(pose.Model, BodyOrLamp, pose.Hide) is { } body)
            {
                if (body.Parts.TryGetValue("Body", out var meshes))
                    yield return (meshes, Whole(centre), pose.Body.Turn, pose.Lights, (pose.Key, part++));
                if (pose.Trucks is null)
                {
                    if (body.Parts.TryGetValue("Truck_Front", out var front))
                        yield return (front, Whole(Offset(pose.FrontTruck.At)), pose.FrontTruck.Turn, default, (pose.Key, part++));
                    if (body.Parts.TryGetValue("Truck_Rear", out var rear))
                        yield return (rear, Whole(Offset(pose.RearTruck.At)), pose.RearTruck.Turn, default, (pose.Key, part++));
                }
            }

            if (pose.Trucks is { } trucks && KitOf(trucks, TruckParts.Contains, []) is { } truck)
                foreach (var (at, spin) in new[] { (pose.FrontTruck, pose.FrontSpin), (pose.RearTruck, pose.RearSpin) })
                {
                    // (Each part at its node's place on the truck (the truck's origin is on the railhead under its centre pin; its parts'
                    // are up at its axles' height), so far down in the truck's own up: its frame turned with it; its bolster pressed down
                    // by the car's weight and its springs squashed under it, from their feet; each axle turned as far as it's rolled.)
                    var place = Offset(at.At);
                    float3 On(string part, float down = 0f)
                    {
                        var o = truck.Origins.GetValueOrDefault(part);
                        var p = Vector3.Transform(new Vector3(o.X, o.Y - down, o.Z), at.Turn);
                        return place + new float3(p.X, p.Y, p.Z);
                    }

                    var sag = (float)pose.Sag;
                    if (truck.Parts.TryGetValue("Frame", out var frame))
                        yield return (frame, Whole(On("Frame")), at.Turn, default, (pose.Key, part++));
                    if (truck.Parts.TryGetValue("Bolster", out var bolster))
                        yield return (bolster, Whole(On("Bolster", sag)), at.Turn, default, (pose.Key, part++));
                    if (truck.Parts.TryGetValue("Springs", out var springs) && truck.SpringHeight > 0f)
                        yield return (springs, new float4(On("Springs"), Math.Max(1f - sag / truck.SpringHeight, 0.2f)), at.Turn, default, (pose.Key, part++));
                    var turning = at.Turn * Quaternion.CreateFromAxisAngle(Vector3.UnitX, (float)spin);
                    foreach (var axle in Axles)
                        if (truck.Parts.TryGetValue(axle, out var wheels))
                            yield return (wheels, Whole(On(axle)), turning, default, (pose.Key, part++));
                }

            if (KitOf(pose.Coupler, _ => false, [], whole: true) is { } coupler && coupler.Parts.TryGetValue("Whole", out var heads))
            {
                yield return (heads, Whole(Offset(pose.FrontCoupler.At)), pose.FrontCoupler.Turn, default, (pose.Key, part++));
                yield return (heads, Whole(Offset(pose.RearCoupler.At)), pose.RearCoupler.Turn, default, (pose.Key, part++));
            }
        }
    }

    /// Draws them but their glass, with vehicle.frag's pipeline bound (its layout's set 0 each material's maps; push each part's PartPush:
    /// where it is, its lenses' glow, and how it's moved since last frame, kept as it's drawn); or (glass) only their glass, with
    /// vehicle_glass.frag's.
    public void Draw(CommandBuffer cmd, VkPipelineLayout layout, Tile origin, double cx, double cy, double cz, ViewCone view, Action<PartPush> push,
        bool glass = false)
    {
        foreach (var (pieces, offset, turn, lights, key) in Placed(origin, cx, cy, cz, view.Sees))
        {
            if (!pieces.Exists(p => p.Glass == glass))
                continue;
            var at = (cx + offset.X, cy + offset.Y, cz + offset.Z);
            var (was, before) = _before.TryGetValue(key, out var then) ? then : (at, turn);
            if (!glass)
                _now[key] = (at, turn);
            var moved = new float3((float)(was.Item1 - at.Item1), (float)(was.Item2 - at.Item2), (float)(was.Item3 - at.Item3));
            var lit = Glow(lights);
            var pushed = (float2?)null;
            foreach (var piece in pieces)
                if (piece.Glass == glass)
                {
                    var glow = piece.Lens ? lit : default;
                    if (pushed != glow)
                    {
                        push(new PartPush(offset, turn, glow, moved, before));
                        pushed = glow;
                    }

                    piece.Maps.Bind(cmd, layout);
                    piece.Mesh.Draw(cmd);
                }
        }
    }

    /// How a vehicle's lenses glow, as vehicle.frag takes it: its front headlight's, and its rear's plus 2 where its ditch lights are lit.
    private static float2 Glow(VehicleLights lights) => new(lights.Front, lights.Rear + (lights.Ditch ? 2f : 0f));

    /// Every lit lamp of the vehicles drawn (the world's metres, from the terrain's origin tile, as the camera's): each a little ahead of
    /// its node, its beam along its end's way, tipped down (a ditch light's turned out a little to its side too), lit on its own switch.
    public IEnumerable<Lamp> Lamps(Tile origin)
    {
        var (ox, oz) = (origin.I * Tiles.Size, -origin.J * Tiles.Size);
        static float Cosine(float degrees) => MathF.Cos(degrees * MathF.PI / 180f);
        foreach (var pose in _poses)
        {
            if (!pose.Lights.Any || !_kits.TryGetValue(pose.Model + "|" + string.Join(',', pose.Hide) + SizeKey, out var kit) || kit is null)
                continue;
            foreach (var (kind, at) in kit.Lamps)
            {
                var front = at.Z > 0f;
                var level = kind == LampKind.Ditch ? (front && pose.Lights.Ditch ? 1f : 0f) : front ? pose.Lights.Front : pose.Lights.Rear;
                if (level <= 0f)
                    continue;
                var way = front ? 1f : -1f;
                var aim = kind == LampKind.Ditch
                    ? new Vector3(MathF.Sign(at.X) * DitchOut, -DitchDown, way)
                    : new Vector3(0f, -HeadlightDown, way);
                var facing = Vector3.Normalize(Vector3.Transform(aim, pose.Body.Turn));
                var place = Vector3.Transform(new Vector3(at.X, at.Y, at.Z + LampAhead * way), pose.Body.Turn);
                var (power, range, inner, outer) = kind == LampKind.Ditch
                    ? (DitchPower, DitchRange, DitchInner, DitchOuter)
                    : (HeadlightPower, HeadlightRange, HeadlightInner, HeadlightOuter);
                yield return new Lamp(pose.Body.At.X - ox + place.X, pose.Body.At.Y + place.Y, pose.Body.At.Z - oz + place.Z, new float3(facing.X, facing.Y, facing.Z),
                    range, LocalLights.ColourOf(HeadlightKelvin) * (power * level), Cosine(inner), Cosine(outer), Cosine(outer), default, Own: true);
            }
        }
    }

    /// Whether any's near enough to draw, and where test says (a shadow's cascade: SunShadows.VehiclesIn).
    public bool AnyIn(Tile origin, double cx, double cy, double cz, Func<float3, float, bool> test) => _poses.Any(pose =>
    {
        var centre = new float3((float)(pose.Body.At.X - origin.I * Tiles.Size - cx), (float)(pose.Body.At.Y - cy), (float)(pose.Body.At.Z + origin.J * Tiles.Size - cz));
        return MathF.Sqrt(centre.X * centre.X + centre.Z * centre.Z) <= DrawReach && test(centre + new float3(0f, 2f, 0f), 18f);
    });

    /// Draws them (but their glass) into the sun's shadows, those that could shade the cascade (with their casters' pipeline bound).
    public void DrawCasters(CommandBuffer cmd, Tile origin, double cx, double cy, double cz, Func<float3, float, bool> inCascade, Action<float4, Quaternion> push)
    {
        foreach (var (pieces, offset, turn, _, _) in Placed(origin, cx, cy, cz, inCascade))
        {
            push(offset, turn);
            foreach (var piece in pieces)
                if (!piece.Glass)
                    piece.Mesh.Draw(cmd);
        }
    }

    /// Every kit let go (and what's being read with them).
    private void Unload()
    {
        foreach (var kit in _kits.Values.OfType<Kit>())
            foreach (var piece in kit.Parts.Values.SelectMany(p => p))
                piece.Mesh.Dispose();
        foreach (var binding in _bindings)
            binding.Dispose();
        foreach (var image in _images)
            image.Dispose();
        _kits.Clear();
        _bindings.Clear();
        _images.Clear();
    }

    public void Dispose() => Unload();
}
