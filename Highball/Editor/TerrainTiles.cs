using System.Collections.Concurrent;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text.Json;
using Brutal.StbApi;
using Highball.Session.Route;
using RailWerkz.Core.Logging;
using RailWerkz.Vulkan;

namespace Highball.Editor;

/// The route's terrain round the camera: each built tile (Terrain/I_J: heights, land cover) read in the background when the
/// camera comes near and let go when it's gone, so what's held follows the camera, never the route's size. Heights are
/// kept every 4 m for what's laid on the ground (HeightAt); each tile is drawn as a grid every 16 m.
public sealed class TerrainTiles : IDisposable
{
    /// Tiles within this many metres of the camera (in plan) are loaded, and let go past it plus a margin.
    public float Reach = 9000f;
    private const float LetGoMargin = 3000f;

    /// Kept heights: every HeightStep samples (2 m apart in the tile: 4 m).
    private const int HeightStep = 2;

    /// Drawn: every MeshStep samples (16 m).
    private const int MeshStep = 8;

    private sealed class Info
    {
        public int I { get; set; }
        public int J { get; set; }
        public int Samples { get; set; }
        public double Spacing { get; set; }
        public int CoverCells { get; set; }
        public float MinHeight { get; set; }
    }

    public sealed class Tile
    {
        public required CellId Id;
        public required int Size;         // kept heights per side
        public required double Spacing;   // metres between kept heights
        public required float[] Heights;  // rows north to south
        public Mesh? Mesh;
        public EditorVertex[]? Vertices;  // until the mesh is made on the main thread
        public uint[]? Indices;
    }

    private readonly string _folder;
    private readonly double _cellSize;
    private readonly HashSet<CellId> _built = [];
    private readonly Dictionary<CellId, Tile> _loaded = [];
    private readonly HashSet<CellId> _loading = [];
    private readonly ConcurrentQueue<Tile> _arrived = new();

    /// Bumped whenever a tile arrives or goes, so what's laid on the ground knows to look again.
    public int Version { get; private set; }

    public int BuiltCount => _built.Count;
    public IReadOnlyCollection<Tile> Loaded => _loaded.Values;

    public TerrainTiles(string routeFolder, double cellSize)
    {
        _folder = Path.Combine(routeFolder, RouteFiles.TerrainFolder);
        _cellSize = cellSize;
        if (Directory.Exists(_folder))
            foreach (var dir in Directory.GetDirectories(_folder))
                if (CellId.TryParse(Path.GetFileName(dir), out var id) && File.Exists(Path.Combine(dir, "Heights.bin.gz")))
                    _built.Add(id);
    }

    /// The middle of the built tiles, for a camera with nowhere better to start.
    public (double East, double North)? Middle()
    {
        if (_built.Count == 0)
            return null;
        return ((_built.Average(t => t.I) + 0.5) * _cellSize, (_built.Average(t => t.J) + 0.5) * _cellSize);
    }

    /// Starts reading what's come near, makes meshes for what's arrived, lets go of what's far. east/north: the camera in plan.
    public void Update(double east, double north)
    {
        while (_arrived.TryDequeue(out var tile))
        {
            _loading.Remove(tile.Id);
            if (DistanceTo(tile.Id, east, north) > Reach + LetGoMargin)
                continue;
            tile.Mesh = Mesh.Create<EditorVertex>(tile.Vertices, EditorVertex.Layout, tile.Indices);
            tile.Vertices = null;
            tile.Indices = null;
            _loaded[tile.Id] = tile;
            Version++;
            Fallback = _loaded.Values.Select(t => t.Heights[t.Heights.Length / 2]).Order().ElementAt(_loaded.Count / 2);
        }

        foreach (var id in _loaded.Keys.Where(id => DistanceTo(id, east, north) > Reach + LetGoMargin).ToList())
        {
            var mesh = _loaded[id].Mesh;
            if (mesh is not null)
                Gpu.Defer(mesh.Dispose);
            _loaded.Remove(id);
            Version++;
        }

        // Nearest first, a few at a time.
        var wanted = _built.Where(id => !_loaded.ContainsKey(id) && !_loading.Contains(id) && DistanceTo(id, east, north) <= Reach)
            .OrderBy(id => DistanceTo(id, east, north)).Take(Math.Max(0, 6 - _loading.Count));
        foreach (var id in wanted)
        {
            _loading.Add(id);
            Task.Run(() =>
            {
                try
                {
                    _arrived.Enqueue(Read(id));
                }
                catch (Exception e)
                {
                    Log.Warn($"Terrain tile {id}: {e.Message}");
                }
            });
        }
    }

