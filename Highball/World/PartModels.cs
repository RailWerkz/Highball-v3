using System.Collections.Concurrent;
using System.Diagnostics;
using RailWerkz.Core.Logging;
using RailWerkz.Vulkan;

namespace Highball.World;

/// The models vehicles and props with options are made of (ModelKinds.Part), each on the GPU once however many are drawn and by whom: those
/// placed (PlacedParts) and the road traffic (VehicleMeshes). A part painted another way is the same mesh with another colour texture: its
/// relief and its surface stay its model's own, shared by all its paints. Read in the background the first time one's asked for, made
/// ready on the main thread (TakeIn), and let go once nothing's asked for it for a while.
public sealed class PartModels : IDisposable
{
    /// A model on the GPU: one mesh of all its pieces; each piece's levels of detail in it; all its pieces' together, a level after another
    /// (what a shadow's drawn from, at once); and how far its farthest corner is from its origin (metres).
    public sealed class Model(Mesh mesh, Detail[] pieces, Detail whole, float reach)
    {
        public Mesh Mesh => mesh;
        public Detail[] Pieces => pieces;
        public Detail Whole => whole;
        public float Reach => reach;

        /// Its lamps, in its own axes (BuildingMeshes.Lamps).
        internal IReadOnlyList<BuildingMeshes.BuildingLamp> Lamps { get; init; } = [];
        internal int Users;
    }

    /// A model painted a way: what's drawn, once it's Ready, each piece with its own maps (model.frag's and vehicle.frag's set 0).
    public sealed class Dressed
    {
        internal Dressed(string key, ModelKinds.Part part) => (Key, Name, Paints) = (key, part.Model, part.Paints);

        internal readonly string Key;
        internal readonly IReadOnlyDictionary<string, string> Paints;
        internal readonly List<string> Images = [];
        internal readonly List<TextureBinding> Bindings = [];
        internal long Used;

        /// Its model's name.
        public string Name { get; }
        public Model? Model { get; internal set; }
        public TextureBinding[] Maps { get; internal set; } = [];
        public bool Ready => Model is not null;
    }

    /// A model's file read: its corners and triangles, its pieces' levels, all of them together's, each piece's painted texture's name, its lamps.
    private sealed record Read(TrackVertex[] Vertices, uint[] Indices, Detail[] Pieces, Detail Whole, float Reach, string[] Paints)
    {
        public List<BuildingMeshes.BuildingLamp> Lamps { get; init; } = [];
    }

    /// The angle a pixel takes up as the camera sees now (radians), set each frame (WorldRenderer.Render), for the levels of detail.
    public float PixelAngle { get; set; } = 0.001f;

    /// How long a frame may spend making parts read (ms; one's always made), and how often those not in use are looked for (ms).
    private const double MakeBudget = 2.0;
    private const long LookEvery = 1_000;

    private readonly Dictionary<string, Dressed> _dressed = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Model> _models = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, (Texture2D Texture, int Users)> _images = new(StringComparer.OrdinalIgnoreCase);
    private readonly BackgroundBuilds<Dressed> _builds = new("vehicle parts");
    private readonly Queue<Dressed> _due = [];
    private int _asked;
    private long _looked;

    /// What's been read of those asked for, till they're made.
    private readonly ConcurrentDictionary<string, Lazy<Read>> _read = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, Lazy<ModelTextures.Map>> _maps = new(StringComparer.OrdinalIgnoreCase);

