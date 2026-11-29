using Brutal.StbApi;
using Brutal.VulkanApi;
using RailWerkz.Core.IO;
using RailWerkz.Core.Logging;
using RailWerkz.Vulkan;

namespace Highball.World;

/// The route's road signs (RouteObject, Kind Sign), drawn: the sign packs (Packs: Content/Meshes/Signage, at the Signage textures
/// setting's size), each of their signs (their "... Parent" nodes: the sign as named, at the foot of its post, facing +z) placed where a
/// sign stands, turned to face the way it's set to; a tile's signs one mesh for each of the packs' textures, drawn with the models'
/// pipeline as the crossings' masts are, and into the sun's shadows. When the setting changes the packs are read again at the new size
/// and every tile built again.
public sealed class SignMeshes : IDisposable
{
    /// How far from the camera they're drawn (metres).
    private const float DrawReach = 1500f;

    /// The sizes the Signage textures setting offers.
    public static readonly int[] TextureSizes = [1024, 4096];

    /// The packs, each its file at the smaller size and the larger: the revamped pack (1k, 2k), and the Australian/American one (1k, 4k:
    /// as Tools/Signage/au_us_pack.py makes it from the download, grouped and sized to match the revamped).
    private static readonly (string Stem, string Small, string Large)[] Packs =
        [("road_signs_pack_revamped", "1k", "2k"), ("road_signs_au_us", "1k", "4k")];

    private static int WantedSize => TextureSizes.Contains(RailWerkz.Core.Settings.Settings.Current.SignageTextures)
        ? RailWerkz.Core.Settings.Settings.Current.SignageTextures
        : TextureSizes[0];

    /// The packs' signs at a size, by name (one already read from an earlier pack kept), and, given faces, where each one's plates are
    /// on it; a pack that can't be read left out.
    private static Dictionary<string, List<(ModelFile.Shape Shape, ModelFile.Look Look)>> ReadPacks(int size,
        Dictionary<string, (float2 Min, float2 Max)>? faces = null)
    {
        var signs = new Dictionary<string, List<(ModelFile.Shape, ModelFile.Look)>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (stem, small, large) in Packs)
        {
            var path = ContentPath.Get($"Meshes/Signage/{stem}_{(size == TextureSizes[0] ? small : large)}.glb");
            try
            {
                if (File.Exists(path))
                    foreach (var (name, looks) in ModelFile.ReadGroups(path, " Parent", faces))
                        signs.TryAdd(name, looks);
            }
            catch (Exception e) when (e is IOException or InvalidDataException or System.Text.Json.JsonException or KeyNotFoundException or IndexOutOfRangeException)
            {
                Log.Warn($"Signage: {Path.GetFileName(path)}: {e.Message}");
            }
        }

