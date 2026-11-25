using System.Collections.Concurrent;
using System.IO.Compression;
using Highball.Editor;
using RailWerkz.Core.Logging;

namespace Highball.World;

/// The heights of the route's downloaded tiles (Content/Route/NorthAmerica/Tiles), addressed by global sample: 1 m apart, gx east
/// and gz south (minus north) from a tile corner chosen when it's opened (Origin), so the world's coordinates stay small enough for
/// floats wherever on the continent the tiles are. Tile (I, J), in the route's tiles, covers gx 2048 (I - Origin.I) to 2048 (I + 1 -
/// Origin.I) and gz -2048 (J + 1 - Origin.J) to -2048 (J - Origin.J), its rows running north to south.
///
/// Every tile keeps a copy of its heights every 8th sample (8 m) in memory: an 8 m tile's own, a 1 m tile's taken from its full
/// heights as it's read. The full 1 m heights of 1 m tiles near the camera load on worker threads when asked for and drop out again
/// when they're far away. A sample on an edge two tiles share always comes from the same one of them (Locate), so meshes built on
/// either side of the edge agree exactly, whichever detail either is.
public sealed class TerrainSource
{
    public const int CoarseStride = 8;
    private const int MaxFull = 40;

    public sealed class Tile
    {
        /// Its place relative to the origin (the route's tile less Origin).
        public required Editor.Tile Id { get; init; }
        public required TileDetail Detail { get; init; }
        /// Every CoarseStride-th sample, rows north to south.
        public required float[] Coarse { get; init; }
        public required float MinHeight { get; init; }
        public required float MaxHeight { get; init; }
        /// The full 1 m heights (a 1 m tile's, while loaded), rows north to south.
        public volatile float[]? Full;
        public Task? Loading;
        public long Used;
    }

    public int Quads { get; } = (int)Tiles.Size;
    public int Samples => Quads + 1;
    public int CoarseSamples => Quads / CoarseStride + 1;
    public float Spacing { get; } = 1f;

    /// The route's tile that's (0, 0) here.
    public Editor.Tile Origin { get; }

    // (Swapped whole when tiles come or go, so the worker threads building patches always read a consistent set.)
    private volatile Dictionary<Editor.Tile, Tile> _tiles = [];
    private volatile HashSet<Editor.Tile> _built = [];
    private readonly ConcurrentQueue<(Tile Tile, float[] Heights)> _loaded = new();
    private readonly List<(int X0, int Z0, int X1, int Z1)> _changes = [];
    private long _clock;

    public IReadOnlyDictionary<Editor.Tile, Tile> TilesHeld => _tiles;
    public IReadOnlySet<Editor.Tile> Built => _built;

    /// Goes up whenever a tile comes or goes.
    public int Version { get; private set; }

    private TerrainSource(Editor.Tile origin) => Origin = origin;

    /// The source for the tiles downloaded, its origin the tile nearest the middle of them; their heights read on worker threads.
    public static Task<TerrainSource> Open(IReadOnlyDictionary<Editor.Tile, TileDetail> downloaded) => Task.Run(() =>
    {
        var origin = new Editor.Tile(0, 0);
        if (downloaded.Count > 0)
        {
            var (i, j) = (downloaded.Keys.Average(t => t.I), downloaded.Keys.Average(t => t.J));
            origin = downloaded.Keys.MinBy(t => (t.I - i) * (t.I - i) + (t.J - j) * (t.J - j));
        }

        var source = new TerrainSource(origin);
        source.Sync(downloaded);
        return source;
    });

    /// Brings the tiles held in line with those downloaded: new ones read (on worker threads, waited for), gone ones let go, and
    /// both handed to the terrain to build the patches over them again (TakeTileChanges).
    public void Sync(IReadOnlyDictionary<Editor.Tile, TileDetail> downloaded)
    {
        var current = _tiles;
        var wanted = downloaded.Where(d => !current.TryGetValue(Local(d.Key), out var held) || held.Detail != d.Value).ToList();
        var gone = current.Keys.Where(k => !downloaded.ContainsKey(Route(k))).ToList();
        if (wanted.Count == 0 && gone.Count == 0)
            return;

        var read = new Tile?[wanted.Count];
        Parallel.For(0, wanted.Count, n =>
        {
            var (tile, detail) = wanted[n];
            try
            {
                read[n] = Read(Local(tile), detail, TileFiles.FolderOf(tile), out _);
            }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                Log.Warn($"Terrain: {TileFiles.NameOf(tile)} unreadable ({e.Message})");
            }
        });