    /// A part as it's painted (main thread): read in the background if it isn't here, and kept while it goes on being asked for (or Kept).
    public Dressed Of(ModelKinds.Part part)
    {
        var key = part.Paints.Count == 0 ? part.Model : $"{part.Model}|{string.Join('|', part.Paints.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key}={p.Value}"))}";
        if (!_dressed.TryGetValue(key, out var dressed))
        {
            _dressed[key] = dressed = new Dressed(key, part);
            _asked++;
            var wanted = dressed;
            _builds.Start(() =>
            {
                foreach (var file in ReadOf(wanted.Name).Value.Paints.SelectMany(p => FilesOf(p, wanted.Paints)))
                    if (!_images.ContainsKey(file.Path))
                        _ = MapOf(file).Value;
                return [wanted];
            });
        }

        Keep(dressed);
        return dressed;
    }

    /// Still in use.
    public static void Keep(Dressed dressed) => dressed.Used = Environment.TickCount64;

    /// Once a frame, before anything's drawn: those read since made, as many as there's time for; and, now and then, those nothing's used
    /// for as long as a texture's kept (KeptTextures.LetGoAfter) let go.
    public void TakeIn()
    {
        foreach (var dressed in _builds.Finished())
            _due.Enqueue(dressed);
        var spent = Stopwatch.StartNew();
        while (_due.TryPeek(out var dressed))
        {
            if (!Make(dressed, spent))
                break;
            _due.Dequeue();
            if (--_asked == 0)
            {
                _read.Clear();
                _maps.Clear();
            }

            if (spent.Elapsed.TotalMilliseconds > MakeBudget)
                break;
        }

        var now = Environment.TickCount64;
        if (now - _looked < LookEvery)
            return;
        // (Not looked for a good while, the game held up: nothing's had the chance to be asked for.)
        var held = now - _looked > KeptTextures<string>.LetGoAfter / 2;
        _looked = now;
        if (held)
            foreach (var dressed in _dressed.Values)
                Keep(dressed);
        foreach (var (key, dressed) in _dressed)
            if (dressed.Ready && now - dressed.Used > KeptTextures<string>.LetGoAfter)
            {
                _dressed.Remove(key);
                LetGo(dressed);
            }
    }

    /// Made a texture at a time while there's time, its mesh and what binds them last; whether it's all made.
    private bool Make(Dressed dressed, Stopwatch spent)
    {
        var read = ReadOf(dressed.Name).Value;
        foreach (var file in read.Paints.Distinct(StringComparer.OrdinalIgnoreCase).SelectMany(paint => FilesOf(paint, dressed.Paints)))
        {
            if (dressed.Images.Contains(file.Path))
                continue;
            Hold(dressed, file);
            if (spent.Elapsed.TotalMilliseconds > MakeBudget)
                return false;
        }

        if (!_models.TryGetValue(dressed.Name, out var model))
            _models[dressed.Name] = model = new Model(Mesh.Create<TrackVertex>(read.Vertices, TrackVertex.Layout, read.Indices, later: true, name: "parts.mesh"), read.Pieces, read.Whole, read.Reach) { Lamps = read.Lamps };
        model.Users++;
        var bound = new Dictionary<string, TextureBinding>(StringComparer.OrdinalIgnoreCase);
        dressed.Maps = [.. read.Paints.Select(paint =>
        {
            if (bound.TryGetValue(paint, out var binding))
                return binding;
            bound[paint] = binding = new TextureBinding([.. FilesOf(paint, dressed.Paints).Select(file => _images[file.Path].Texture)]);
            dressed.Bindings.Add(binding);
            return binding;
        })];
        dressed.Model = model;
        return true;
    }

    private void Hold(Dressed dressed, (string Path, BlockCompress.Kind Kind) file)
    {
        (Texture2D Texture, int Users) held = _images.TryGetValue(file.Path, out var known) ? known
            : (ModelTextures.Make(MapOf(file).Value, "parts." + Path.GetFileNameWithoutExtension(file.Path), file.Kind == BlockCompress.Kind.Color, later: true), 0);
        _images[file.Path] = (held.Texture, held.Users + 1);
        dressed.Images.Add(file.Path);
    }

    private void LetGo(Dressed dressed)
    {
        foreach (var binding in dressed.Bindings)
            binding.Dispose();
        foreach (var path in dressed.Images)
        {
            var (texture, users) = _images[path];
            if (users > 1)
                _images[path] = (texture, users - 1);
            else if (_images.TryRemove(path, out _))
                texture.Dispose();
        }

        if (dressed.Model is { } model && --model.Users == 0 && _models.Remove(dressed.Name))
            model.Mesh.Dispose();
        dressed.Model = null;
    }

    /// The three maps a piece is drawn with: the colour it's painted now, and the relief and surface of the paint it's modelled in.
    internal static (string Path, BlockCompress.Kind Kind)[] FilesOf(string paint, IReadOnlyDictionary<string, string> paints)
    {
        string In(string name) => Path.Combine(PlacedFiles.Textures, name + ".png");
        return [(In(paints.GetValueOrDefault(paint, paint)), BlockCompress.Kind.Color), (In(paint + "_Normal"), BlockCompress.Kind.Normal), (In(paint + "_AoRoughMetal"), BlockCompress.Kind.Data)];
    }

    private Lazy<ModelTextures.Map> MapOf((string Path, BlockCompress.Kind Kind) file) => _maps.GetOrAdd(file.Path, path => new Lazy<ModelTextures.Map>(() =>
    {
        // (One with no relief or surface of its own is flat, and as rough as its material: KeptTextures.)
        var plain = file.Kind switch
        {
            BlockCompress.Kind.Normal => ModelTextures.Solid(0.5f, 0.5f, 1f),
            BlockCompress.Kind.Data => ModelTextures.Solid(1f, 1f, 1f, 0f),
            _ => ModelTextures.Solid(1f, 1f, 1f),
        };
        try
        {
            return file.Kind != BlockCompress.Kind.Color && !File.Exists(path) ? plain : ModelTextures.Compressed(path, file.Kind);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException)
        {
            Log.Warn($"Vehicle parts: {path}: {e.Message}");
            return plain;
        }
    }));

    private Lazy<Read> ReadOf(string model) => _read.GetOrAdd(model, static name => new Lazy<Read>(() =>
    {
        try
        {
            if (PlacedFiles.Find(name) is { } file)
                return Join(file, ModelFile.ReadLooks(file)) with { Lamps = BuildingMeshes.ReadLamps(file) };
            Log.Warn($"Vehicle parts: there's no model {name}");
        }
        catch (Exception e) when (e is IOException or InvalidDataException or System.Text.Json.JsonException or KeyNotFoundException or IndexOutOfRangeException)
        {
            Log.Warn($"Vehicle parts: {name}: {e.Message}");
        }

        return Join("", []);
    }));

    /// A model's pieces as one mesh, each piece's levels of detail made (MeshOptimize) and laid out a level at a time, so any level of all
    /// of it is one run of triangles (a piece with fewer levels goes on at its last).
    private static Read Join(string file, List<(ModelFile.Shape Shape, ModelFile.Look Look)> looks)
    {
        looks = [.. looks.Where(l => l.Shape.Indices.Length > 0)];
        var made = looks.Count == 0 ? [] : MeshOptimize.Process(file, "part", [.. looks.Select(l => (l.Shape, true))]);
        var (vertices, indices, starts) = (new List<TrackVertex>(), new List<uint>(), new List<uint>());
        var reach = 0f;
        for (var k = 0; k < made.Count; k++)
        {
            var shape = made[k].Shape;
            var (_, material) = PlacedModels.Painted(looks[k].Look, PlacedFiles.Textures, ownRoughness: true);
            starts.Add((uint)vertices.Count);
            for (var v = 0; v < shape.Positions.Length; v++)
            {
                var p = shape.Positions[v];
                vertices.Add(new TrackVertex(p, shape.Normals[v], shape.Uvs[v], material));
                reach = MathF.Max(reach, p.X * p.X + p.Y * p.Y + p.Z * p.Z);
            }
        }

        // (Nothing in it: a mesh of nothing, no piece of it drawn.)
        if (made.Count == 0)
            return new Read(new TrackVertex[3], [0, 1, 2], [], new Detail([], []), 0f, []);

        var most = made.Max(m => m.Detail.Levels.Length);
        var levels = made.Select(m => new (int First, int Count)[m.Detail.Levels.Length]).ToArray();
        var (whole, errors) = (new (int, int)[most], new float[most]);
        for (var level = 0; level < most; level++)
        {
            var first = indices.Count;
            for (var k = 0; k < made.Count; k++)
            {
                var (shape, detail) = made[k];
                var at = Math.Min(level, detail.Levels.Length - 1);
                var (from, count) = detail.Levels[at];
                if (at == level)
                    levels[k][level] = (indices.Count, count);
                errors[level] = MathF.Max(errors[level], detail.Errors[at]);
                for (var i = from; i < from + count; i++)
                    indices.Add(starts[k] + shape.Indices[i]);
            }

            whole[level] = (first, indices.Count - first);
        }

        return new Read([.. vertices], [.. indices], [.. made.Select((m, k) => new Detail(levels[k], m.Detail.Errors))], new Detail(whole, errors), MathF.Sqrt(reach),
            [.. looks.Select(l => Path.GetFileNameWithoutExtension(l.Look.Name[(l.Look.Name.IndexOf('|') + 1)..]))]);
    }

    public void Dispose()
    {
        foreach (var dressed in _dressed.Values)
            LetGo(dressed);
        _dressed.Clear();
        _due.Clear();
    }
}