        return signs;
    }

    /// A triangle of a sign as seen from in front: its corners across and up it, their texture places, and the image (PreviewImages'
    /// number, or -1 for none) and colour it's drawn in.
    public readonly record struct PreviewTriangle(int Image, float4 Colour, float2 A, float2 B, float2 C, float2 UvA, float2 UvB, float2 UvC);

    /// A sign as seen from in front, for the Signage window: its triangles that face +z, farthest first; and where its plates are.
    public sealed record Preview(PreviewTriangle[] Triangles, float2 Min, float2 Max);

    private static string[]? _names;
    private static readonly Dictionary<string, Preview> Previews = new(StringComparer.OrdinalIgnoreCase);
    private static readonly List<byte[]> Images = [];

    /// The packs' signs' names, in order (read the first time they're wanted, from the smaller files, with their previews).
    public static string[] Names
    {
        get
        {
            if (_names is not null)
                return _names;
            var faces = new Dictionary<string, (float2 Min, float2 Max)>(StringComparer.OrdinalIgnoreCase);
            var signs = ReadPacks(TextureSizes[0], faces);
            var images = new Dictionary<byte[], int>(ReferenceEqualityComparer.Instance);
            foreach (var (name, looks) in signs)
                if (PreviewFrom(looks, images) is { } triangles)
                {
                    var (min, max) = faces.TryGetValue(name, out var face) ? face : Bounds(triangles);
                    Previews[name] = new Preview(triangles, min, max);
                }

            _names = [.. signs.Keys.Order(StringComparer.OrdinalIgnoreCase)];
            return _names;
        }
    }

    /// A sign's triangles that face +z (their normals' mean), farthest first, each with its image's number (added to Images the first
    /// time it's seen); null if none do.
    private static PreviewTriangle[]? PreviewFrom(List<(ModelFile.Shape Shape, ModelFile.Look Look)> looks, Dictionary<byte[], int> images)
    {
        var triangles = new List<(float Depth, PreviewTriangle Triangle)>();
        foreach (var (shape, look) in looks)
        {
            var image = -1;
            if (look.Image is { } bytes && !images.TryGetValue(bytes, out image))
            {
                images[bytes] = image = Images.Count;
                Images.Add(bytes);
            }

            var (p, n, uv) = (shape.Positions, shape.Normals, shape.Uvs);
            for (var k = 0; k + 2 < shape.Indices.Length; k += 3)
            {
                var (a, b, c) = ((int)shape.Indices[k], (int)shape.Indices[k + 1], (int)shape.Indices[k + 2]);
                if (n[a].Z + n[b].Z + n[c].Z < 0.6f)
                    continue;
                triangles.Add(((p[a].Z + p[b].Z + p[c].Z) / 3f, new PreviewTriangle(image, look.Colour, new float2(p[a].X, p[a].Y),
                    new float2(p[b].X, p[b].Y), new float2(p[c].X, p[c].Y), uv[a], uv[b], uv[c])));
            }
        }

        return triangles.Count == 0 ? null : [.. triangles.OrderBy(t => t.Depth).Select(t => t.Triangle)];
    }

    /// The least and most corners of triangles.
    private static (float2 Min, float2 Max) Bounds(PreviewTriangle[] triangles)
    {
        var (min, max) = (new float2(float.MaxValue, float.MaxValue), new float2(float.MinValue, float.MinValue));
        foreach (var t in triangles)
            foreach (var p in (ReadOnlySpan<float2>)[t.A, t.B, t.C])
                (min, max) = (new float2(MathF.Min(min.X, p.X), MathF.Min(min.Y, p.Y)), new float2(MathF.Max(max.X, p.X), MathF.Max(max.Y, p.Y)));
        return (min, max);
    }

    /// The images the previews are drawn with (their files' bytes), by number.
    public static IReadOnlyList<byte[]> PreviewImages => Names.Length >= 0 ? Images : [];

    /// A sign as seen from in front, if it has a face to show.
    public static Preview? PreviewOf(string name) => Names.Length >= 0 && Previews.TryGetValue(name, out var preview) ? preview : null;

    private Dictionary<string, List<(ModelFile.Shape Shape, ModelFile.Look Look)>>? _signs;
    private int _size;
    private readonly Dictionary<int, TextureBinding> _textures = [];
    private readonly List<Texture2D> _images = [];
    private readonly Dictionary<Tile, (List<(TextureBinding Texture, Mesh Mesh)> Meshes, List<RouteObject> Signs)> _tiles = [];
    private List<RouteObject> _all = [];

    /// Counts the times what's drawn changed (for the shadows' kept layers).
    public int Version { get; private set; }

    /// The packs read at the setting's size, if they aren't already (and, if that's changed, everything built again).
    private void Load()
    {
        var size = WantedSize;
        if (_signs is not null && size == _size)
            return;
        Unload();
        _size = size;
        _signs = ReadPacks(size);

        foreach (var (tile, here) in _all.GroupBy(s => s.Tile).ToDictionary(g => g.Key, g => g.ToList()))
            _tiles[tile] = Build(tile, here);
        Version++;
    }

    /// Once a frame: the packs read again if the Signage textures setting's changed.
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
