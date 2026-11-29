using Brutal.StbApi;
using Brutal.VulkanApi;
using RailWerkz.Core.IO;
using RailWerkz.Core.Logging;
using RailWerkz.Vulkan;

namespace Highball.World;

/// The route's road signs (RouteObject, Kind Sign), drawn: the sign pack (Content/Meshes/Signage/road_signs_pack_revamped_{1k,2k}.glb,
/// at the Signage textures setting's size), each of its signs (its "… Sign Parent" nodes: the sign as named, at the foot of its post,
/// facing +z) placed where a sign stands, turned to face the way it's set to; a tile's signs one mesh for each of the pack's textures,
/// drawn with the models' pipeline as the crossings' masts are, and into the sun's shadows. When the setting changes the pack's read
/// again at the new size and every tile built again.
public sealed class SignMeshes : IDisposable
{
    /// How far from the camera they're drawn (metres).
    private const float DrawReach = 1500f;

    /// The sizes the Signage textures setting offers.
    public static readonly int[] TextureSizes = [1024, 2048];

    private static int WantedSize => TextureSizes.Contains(RailWerkz.Core.Settings.Settings.Current.SignageTextures)
        ? RailWerkz.Core.Settings.Settings.Current.SignageTextures
        : TextureSizes[0];

    private static string PackPath(int size) => ContentPath.Get($"Meshes/Signage/road_signs_pack_revamped_{size / 1024}k.glb");

    private static string[]? _names;
    private static readonly Dictionary<string, (float2 Min, float2 Max)> FaceRects = new(StringComparer.OrdinalIgnoreCase);
    private static byte[]? _sheet;

    /// The pack's signs' names, in order (read the first time they're wanted, from the smaller file, with their faces).
    public static string[] Names
    {
        get
        {
            if (_names is not null)
                return _names;
            try
            {
                var path = PackPath(TextureSizes[0]);
                var groups = File.Exists(path) ? ModelFile.ReadGroups(path, " Parent", FaceRects) : [];
                _names = [.. groups.Keys.Order(StringComparer.OrdinalIgnoreCase)];
                _sheet = groups.Values.SelectMany(g => g).Select(l => l.Look.Image).FirstOrDefault(i => i is not null);
            }
            catch (Exception e) when (e is IOException or InvalidDataException or System.Text.Json.JsonException or KeyNotFoundException or IndexOutOfRangeException)
            {
                Log.Warn($"Signage: {e.Message}");
                _names = [];
            }

            return _names;
        }
    }

    /// The pack's texture sheet (its image file's bytes, the smaller file's), for a sign's preview; and where on it a sign's face is.
    public static byte[]? Sheet => Names.Length >= 0 ? _sheet : null;

    public static (float2 Min, float2 Max)? FaceOf(string name) => Names.Length >= 0 && FaceRects.TryGetValue(name, out var face) ? face : null;

    private Dictionary<string, List<(ModelFile.Shape Shape, ModelFile.Look Look)>>? _signs;
    private int _size;
    private readonly Dictionary<int, TextureBinding> _textures = [];
    private readonly List<Texture2D> _images = [];
    private readonly Dictionary<Tile, (List<(TextureBinding Texture, Mesh Mesh)> Meshes, List<RouteObject> Signs)> _tiles = [];
    private List<RouteObject> _all = [];

    /// Counts the times what's drawn changed (for the shadows' kept layers).
    public int Version { get; private set; }

    /// The pack read at the setting's size, if it isn't already (and, if that's changed, everything built again).
    private void Load()
    {
        var size = WantedSize;
        if (_signs is not null && size == _size)
            return;
        Unload();
        _size = size;
        try
        {
            var path = PackPath(size);
            _signs = File.Exists(path) ? ModelFile.ReadGroups(path, " Parent") : [];
        }
        catch (Exception e) when (e is IOException or InvalidDataException or System.Text.Json.JsonException or KeyNotFoundException or IndexOutOfRangeException)
        {
            Log.Warn($"Signage: {e.Message}");
            _signs = [];
        }

        foreach (var (tile, here) in _all.GroupBy(s => s.Tile).ToDictionary(g => g.Key, g => g.ToList()))
            _tiles[tile] = Build(tile, here);
        Version++;
    }