        var tiles = new Dictionary<Editor.Tile, Tile>(current);
        foreach (var key in gone)
            tiles.Remove(key);
        foreach (var tile in read)
            if (tile is not null)
                tiles[tile.Id] = tile;

        lock (_changes)
            foreach (var id in gone.Concat(read.OfType<Tile>().Select(t => t.Id)))
                _changes.Add((id.I * Quads, -(id.J + 1) * Quads, (id.I + 1) * Quads, -id.J * Quads));
        _built = [.. tiles.Keys];
        _tiles = tiles;
        Version++;
    }

    private Editor.Tile Local(Editor.Tile route) => new(route.I - Origin.I, route.J - Origin.J);
    private Editor.Tile Route(Editor.Tile local) => new(local.I + Origin.I, local.J + Origin.J);

    /// A tile's heights from its Heights.bin, as a tile (its coarse copy), and the full heights read (rows north to south) for a 1 m tile.
    private Tile Read(Editor.Tile id, TileDetail detail, string folder, out float[] full)
    {
        using var file = File.OpenRead(Path.Combine(folder, "Heights.bin"));
        using var inflate = new ZLibStream(file, CompressionMode.Decompress);
        using var r = new BinaryReader(inflate);
        if (!r.ReadBytes(4).AsSpan().SequenceEqual("HBH1"u8))
            throw new InvalidDataException("not a heights file");
        var samples = r.ReadInt32();
        r.ReadSingle();
        if (samples != TileFiles.SamplesOf(detail))
            throw new InvalidDataException($"{samples} samples, not {TileFiles.SamplesOf(detail)}");

        // (Stored south to north; held north to south, as the samples run.)
        var bytes = r.ReadBytes(samples * samples * 4);
        if (bytes.Length != samples * samples * 4)
            throw new InvalidDataException("cut short");
        var stored = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(bytes);
        full = new float[samples * samples];
        for (var row = 0; row < samples; row++)
            stored.Slice((samples - 1 - row) * samples, samples).CopyTo(full.AsSpan(row * samples, samples));

        var cs = CoarseSamples;
        var step = detail == TileDetail.Fine ? CoarseStride : 1;
        var coarse = new float[cs * cs];
        var (min, max) = (float.MaxValue, float.MinValue);
        for (var z = 0; z < cs; z++)
            for (var x = 0; x < cs; x++)
                coarse[z * cs + x] = full[z * step * samples + x * step];
        foreach (var h in full)
            (min, max) = (MathF.Min(min, h), MathF.Max(max, h));

        var tile = new Tile { Id = id, Detail = detail, Coarse = coarse, MinHeight = min, MaxHeight = max };
        if (detail != TileDetail.Fine)
            full = [];
        return tile;
    }

    /// The sample rectangles of the tiles that have come or gone since last asked, for the terrain to build the patches over them
    /// again.
    public List<(int X0, int Z0, int X1, int Z1)> TakeTileChanges()
    {
        lock (_changes)
        {
            var changes = _changes.ToList();
            _changes.Clear();
            return changes;
        }
    }

    // --- Full heights near the camera. ---

    /// Asks for the full heights of every 1 m tile within radius metres of (x, z), or of (aheadX, aheadZ) where the camera's heading,
    /// nearest the camera first, and lets the others go once more than MaxFull are held. Main thread, once a frame.
    public void Want(double x, double z, double aheadX, double aheadZ, double radius)
    {
        _clock++;
        while (_loaded.TryDequeue(out var done))
        {
            done.Tile.Full = done.Heights;
            done.Tile.Loading = null;
        }

        var size = Quads * Spacing;
        double DistanceTo(Tile tile, double px, double pz)
        {
            var x0 = tile.Id.I * size;
            var z0 = -(tile.Id.J + 1) * size;
            var dx = Math.Max(0.0, Math.Max(x0 - px, px - (x0 + size)));
            var dz = Math.Max(0.0, Math.Max(z0 - pz, pz - (z0 + size)));
            return Math.Sqrt(dx * dx + dz * dz);
        }

        var tiles = _tiles;
        foreach (var tile in tiles.Values.Where(t => t.Detail == TileDetail.Fine && (DistanceTo(t, x, z) <= radius || DistanceTo(t, aheadX, aheadZ) <= radius))
                     .OrderBy(t => DistanceTo(t, x, z)))
        {
            tile.Used = _clock;
            if (tile.Full is not null || tile.Loading is not null)
                continue;
            var folder = TileFiles.FolderOf(Route(tile.Id));
            tile.Loading = Task.Run(() =>
            {
                try
                {
                    Read(tile.Id, tile.Detail, folder, out var full);
                    _loaded.Enqueue((tile, full));
                }
                catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
                {
                    Log.Warn($"Terrain: {TileFiles.NameOf(Route(tile.Id))} unreadable ({e.Message})");
                }
            });
        }

        var held = tiles.Values.Where(t => t.Full is not null).ToList();
        if (held.Count <= MaxFull)
            return;
        foreach (var tile in held.Where(t => t.Used != _clock).OrderBy(t => t.Used).Take(held.Count - MaxFull))
            tile.Full = null;
    }

    /// Whether every 1 m tile whose samples [gx0, gx1] x [gz0, gz1] touch has its full heights in memory. (An 8 m tile has no more
    /// than its coarse heights: it's always as ready as it will be, for the normals of a finer patch beside it.)
    public bool FullReady(int gx0, int gz0, int gx1, int gz1)
    {
        var tiles = _tiles;
        for (var k = FloorDiv(gz0, Quads); k <= FloorDiv(gz1, Quads); k++)
            for (var i = FloorDiv(gx0, Quads); i <= FloorDiv(gx1, Quads); i++)
                if (tiles.TryGetValue(new Editor.Tile(i, -k - 1), out var tile) && tile.Detail == TileDetail.Fine && tile.Full is null)
                    return false;
        return true;
    }

    /// Whether any 1 m tile lies inside the sample rectangle (more than touching its edge): the only ground drawn finer than 8 m.
    public bool AnyFine(int gx0, int gz0, int gx1, int gz1)
    {
        var tiles = _tiles;
        for (var k = FloorDiv(gz0, Quads); k <= FloorDiv(gz1 - 1, Quads); k++)
            for (var i = FloorDiv(gx0, Quads); i <= FloorDiv(gx1 - 1, Quads); i++)
                if (tiles.TryGetValue(new Editor.Tile(i, -k - 1), out var tile) && tile.Detail == TileDetail.Fine)
                    return true;
        return false;
    }

    /// Whether any built tile lies inside the sample rectangle (more than touching its edge).
    public bool AnyBuilt(int gx0, int gz0, int gx1, int gz1)
    {
        var built = _built;
        for (var k = FloorDiv(gz0, Quads); k <= FloorDiv(gz1 - 1, Quads); k++)
            for (var i = FloorDiv(gx0, Quads); i <= FloorDiv(gx1 - 1, Quads); i++)
                if (built.Contains(new Editor.Tile(i, -k - 1)))
                    return true;
        return false;
    }

    /// Lowest and highest ground in the sample rectangle, from the tiles' own ranges.
    public (float Min, float Max) HeightRange(int gx0, int gz0, int gx1, int gz1)
    {
        var (min, max) = (float.MaxValue, float.MinValue);
        var tiles = _tiles;
        for (var k = FloorDiv(gz0, Quads); k <= FloorDiv(gz1 - 1, Quads); k++)
            for (var i = FloorDiv(gx0, Quads); i <= FloorDiv(gx1 - 1, Quads); i++)
                if (tiles.TryGetValue(new Editor.Tile(i, -k - 1), out var tile))
                    (min, max) = (MathF.Min(min, tile.MinHeight), MathF.Max(max, tile.MaxHeight));
        return min <= max ? (min, max) : (0f, 0f);
    }

    // --- Sampling. ---

    public static int FloorDiv(int a, int b) => a >= 0 ? a / b : -((-a + b - 1) / b);

    /// The built tile a sample is read from, and where in it. The tile it falls in by floor division, or on a shared edge, the first
    /// built one of: the tile to the west, to the north, to the north-west. Which tile a sample's from never changes as tiles load.
    private bool Locate(HashSet<Editor.Tile> built, int gx, int gz, out Editor.Tile id, out int sx, out int sz)
    {
        var i = FloorDiv(gx, Quads);
        var k = FloorDiv(gz, Quads);
        sx = gx - i * Quads;
        sz = gz - k * Quads;
        if (built.Contains(id = new Editor.Tile(i, -k - 1)))
            return true;
        if (sx == 0 && built.Contains(id = new Editor.Tile(i - 1, -k - 1)))
        {
            sx = Quads;
            return true;
        }

        if (sz == 0 && built.Contains(id = new Editor.Tile(i, -k)))
        {
            sz = Quads;
            return true;
        }

        if (sx == 0 && sz == 0 && built.Contains(id = new Editor.Tile(i - 1, -k)))
        {
            (sx, sz) = (Quads, Quads);
            return true;
        }

        return false;
    }

    /// The height at a sample: exact from the full heights when they're loaded, or at a coarse sample; otherwise interpolated between
    /// coarse samples. False outside the built tiles.
    public bool TryHeight(int gx, int gz, out float height)
    {
        var tiles = _tiles;
        if (!Locate(_built, gx, gz, out var id, out var sx, out var sz) || !tiles.TryGetValue(id, out var tile))
        {
            height = 0f;
            return false;
        }

        if (tile.Full is { } full)
        {
            height = full[sz * Samples + sx];
            return true;
        }

        var cs = CoarseSamples;
        var fx = sx / (float)CoarseStride;
        var fz = sz / (float)CoarseStride;
        var x0 = Math.Min((int)fx, cs - 2);
        var z0 = Math.Min((int)fz, cs - 2);
        var tx = fx - x0;
        var tz = fz - z0;
        var c = tile.Coarse;
        var top = c[z0 * cs + x0] + (c[z0 * cs + x0 + 1] - c[z0 * cs + x0]) * tx;
        var bottom = c[(z0 + 1) * cs + x0] + (c[(z0 + 1) * cs + x0 + 1] - c[(z0 + 1) * cs + x0]) * tx;
        height = top + (bottom - top) * tz;
        return true;
    }

    /// The ground height under a point in world metres (x east, z south), interpolated; false outside the tiles.
    public bool TryHeightAt(double x, double z, out float height)
    {
        height = 0f;
        if (!TryHeight((int)Math.Floor(x / Spacing), (int)Math.Floor(z / Spacing), out _))
            return false;
        height = HeightAt(x, z);
        return true;
    }

    /// The ground height under a point in world metres (x east, z south), interpolated; 0 outside the tiles.
    public float HeightAt(double x, double z)
    {
        var fx = x / Spacing;
        var fz = z / Spacing;
        var gx = (int)Math.Floor(fx);
        var gz = (int)Math.Floor(fz);
        var tx = (float)(fx - gx);
        var tz = (float)(fz - gz);
        if (!TryHeight(gx, gz, out var a))
            return 0f;
        if (!TryHeight(gx + 1, gz, out var b)) b = a;
        if (!TryHeight(gx, gz + 1, out var c)) c = a;
        if (!TryHeight(gx + 1, gz + 1, out var d)) d = a;
        var top = a + (b - a) * tx;
        var bottom = c + (d - c) * tx;
        return top + (bottom - top) * tz;
    }

    /// Grass, everywhere, until the land cover's downloaded with the tiles: its colour (linear; alpha, how much is tree canopy) and
    /// how much of each ground texture (grass, bare earth, water).
    private static readonly float4 GrassCover = new(0.078f, 0.100f, 0.044f, 0f);
    private static readonly float4 GrassMaterials = new(1f, 0f, 0f, 0f);

    public (float4 Cover, float4 Materials) Ground(int gx, int gz, float radius) =>
        Locate(_built, gx, gz, out _, out _, out _) ? (GrassCover, GrassMaterials) : default;
}
