using System.Numerics;
using Brutal.VulkanApi;
using RailWerkz.Vulkan;

namespace Highball.World;

/// The moving parts of the drawbridges and turntables placed (MovingModels; what stands still of them is drawn with the buildings:
/// BuildingMeshes): each model's loaded once, shared by all placed of it, and drawn where each one's bridge is now (Poses: how far open,
/// or how far turned), so nothing's built again as one moves. Into the sun's shadows as the rail vehicles' parts are (their pipeline
/// turns them). The track they carry, what stands still of one too, is the route's own (BridgeTrack), drawn the same way.
public sealed class MovingBridgeMeshes : IDisposable
{
    /// A model's part: its meshes, each with its texture, and how far they reach from where it's hung (metres).
    private sealed record Part(MovingPart Moves, List<(KeptTexture Texture, Mesh Mesh)> Meshes, float Reach);

    /// A model's parts read in the background: each look's key, the look and its vertices.
    private sealed record Built(string Model, List<(MovingPart Part, float Reach, List<(int Key, ModelFile.Look Look, TrackVertex[] Vertices, uint[] Indices)> Groups)> Parts,
        List<(MovingPart? On, BuiltBridgeTrack Track)> Track);

    private readonly KeptTextures<int> _textures = new("bridges textures");
    private readonly BackgroundBuilds<Built> _builds = new("bridges");
    private readonly Dictionary<string, List<Part>> _models = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<BridgeTrackPart>> _track = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _asked = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<Tile, List<(RouteObject Placed, MovingModel Model)>> _tiles = [];

    /// How far each bridge is moved, by its building's id: how far open (0 shut to 1), or how far turned, degrees clockwise. None: as it
    /// was placed.
    public Func<int, double>? MovedBy { get; set; }

    /// The turntable the pointer's over (its bridge drawn outlined), if there is one.
    public int? Hovered { get; set; }

    /// How far each bridge was moved last frame, and those that were still moving then.
    private readonly Dictionary<int, double> _was = [];
    private readonly HashSet<int> _going = [];
    private int _changes;

    /// Changes as what track of theirs is at rest, or where, does (the track's fine shadow maps: theirs is in them only at rest).
    public int TrackVersion { get; private set; }

    /// Once a frame, before the shadows: which of them have come to rest and which set off.
    public void Settle()
    {
        var version = _changes;
        foreach (var here in _tiles.Values)
            foreach (var (o, model) in here)
            {
                if (!_track.ContainsKey(model.Name))
                    continue;
                var moved = MovedBy?.Invoke(o.Id) ?? 0.0;
                if (_was.TryGetValue(o.Id, out var was) && was != moved)
                    _going.Add(o.Id);
                else
                    _going.Remove(o.Id);
                _was[o.Id] = moved;
                version = HashCode.Combine(version, o.Id, _going.Contains(o.Id) ? double.NaN : moved);
            }

        TrackVersion = version;
    }

    /// Those placed.
    public IEnumerable<(RouteObject Placed, MovingModel Model)> Placed => _tiles.Values.SelectMany(t => t);

    /// The bridges among the route's objects, in the tiles given, in place of those there before.
    public void Set(IEnumerable<RouteObject> objects, IReadOnlySet<Tile> only)
    {
        foreach (var tile in only)
            _changes += _tiles.Remove(tile) ? 1 : 0;
        foreach (var o in objects)
        {
            if (!only.Contains(o.Tile) || MovingModels.Of(o) is not { } model)
                continue;
            if (!_tiles.TryGetValue(o.Tile, out var here))
                _tiles[o.Tile] = here = [];
            here.Add((o, model));
            _changes++;
            if (_asked.Add(model.Name))
                _builds.Start(() => [Build(model)]);
        }
    }

    private Built Build(MovingModel model)
    {
        var looks = ModelFile.ReadNodes(PlacedFiles.Find(model.Name)!, n => n.StartsWith(MovingModels.Prefix, StringComparison.Ordinal), []);
        var parts = new List<(MovingPart, float, List<(int, ModelFile.Look, TrackVertex[], uint[])>)>();
        foreach (var part in model.Parts)
        {
            var groups = new List<(int, ModelFile.Look, TrackVertex[], uint[])>();
            var reach = 0f;
            foreach (var (shape, look) in looks.GetValueOrDefault(part.Name) ?? [])
            {
                var (key, material) = PlacedModels.Painted(look, PlacedFiles.Textures, ownRoughness: true);
                groups.Add((key, look, [.. shape.Positions.Select((p, k) =>
                {
                    var (normal, wears) = PlacedModels.Weathered(shape, k, material);
                    return new TrackVertex(p, normal, shape.Uvs[k], wears);
                })], shape.Indices));
                foreach (var p in shape.Positions)
                    reach = MathF.Max(reach, p.X * p.X + p.Y * p.Y + p.Z * p.Z);
                _textures.Read(key, () => PlacedModels.Read(look, PlacedFiles.Textures, "bridges"));
            }

            parts.Add((part, MathF.Sqrt(reach), groups));
        }

        // (Each part's track; one of a part it hasn't stands still.)
        var track = BridgeTrack.Build(BridgeTrack.Read(PlacedFiles.Find(model.Name)!)).Select(t => (Array.Find(model.Parts, p => p.Name == t.Part), t)).ToList();
        return new Built(model.Name, parts, track);
    }

