using System.Numerics;
using Brutal.VulkanApi;
using Highball.Sim;
using RailWerkz.Core.IO;
using RailWerkz.Vulkan;

namespace Highball.World;

/// The men at work signs placed (TrackNetwork.WorkSignPlacements): their model (Tools/Models/blender/work_sign.py) loaded once as it's first
/// wanted, its bracket drawn on its tie and its post turned about the bolt at its foot to how it stands now (StandsOf), so nothing's built
/// again as one falls. Drawn, and into the sun's shadows, as the derails are (DerailMeshes).
public sealed class WorkSignMeshes : IDisposable
{
    /// How far from the camera they're drawn (metres), and to the farthest of one from its foot.
    private const double DrawReach = 500.0;
    private const float Reach = 1.3f;

    /// The model's bolt, how far up from its foot (metres), and how far over it lies, either way (radians): work_sign.py's PIVOT and LIES.
    private const float Pivot = 0.055f;
    private const double Lies = 90.6 * Math.PI / 180.0;

    /// How fast one's laid down or put up by hand, and knocked flat by a train (radians a second).
    private const double HandSpeed = 1.4, KnockSpeed = 7.0;

    /// The bracket's and the post's vertices, the post's about its bolt.
    private sealed record Built((TrackVertex[] Vertices, uint[] Indices) Bracket, (TrackVertex[] Vertices, uint[] Indices) Post);

    private static readonly ModelFile.Look Paint = new("Body|work_sign.png", new float4(1f, 1f, 1f, 1f), null);
    private static string Folder => ContentPath.Get("Meshes/Track/Textures");

    private readonly KeptTextures<int> _textures = new("work signs' texture");
    private readonly BackgroundBuilds<Built> _builds = new("work signs");
    private readonly Dictionary<Tile, List<DerailPlacement>> _tiles = [];
    private readonly Dictionary<int, double> _angles = [];
    private (KeptTexture Texture, Mesh Bracket, Mesh Post)? _model;
    private bool _asked;

    /// How each stands now (none: as it was placed).
    public Func<int, SignStands>? StandsOf { get; set; }

    /// The one the pointer's over (drawn outlined), if there is one.
    public int? Hovered { get; set; }

    /// Those placed.
    public IEnumerable<DerailPlacement> Placed => _tiles.Values.SelectMany(t => t);

