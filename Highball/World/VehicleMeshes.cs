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
public sealed record VehiclePose(string Model, string[] Hide, string? Trucks, string Coupler, PartPose Body, PartPose FrontTruck, PartPose RearTruck,
    double FrontSpin, double RearSpin, PartPose FrontCoupler, PartPose RearCoupler, double Sag);

/// The rail vehicles drawn: each vehicle's parts (its body, its two trucks, a shared truck's frame and axles, its couplers), each a mesh
/// for each of its textures about its own origin, put and turned where it is this frame (vehicle.vert) with the models' material
/// (model.frag), and into the sun's shadows with what moves. A model's read the first time it's wanted, in the background (its files
/// read and its textures decoded), its meshes and textures made once it's in; till then it's not drawn.
public sealed class VehicleMeshes : IDisposable
{
    /// How far from the camera they're drawn (metres).
    private const float DrawReach = 3000f;

    /// A model read: each part's meshes, by name, where each part's origin is in the whole model, and how tall its springs stand (a
    /// shared truck's: over their node, at their foot).
    private sealed class Kit
    {
        public readonly Dictionary<string, List<(TextureBinding Texture, Mesh Mesh)>> Parts = [];
        public Dictionary<string, float3> Origins = [];
        public float SpringHeight;
    }

    /// A model's files read and its textures decoded, as they come back from the background.
    private sealed record Read(Dictionary<string, List<(ModelFile.Shape Shape, ModelTextures.Pixels Pixels)>> Parts, Dictionary<string, float3> Origins);

    private readonly Dictionary<string, Kit?> _kits = [];
    private readonly Dictionary<string, Task<Read?>> _reading = [];
    private readonly List<Texture2D> _images = [];
    private readonly List<TextureBinding> _bindings = [];
    private List<VehiclePose> _poses = [];

    private static readonly string[] BodyParts = ["Body", "Truck_Front", "Truck_Rear"], TruckParts = ["Frame", "Bolster", "Springs", "Axle_0", "Axle_1"],
        Axles = ["Axle_0", "Axle_1"];

    /// The vehicles to draw this frame.
    public void Set(List<VehiclePose> poses) => _poses = poses;

    /// The models read in the background made ready to draw (once a frame, before they're drawn).
    public void Update()
    {
        foreach (var (key, task) in _reading.Where(r => r.Value.IsCompleted).ToList())
        {
            _reading.Remove(key);
            _kits[key] = task.IsCompletedSuccessfully && task.Result is { } read ? Make(read, key) : null;
        }
    }

    /// A model's kit by its key (its file, and the materials left out), asked for the first time it's wanted.
    private Kit? KitOf(string path, string[] names, string[] hide, bool whole = false)
    {
        var key = path + "|" + string.Join(',', hide);
        if (_kits.TryGetValue(key, out var kit))
            return kit;
        if (!_reading.ContainsKey(key))
            _reading[key] = Task.Run(() => ReadModel(path, names, hide, whole));
        return null;
    }

    private static Read? ReadModel(string path, string[] names, string[] hide, bool whole)
    {
        try
        {
            var origins = new Dictionary<string, float3>();
            var groups = whole ? new Dictionary<string, List<(ModelFile.Shape Shape, ModelFile.Look Look)>> { ["Whole"] = ModelFile.ReadLooks(path) } : ModelFile.ReadNodes(path, names, origins);
            var name = Path.GetFileNameWithoutExtension(path);
            var parts = groups.ToDictionary(g => g.Key, g => g.Value.Where(l => !hide.Contains(l.Look.Name) && l.Shape.Indices.Length > 0)
                .Select(l => (l.Shape, ModelTextures.Decode(l.Look, name))).ToList());
            return new Read(parts, origins);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or System.Text.Json.JsonException or KeyNotFoundException or IndexOutOfRangeException)
        {
            Log.Warn($"Vehicles: {path}: {e.Message}");
            return null;
        }
    }

    private Kit Make(Read read, string key)
    {
        var kit = new Kit
        {
            Origins = read.Origins,
            SpringHeight = read.Parts.TryGetValue("Springs", out var springs) ? springs.SelectMany(l => l.Shape.Positions).Select(p => p.Y).DefaultIfEmpty().Max() : 0f,
        };
        var name = Path.GetFileNameWithoutExtension(key.Split('|')[0]);
        foreach (var (part, looks) in read.Parts)
        {
            var meshes = new List<(TextureBinding, Mesh)>();
            foreach (var (shape, pixels) in looks)
            {
                var vertices = new TrackVertex[shape.Positions.Length];
                for (var k = 0; k < vertices.Length; k++)
                    vertices[k] = new TrackVertex(shape.Positions[k], shape.Normals[k], shape.Uvs[k], default);
                var image = ModelTextures.Make(pixels, name);
                var binding = new TextureBinding(image);
                _images.Add(image);
                _bindings.Add(binding);
                meshes.Add((binding, Mesh.Create<TrackVertex>(vertices, TrackVertex.Layout, shape.Indices, later: true)));
            }

            kit.Parts[part] = meshes;
        }

        return kit;
    }