    /// Once a frame: the models read in the background taken in, and the textures none's used for a while let go.
    public void TakeIn()
    {
        foreach (var built in _builds.Finished())
        {
            _models[built.Model] = [.. built.Parts.Select(p => new Part(p.Part, [.. p.Groups.Select(g => (_textures.Of(g.Key, () => PlacedModels.Read(g.Look, PlacedFiles.Textures, "bridges")),
                Mesh.Create<TrackVertex>(g.Vertices, TrackVertex.Layout, g.Indices, later: true, name: "bridge.mesh")))], p.Reach))];
            if (built.Track.Count > 0)
                _track[built.Model] = built.Track.ConvertAll(t => new BridgeTrackPart(t.Track, t.On));
            _changes++;
        }

        _textures.TakeIn(() => _models.Values.SelectMany(m => m).SelectMany(p => p.Meshes).Select(m => m.Texture));
    }

    /// Where a part is in its building's axes, and how it's turned, its bridge moved so far.
    public static (Vector3 At, Quaternion Turn) PoseOf(MovingModel model, MovingPart part, double moved)
    {
        if (!model.Turntable)
            return part.PoseAt(moved);
        // (Clockwise seen from above: the other way round +y.)
        var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, (float)(-moved * Math.PI / 180.0));
        return (Vector3.Transform(part.Origin, turn), turn);
    }

    /// Each part near enough, and wanted, with its place from the camera and its turn.
    private IEnumerable<(int Id, Part Part, float3 Offset, Quaternion Turn)> Parts(Tile origin, double cx, double cy, double cz, Func<float3, float, bool> sees)
    {
        foreach (var here in _tiles.Values)
            foreach (var (o, model) in here)
            {
                var (x, y, z) = (o.X - origin.I * Tiles.Size - cx, o.Y - cy, o.Z + origin.J * Tiles.Size - cz);
                if (x * x + z * z > BuildingMeshes.DrawReach * BuildingMeshes.DrawReach || !_models.TryGetValue(model.Name, out var parts))
                    continue;
                var facing = MovingModels.TurnOf(o.Heading);
                var moved = MovedBy?.Invoke(o.Id) ?? 0.0;
                foreach (var part in parts)
                {
                    var (at, turn) = PoseOf(model, part.Moves, moved);
                    at = Vector3.Transform(at, facing);
                    var offset = new float3((float)(x + at.X), (float)(y + at.Y), (float)(z + at.Z));
                    if (sees(offset, part.Reach))
                        yield return (o.Id, part, offset, Quaternion.Normalize(facing * turn));
                }
            }
    }

    /// Each part's track near enough, and wanted, with its place from the camera and its turn (resting: only of those not moving).
    private IEnumerable<(BridgeTrackPart Part, float3 Offset, Quaternion Turn)> Tracks(Tile origin, double cx, double cy, double cz, Func<float3, float, bool> sees, bool resting = false)
    {
        foreach (var here in _tiles.Values)
            foreach (var (o, model) in here)
            {
                var (x, y, z) = (o.X - origin.I * Tiles.Size - cx, o.Y - cy, o.Z + origin.J * Tiles.Size - cz);
                if (x * x + z * z > BuildingMeshes.DrawReach * BuildingMeshes.DrawReach || !_track.TryGetValue(model.Name, out var parts) || resting && _going.Contains(o.Id))
                    continue;
                var facing = MovingModels.TurnOf(o.Heading);
                var moved = MovedBy?.Invoke(o.Id) ?? 0.0;
                foreach (var part in parts)
                {
                    var (at, turn) = part.On is { } on ? PoseOf(model, on, moved) : (Vector3.Zero, Quaternion.Identity);
                    at = Vector3.Transform(at, facing);
                    var offset = new float3((float)(x + at.X), (float)(y + at.Y), (float)(z + at.Z));
                    if (sees(offset, part.Reach))
                        yield return (part, offset, Quaternion.Normalize(facing * turn));
                }
            }
    }

    private static float3 Turned(float3 p, Quaternion turn, float3 offset)
    {
        var at = Vector3.Transform(new Vector3(p.X, p.Y, p.Z), turn);
        return offset + new float3(at.X, at.Y, at.Z);
    }

    /// Draws their rails in view, with the track's turned pipeline bound; push as Draw's.
    public void DrawRails(CommandBuffer cmd, Tile origin, double cx, double cy, double cz, ViewCone view, Action<float3, Quaternion> push)
    {
        foreach (var (part, offset, turn) in Tracks(origin, cx, cy, cz, view.Sees))
        {
            push(offset, turn);
            part.Rails.Draw(cmd);
        }
    }

    /// Draws their ties and what holds the rails to them, with the ties' turned pipeline bound; push as Draw's.
    public void DrawTies(CommandBuffer cmd, TrackMeshes track, Tile origin, double cx, double cy, double cz, ViewCone view, Action<float3, Quaternion> push)
    {
        foreach (var (part, offset, turn) in Tracks(origin, cx, cy, cz, view.Sees))
        {
            if (part.Copies is not { } copies)
                continue;
            push(offset, turn);
            foreach (var run in part.Runs)
            {
                var middle = Turned(run.Middle, turn, offset);
                if (view.Sees(middle, run.Reach))
                    track.DrawOnBridge(cmd, copies, run, MathF.Max(0f, MathF.Sqrt(middle.X * middle.X + middle.Y * middle.Y + middle.Z * middle.Z) - run.Reach));
            }
        }
    }

    /// Draws those not moving into one of the track's fine shadow maps: their rails, with the vehicles' casters' pipeline bound; or their
    /// ties and plates (given the track's meshes), with the turned ties'.
    public void DrawTrackCasters(CommandBuffer cmd, TrackMeshes? ties, Tile origin, double cx, double cy, double cz, Func<float3, float, bool> within, Action<float4, Quaternion> push)
    {
        foreach (var (part, offset, turn) in Tracks(origin, cx, cy, cz, within, true))
        {
            push(new float4(offset, 1f), turn);
            if (ties is null)
                part.Rails.Draw(cmd);
            else if (part.Copies is { } copies)
                foreach (var run in part.Runs)
                    if (within(Turned(run.Middle, turn, offset), run.Reach))
                        ties.DrawOnBridgeCasters(cmd, copies, run);
        }
    }

    /// Draws them in view within reach, with their pipeline bound (the models', turned: its layout's set 0 each texture; push each part's
    /// place from the camera and its turn).
    public void Draw(CommandBuffer cmd, VkPipelineLayout layout, Tile origin, double cx, double cy, double cz, ViewCone view, Action<float3, Quaternion> push)
    {
        foreach (var (_, part, offset, turn) in Parts(origin, cx, cy, cz, view.Sees))
        {
            push(offset, turn);
            foreach (var (texture, mesh) in part.Meshes)
                if (texture.Bind(cmd, layout))
                    mesh.Draw(cmd);
        }
    }

    /// Draws them into the sun's shadows, those that could shade the cascade, with the vehicles' casters' pipeline bound.
    public void DrawCasters(CommandBuffer cmd, Tile origin, double cx, double cy, double cz, Func<float3, float, bool> inCascade, Action<float4, Quaternion> push)
    {
        foreach (var (_, part, offset, turn) in Parts(origin, cx, cy, cz, inCascade))
        {
            push(new float4(offset, 1f), turn);
            foreach (var (_, mesh) in part.Meshes)
                mesh.Draw(cmd);
        }

        foreach (var (part, offset, turn) in Tracks(origin, cx, cy, cz, inCascade))
        {
            push(new float4(offset, 1f), turn);
            part.Casters.Draw(cmd);
        }
    }

    /// Draws the hovered turntable's bridge into the outline's mask (VehicleOutline.Record), and where it lies from the camera.
    public (float3 Min, float3 Max)? DrawSilhouette(CommandBuffer cmd, Tile origin, double cx, double cy, double cz, Action<float4, Quaternion> push)
    {
        (float3 Min, float3 Max)? bounds = null;
        foreach (var (id, part, offset, turn) in Parts(origin, cx, cy, cz, static (_, _) => true))
        {
            if (id != Hovered)
                continue;
            push(new float4(offset, 1f), turn);
            foreach (var (_, mesh) in part.Meshes)
                mesh.Draw(cmd);
            var reach = new float3(part.Reach, part.Reach, part.Reach);
            bounds = bounds is var (min, max) ? (float3.Min(min, offset - reach), float3.Max(max, offset + reach)) : (offset - reach, offset + reach);
        }

        return bounds;
    }

    public void Dispose()
    {
        foreach (var (_, mesh) in _models.Values.SelectMany(m => m).SelectMany(p => p.Meshes))
            mesh.Dispose();
        foreach (var part in _track.Values.SelectMany(p => p))
            part.Dispose();
        _track.Clear();
        _models.Clear();
        _tiles.Clear();
        _textures.Dispose();
    }
}