    /// The signs in the tiles given, in place of those there before.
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
            if (_asked)
                continue;
            _asked = true;
            _builds.Start(() => [Build()]);
        }
    }

    private Built Build()
    {
        var (key, material) = PlacedModels.Painted(Paint, Folder, ownRoughness: true);
        _textures.Read(key, () => PlacedModels.Read(Paint, Folder, "work sign"));
        var parts = ModelFile.ReadParts(ContentPath.Get($"Meshes/Track/{TrackNetwork.WorkSign}.glb"));
        (TrackVertex[], uint[]) Of(string part, float3 about)
        {
            var shape = parts[part];
            return ([.. shape.Positions.Select((p, k) => new TrackVertex(p - about, shape.Normals[k], shape.Uvs[k], material))], shape.Indices);
        }

        return new Built(Of("Bracket", default), Of("Post", new float3(0f, Pivot, 0f)));
    }

    /// Once a frame: the model read in the background taken in.
    public void TakeIn()
    {
        foreach (var built in _builds.Finished())
        {
            Mesh Made((TrackVertex[] Vertices, uint[] Indices) part) => Mesh.Create<TrackVertex>(part.Vertices, TrackVertex.Layout, part.Indices, later: true, name: "work sign.mesh");
            var (key, _) = PlacedModels.Painted(Paint, Folder, ownRoughness: true);
            _model = (_textures.Of(key, () => PlacedModels.Read(Paint, Folder, "work sign")), Made(built.Bracket), Made(built.Post));
        }

        _textures.TakeIn(() => _model is { } model ? [model.Texture] : []);
    }

    private static double Wanted(SignStands stands) => stands switch { SignStands.Back => -Lies, SignStands.Front => Lies, _ => 0.0 };

    /// How far over one's drawn: as far as it's got, or as it was placed.
    private double AngleOf(RouteObject sign) => StandsOf is not null && _angles.TryGetValue(sign.Id, out var angle) ? angle : Wanted(sign.StartsOff ? SignStands.Back : SignStands.Up);

    /// Once a frame (so many seconds on from the last): each post turned on toward how it stands now, faster where there's a train to have
    /// knocked it; one first seen, there at once.
    public void Turn(float seconds, Func<DerailPlacement, bool> knocked)
    {
        if (StandsOf is not { } standsOf)
            return;
        foreach (var here in _tiles.Values)
            foreach (var placed in here)
            {
                var (id, to) = (placed.Object.Id, Wanted(standsOf(placed.Object.Id)));
                if (!_angles.TryGetValue(id, out var angle))
                    _angles[id] = to;
                else if (angle != to)
                    _angles[id] = angle + Math.Clamp(to - angle, -seconds * Speed(placed, to), seconds * Speed(placed, to));
            }

        double Speed(DerailPlacement placed, double to) => to != 0.0 && knocked(placed) ? KnockSpeed : HandSpeed;
    }

    /// Each near enough, and wanted: its foot's place from the camera and its turn; and its post's.
    private IEnumerable<(int Id, float3 Foot, Quaternion Turn, float3 Bolt, Quaternion Post)> Near(Tile origin, double cx, double cy, double cz, Func<float3, float, bool> sees)
    {
        foreach (var here in _tiles.Values)
            foreach (var placed in here)
            {
                var (x, y, z) = (placed.X - origin.I * Tiles.Size - cx, placed.Y - cy, placed.Z + origin.J * Tiles.Size - cz);
                if (x * x + z * z > DrawReach * DrawReach)
                    continue;
                var foot = new float3((float)x, (float)y, (float)z);
                if (!sees(foot, Reach))
                    continue;
                var up = Vector3.Transform(Vector3.UnitY, placed.Turn) * Pivot;
                var over = Quaternion.CreateFromAxisAngle(Vector3.UnitX, (float)AngleOf(placed.Object));
                yield return (placed.Object.Id, foot, placed.Turn, foot + new float3(up.X, up.Y, up.Z), placed.Turn * over);
            }
    }

    /// Draws them in view within reach, with the models' pipeline bound (MovingBridgeMeshes.Draw).
    public void Draw(CommandBuffer cmd, VkPipelineLayout layout, Tile origin, double cx, double cy, double cz, ViewCone view, Action<float3, Quaternion> push)
    {
        if (_tiles.Count == 0 || _model is not var (texture, bracket, post) || !texture.Bind(cmd, layout))
            return;
        foreach (var (_, foot, turn, bolt, over) in Near(origin, cx, cy, cz, view.Sees))
        {
            push(foot, turn);
            bracket.Draw(cmd);
            push(bolt, over);
            post.Draw(cmd);
        }
    }

    /// Draws them into the sun's shadows, with the vehicles' casters' pipeline bound.
    public void DrawCasters(CommandBuffer cmd, Tile origin, double cx, double cy, double cz, Func<float3, float, bool> inCascade, Action<float4, Quaternion> push)
    {
        if (_tiles.Count == 0 || _model is not var (_, bracket, post))
            return;
        foreach (var (_, foot, turn, bolt, over) in Near(origin, cx, cy, cz, inCascade))
        {
            push(new float4(foot, 1f), turn);
            bracket.Draw(cmd);
            push(new float4(bolt, 1f), over);
            post.Draw(cmd);
        }
    }

    /// Draws the hovered one into the outline's mask (VehicleOutline.Record), and where it lies from the camera.
    public (float3 Min, float3 Max)? DrawSilhouette(CommandBuffer cmd, Tile origin, double cx, double cy, double cz, Action<float4, Quaternion> push)
    {
        if (_model is not var (_, bracket, post))
            return null;
        foreach (var (id, foot, turn, bolt, over) in Near(origin, cx, cy, cz, static (_, _) => true))
        {
            if (id != Hovered)
                continue;
            push(new float4(foot, 1f), turn);
            bracket.Draw(cmd);
            push(new float4(bolt, 1f), over);
            post.Draw(cmd);
            var reach = new float3(Reach, Reach, Reach);
            return (foot - reach, foot + reach);
        }

        return null;
    }

    /// The sign the ray from the camera meets, within reach: its post and plate as they stand now, within so near of the line up its middle; and
    /// how far along the ray that is.
    public (RouteObject Sign, double Along)? Under(Tile origin, double cx, double cy, double cz, (double X, double Y, double Z) ray, double reach)
    {
        const double pick = 0.16;
        const float tall = 1.1f;
        (RouteObject, double)? best = null;
        var way = new Vector3((float)ray.X, (float)ray.Y, (float)ray.Z);
        foreach (var here in _tiles.Values)
            foreach (var placed in here)
            {
                var at = new Vector3((float)(placed.X - origin.I * Tiles.Size - cx), (float)(placed.Y - cy), (float)(placed.Z + origin.J * Tiles.Size - cz));
                if (at.LengthSquared() > reach * reach)
                    continue;
                var up = Vector3.Transform(Vector3.UnitY, placed.Turn * Quaternion.CreateFromAxisAngle(Vector3.UnitX, (float)AngleOf(placed.Object)));
                // (Looked at every so far up it.)
                for (var h = 0f; h <= tall; h += 0.1f)
                {
                    var p = at + up * h;
                    var along = Vector3.Dot(p, way);
                    if (along > 0f && (p - way * along).LengthSquared() < pick * pick && (best is null || along < best.Value.Item2))
                        best = (placed.Object, along);
                }
            }

        return best;
    }

    public void Dispose()
    {
        _model?.Bracket.Dispose();
        _model?.Post.Dispose();
        _model = null;
        _tiles.Clear();
        _textures.Dispose();
    }
}