    /// Each part of each vehicle that's drawn (near enough, and as sees says), with where its origin is from the camera (and, its w,
    /// how much of its height it keeps) and its turn.
    private IEnumerable<(List<(TextureBinding Texture, Mesh Mesh)> Meshes, float4 Offset, Quaternion Turn)> Placed(Tile origin, double cx, double cy, double cz,
        Func<float3, float, bool> sees)
    {
        float3 Offset((double X, double Y, double Z) at) =>
            new((float)(at.X - origin.I * Tiles.Size - cx), (float)(at.Y - cy), (float)(at.Z + origin.J * Tiles.Size - cz));
        static float4 Whole(float3 at) => new(at, 1f);

        foreach (var pose in _poses)
        {
            var centre = Offset(pose.Body.At);
            if (MathF.Sqrt(centre.X * centre.X + centre.Z * centre.Z) > DrawReach || !sees(centre + new float3(0f, 2f, 0f), 18f))
                continue;
            if (KitOf(pose.Model, BodyParts, pose.Hide) is { } body)
            {
                if (body.Parts.TryGetValue("Body", out var meshes))
                    yield return (meshes, Whole(centre), pose.Body.Turn);
                if (pose.Trucks is null)
                {
                    if (body.Parts.TryGetValue("Truck_Front", out var front))
                        yield return (front, Whole(Offset(pose.FrontTruck.At)), pose.FrontTruck.Turn);
                    if (body.Parts.TryGetValue("Truck_Rear", out var rear))
                        yield return (rear, Whole(Offset(pose.RearTruck.At)), pose.RearTruck.Turn);
                }
            }

            if (pose.Trucks is { } trucks && KitOf(trucks, TruckParts, []) is { } truck)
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
                        yield return (frame, Whole(On("Frame")), at.Turn);
                    if (truck.Parts.TryGetValue("Bolster", out var bolster))
                        yield return (bolster, Whole(On("Bolster", sag)), at.Turn);
                    if (truck.Parts.TryGetValue("Springs", out var springs) && truck.SpringHeight > 0f)
                        yield return (springs, new float4(On("Springs"), Math.Max(1f - sag / truck.SpringHeight, 0.2f)), at.Turn);
                    var turning = at.Turn * Quaternion.CreateFromAxisAngle(Vector3.UnitX, (float)spin);
                    foreach (var axle in Axles)
                        if (truck.Parts.TryGetValue(axle, out var wheels))
                            yield return (wheels, Whole(On(axle)), turning);
                }

            if (KitOf(pose.Coupler, [], [], whole: true) is { } coupler && coupler.Parts.TryGetValue("Whole", out var heads))
            {
                yield return (heads, Whole(Offset(pose.FrontCoupler.At)), pose.FrontCoupler.Turn);
                yield return (heads, Whole(Offset(pose.RearCoupler.At)), pose.RearCoupler.Turn);
            }
        }
    }

    /// Draws them, with vehicle.vert's pipeline bound (its layout's set 0 each texture; push each part's offset and turn).
    public void Draw(CommandBuffer cmd, VkPipelineLayout layout, Tile origin, double cx, double cy, double cz, ViewCone view, Action<float4, Quaternion> push)
    {
        foreach (var (meshes, offset, turn) in Placed(origin, cx, cy, cz, view.Sees))
        {
            push(offset, turn);
            foreach (var (texture, mesh) in meshes)
            {
                texture.Bind(cmd, layout);
                mesh.Draw(cmd);
            }
        }
    }

    /// Draws them into the sun's shadows, those that could shade the cascade (with their casters' pipeline bound).
    public void DrawCasters(CommandBuffer cmd, Tile origin, double cx, double cy, double cz, Func<float3, float, bool> inCascade, Action<float4, Quaternion> push)
    {
        foreach (var (meshes, offset, turn) in Placed(origin, cx, cy, cz, inCascade))
        {
            push(offset, turn);
            foreach (var (_, mesh) in meshes)
                mesh.Draw(cmd);
        }
    }

    public void Dispose()
    {
        foreach (var kit in _kits.Values.OfType<Kit>())
            foreach (var (_, mesh) in kit.Parts.Values.SelectMany(m => m))
                mesh.Dispose();
        foreach (var binding in _bindings)
            binding.Dispose();
        foreach (var image in _images)
            image.Dispose();
        _kits.Clear();
    }
}