    /// Once a frame: the pack read again if the Signage textures setting's changed.
    public void Update()
    {
        if (_signs is not null && WantedSize != _size)
            Load();
    }

    /// The signs to draw, in place of those before: each tile whose signs changed built again.
    public void Set(IEnumerable<RouteObject> objects)
    {
        _all = [.. objects.Where(o => o.Kind == ObjectKind.Sign)];
        if (_signs is null)
        {
            Load();
            return;
        }

        var byTile = _all.GroupBy(s => s.Tile).ToDictionary(g => g.Key, g => g.OrderBy(s => s.Id).ToList());
        foreach (var tile in _tiles.Keys.Where(t => !byTile.ContainsKey(t)).ToList())
        {
            Free(_tiles[tile]);
            _tiles.Remove(tile);
            Version++;
        }

        foreach (var (tile, here) in byTile)
        {
            if (_tiles.TryGetValue(tile, out var was) && was.Signs.SequenceEqual(here))
                continue;
            if (was.Signs is not null)
                Free(was);
            _tiles[tile] = Build(tile, here);
            Version++;
        }
    }

    /// A tile's signs built (metres from its corner): each sign's shapes placed at its foot, its +z turned the way it faces.
    private (List<(TextureBinding, Mesh)>, List<RouteObject>) Build(Tile tile, List<RouteObject> signs)
    {
        var corner = (X: tile.I * Tiles.Size, Z: -tile.J * Tiles.Size);
        var builders = new Dictionary<int, (List<TrackVertex> Vertices, List<uint> Indices, ModelFile.Look Look)>();
        foreach (var sign in signs)
        {
            if (_signs is null || !_signs.TryGetValue(sign.Model, out var looks))
                continue;
            var (sin, cos) = Math.SinCos(sign.Heading * Math.PI / 180.0);
            var zAxis = new float3((float)sin, 0f, (float)-cos);
            var xAxis = new float3(zAxis.Z, 0f, -zAxis.X);
            var foot = new float3((float)(sign.X - corner.X), (float)sign.Y, (float)(sign.Z - corner.Z));
            foreach (var (shape, look) in looks)
            {
                var key = look.Image is { } image ? image.GetHashCode() : look.Name.GetHashCode();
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
        return (meshes, signs);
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
                image = Texture2D.FromPixels(decoded.Width, decoded.Height, decoded.AsSpan(), true, true, srgb: true, name: "signage");
            }
            else
            {
                static byte Of(float v) => (byte)Math.Clamp((int)MathF.Round(v * 255f), 0, 255);
                image = Texture2D.FromPixels(1, 1, [Of(look.Colour.X), Of(look.Colour.Y), Of(look.Colour.Z), 255], true, false, name: "signage");
            }
        }
        catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException)
        {
            Log.Warn($"Signage: {e.Message}");
            image = Texture2D.Solid(new byte4(255, 255, 255, 255));
        }

        _images.Add(image);
        return _textures[key] = new TextureBinding(image);
    }

    private static void Free((List<(TextureBinding Texture, Mesh Mesh)> Meshes, List<RouteObject> Signs) built)
    {
        foreach (var (_, mesh) in built.Meshes)
            mesh.Dispose();
    }

    /// The offset of a tile's corner from the camera, and whether it's near enough (and, as sees says, where it's wanted) to draw.
    private static (float3 Offset, bool Drawn) Where(Tile tile, Tile origin, double cx, double cy, double cz, Func<float3, float, bool> sees)
    {
        var offset = new float3((float)((tile.I - origin.I) * Tiles.Size - cx), (float)-cy, (float)(-(tile.J - origin.J) * Tiles.Size - cz));
        var centre = offset + new float3((float)Tiles.Size * 0.5f, 0f, (float)-Tiles.Size * 0.5f);
        var far = MathF.Sqrt(centre.X * centre.X + centre.Z * centre.Z) - (float)Tiles.Size * 0.75f;
        return (offset, far <= DrawReach && sees(centre, (float)Tiles.Size * 0.75f));
    }

    /// Draws them in view within DrawReach, with the models' pipeline bound (its layout's set 0 each texture; push each tile's offset).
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
        _signs = null;
    }

    public void Dispose() => Unload();
}