    private double DistanceTo(CellId id, double east, double north)
    {
        var dx = Math.Max(0.0, Math.Max(id.I * _cellSize - east, east - (id.I + 1) * _cellSize));
        var dy = Math.Max(0.0, Math.Max(id.J * _cellSize - north, north - (id.J + 1) * _cellSize));
        return Math.Sqrt(dx * dx + dy * dy);
    }

    /// Whether a tile was ever built at a place (if not, there's no ground there to wait for).
    public bool IsBuilt(double east, double north) =>
        _built.Contains(new CellId((int)Math.Floor(east / _cellSize), (int)Math.Floor(north / _cellSize)));

    public bool IsBuilt(CellId id) => _built.Contains(id);

    /// A height for where there's no ground (tiles never built): the middle of what's loaded, so lines over a gap lie
    /// about level with the land round it instead of dropping to sea level.
    public float Fallback { get; private set; }

    /// The ground's height at a place on the plane, as it's drawn (the mesh's own grid and triangles, so what's laid on
    /// it lies exactly on what's seen), or NaN where no tile near the camera holds it.
    public float HeightAt(double east, double north)
    {
        var id = new CellId((int)Math.Floor(east / _cellSize), (int)Math.Floor(north / _cellSize));
        if (!_loaded.TryGetValue(id, out var tile))
            return float.NaN;
        var step = MeshStep / HeightStep;
        var cell = tile.Spacing * step;
        var n = (tile.Size - 1) / step + 1;
        var fx = (east - id.I * _cellSize) / cell;
        var fz = ((id.J + 1) * _cellSize - north) / cell;
        var x0 = Math.Clamp((int)Math.Floor(fx), 0, n - 2);
        var z0 = Math.Clamp((int)Math.Floor(fz), 0, n - 2);
        var tx = (float)Math.Clamp(fx - x0, 0.0, 1.0);
        var tz = (float)Math.Clamp(fz - z0, 0.0, 1.0);
        float H(int x, int z) => tile.Heights[z * step * tile.Size + x * step];
        var (a, b, c, d) = (H(x0, z0), H(x0 + 1, z0), H(x0, z0 + 1), H(x0 + 1, z0 + 1));
        // The two triangles each grid square is drawn as (a c b, b c d).
        return tx + tz <= 1f ? a + (b - a) * tx + (c - a) * tz : d + (c - d) * (1f - tx) + (b - d) * (1f - tz);
    }

    /// Reads a tile and builds its mesh's vertices (on a worker thread).
    private Tile Read(CellId id)
    {
        var dir = Path.Combine(_folder, id.ToString());
        var info = JsonSerializer.Deserialize<Info>(File.ReadAllText(Path.Combine(dir, "Tile.json")))!;

        using var input = new GZipStream(File.OpenRead(Path.Combine(dir, "Heights.bin.gz")), CompressionMode.Decompress);
        using var bytes = new MemoryStream();
        input.CopyTo(bytes);
        var packed = MemoryMarshal.Cast<byte, ushort>(bytes.GetBuffer().AsSpan(0, (int)bytes.Length));
        var samples = info.Samples;

        var size = (samples - 1) / HeightStep + 1;
        var heights = new float[size * size];
        for (var z = 0; z < size; z++)
        for (var x = 0; x < size; x++)
        {
            var at = z * HeightStep * samples + x * HeightStep;
            heights[z * size + x] = at < packed.Length ? info.MinHeight + packed[at] / 10f : info.MinHeight;
        }

        byte[] cover = [];
        var coverPath = Path.Combine(dir, "Cover.png");
        if (File.Exists(coverPath))
        {
            using var image = Stb.Load(coverPath, 1);
            cover = image.AsSpan().ToArray();
        }

        var tile = new Tile { Id = id, Size = size, Spacing = info.Spacing * HeightStep, Heights = heights };

        // The mesh: every MeshStep samples, positions relative to the tile's north-west corner (x east, z south).
        var step = MeshStep / HeightStep;
        var n = (size - 1) / step + 1;
        var vertices = new EditorVertex[n * n];
        var spacing = (float)(tile.Spacing * step);
        for (var z = 0; z < n; z++)
        for (var x = 0; x < n; x++)
        {
            float H(int xi, int zi) => heights[Math.Clamp(zi, 0, size - 1) * size + Math.Clamp(xi, 0, size - 1)];
            var (hx, hz) = (x * step, z * step);
            var height = H(hx, hz);
            var normal = RailWerkz.Core.Utils.MathEx.Normalize(new float3(H(hx - step, hz) - H(hx + step, hz), 2f * spacing, H(hx, hz - step) - H(hx, hz + step)));
            var color = CoverColor(cover, info.CoverCells, x / (float)(n - 1), z / (float)(n - 1));
            vertices[z * n + x] = new EditorVertex(new float3(x * spacing, height, z * spacing), normal, color);
        }

        var indices = new uint[(n - 1) * (n - 1) * 6];
        var k = 0;
        for (var z = 0; z < n - 1; z++)
        for (var x = 0; x < n - 1; x++)
        {
            var a = (uint)(z * n + x);
            var b = a + 1;
            var c = a + (uint)n;
            var d = c + 1;
            (indices[k], indices[k + 1], indices[k + 2], indices[k + 3], indices[k + 4], indices[k + 5]) = (a, c, b, b, c, d);
            k += 6;
        }

        tile.Vertices = vertices;
        tile.Indices = indices;
        return tile;
    }

    /// ESA WorldCover classes, as muted colours to read the land by under the track.
    private static float4 CoverColor(byte[] cover, int cells, float u, float v)
    {
        var cls = cover.Length >= cells * cells && cells > 0
            ? cover[Math.Clamp((int)(v * cells), 0, cells - 1) * cells + Math.Clamp((int)(u * cells), 0, cells - 1)]
            : (byte)30;
        var rgb = cls switch
        {
            10 => new float3(0.17f, 0.27f, 0.15f), // trees
            20 => new float3(0.36f, 0.38f, 0.22f), // shrubs
            30 => new float3(0.42f, 0.47f, 0.27f), // grass
            40 => new float3(0.55f, 0.52f, 0.32f), // crops
            50 => new float3(0.40f, 0.39f, 0.38f), // built up
            60 => new float3(0.52f, 0.48f, 0.42f), // bare
            70 => new float3(0.85f, 0.87f, 0.90f), // snow
            80 => new float3(0.16f, 0.27f, 0.38f), // water
            90 => new float3(0.24f, 0.33f, 0.27f), // wetland
            _ => new float3(0.40f, 0.44f, 0.28f),
        };
        return new float4(rgb.X, rgb.Y, rgb.Z, 1f);
    }

    public void Dispose()
    {
        foreach (var tile in _loaded.Values)
            if (tile.Mesh is { } mesh)
                Gpu.Defer(mesh.Dispose);
        _loaded.Clear();
    }
}

/// A vertex of the editor's world: where, which way the surface faces, its colour (alpha over 1: not shaded).
[StructLayout(LayoutKind.Sequential)]
public readonly struct EditorVertex(float3 position, float3 normal, float4 color)
{
    public readonly float3 Position = position;
    public readonly float3 Normal = normal;
    public readonly float4 Color = color;

    public const int Stride = 40;

    public static readonly VertexAttribute[] Layout = [new(0, 3, 0), new(1, 3, 12), new(2, 4, 24)];
}
