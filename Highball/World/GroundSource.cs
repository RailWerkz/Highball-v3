using System.Collections.Concurrent;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text.Json;
using Brutal.StbApi;
using RailWerkz.Core.Logging;

namespace Highball.World;

/// The route's ground as it's drawn: every built tile (Terrain/I_J) as a coarse copy (every CoarseStride samples) out to the camera's
/// reach, and at its full samples near the camera, read on worker threads as the camera comes near and let go as it leaves. Once the
/// track's ready (Use) it's the ground as the track shapes it (cuttings, embankments, bridge ends: the tiles as built plus the
/// track's change, TrackStore), with the finer ground round the bridge ends (DetailRegions); until then, the ground as built.
///
/// The global sample grid: gx east and gz south from the plane's origin, Spacing metres apart; tile (I, J) has gx from I * Quads to
/// (I + 1) * Quads and gz from -(J + 1) * Quads to -J * Quads (its rows north to south). From v2's TerrainSource.
public sealed class GroundSource : IGroundHeights
{
    public const int CoarseStride = 8;

    /// The most tiles held at their full samples; the least recently wanted go past it.
    private const int MaxFull = 24;

    private sealed class Tile
    {
        public required CellId Id { get; init; }
        public float MinHeight, MaxHeight;
        public int CoverCells;
        public volatile float[]? Coarse;
        public volatile float[]? Full;
        /// What the heights held were read for: the track's store they're shaped by (null: the ground as built).
        public TrackStore? CoarseOf, FullOf;
        public bool LoadingCoarse, LoadingFull;
        /// Goes up each time the track's rebuilt over it, so heights read before that are let go when they come.
        public int Shaping;
        public long Used;
        public required Lazy<byte[]> Cover { get; init; }
    }

    private sealed record TileInfo(int Samples, double Spacing, int CoverCells, float MinHeight, float MaxHeight);

    private readonly string _folder;
    private readonly Highball.Track.TerrainTiles _raw;
    private readonly Dictionary<CellId, Tile> _tiles = [];
    private readonly ConcurrentQueue<(Tile Tile, float[] Heights, bool Full, TrackStore? Of, int Shaping)> _loaded = new();
    private readonly List<(int X0, int Z0, int X1, int Z1)> _changes = [];
    private readonly Dictionary<CellId, float[]> _sculpt = [];
    private long _clock;

    private TrackStore? _track;
    private Dictionary<(int, int), int> _detailSubs = [];
    private readonly ConcurrentDictionary<NetworkLines.DetailRegion, Lazy<float[]?>> _details = new();
    private bool _detailsIn;

    public int Samples { get; }
    public int Quads { get; }
    public float Spacing { get; }
    public IReadOnlySet<CellId> Built { get; }

    /// Goes up whenever any of the ground changes (a tile come in or gone, the track's arrived), for what's laid on it.
    public int Version { get; private set; }

    /// A height for where there's no ground (tiles never built): the middle of what's in, so what's over a gap lies about level with
    /// the land round it.
    public float Fallback { get; private set; }

    public GroundSource(string routeFolder, IEnumerable<TerrainEdit> edits)
    {
        _folder = Path.Combine(routeFolder, "Terrain");
        _raw = new Highball.Track.TerrainTiles(routeFolder);
        Built = _raw.Tiles;
        Samples = Math.Max(_raw.Samples, 2);
        Quads = Samples - 1;
        Spacing = _raw.Spacing;
        foreach (var id in Built)
        {
            var dir = Path.Combine(_folder, id.ToString());
            var info = JsonSerializer.Deserialize<TileInfo>(File.ReadAllText(Path.Combine(dir, "Tile.json")))!;
            _tiles[id] = new Tile
            {
                Id = id, MinHeight = info.MinHeight, MaxHeight = info.MaxHeight, CoverCells = info.CoverCells,
                Cover = new Lazy<byte[]>(() => ReadCover(Path.Combine(dir, "Cover.png"), info.CoverCells)),
            };
        }

        foreach (var edit in edits)
            if (Sculpt(edit.Data, Samples * Samples) is { } offsets)
                _sculpt[edit.Tile] = offsets;
    }

    private static byte[] ReadCover(string path, int cells)
    {
        try
        {
            using var image = Stb.Load(path, 1);
            return image.AsSpan().ToArray();
        }
        catch (Exception e)
        {
            Log.Warn($"Terrain cover {path}: {e.Message}");
            return new byte[Math.Max(cells, 1) * Math.Max(cells, 1)];
        }
    }

    /// A tile's hand sculpting: an offset per sample (v2's Edits.bin.gz); null if it's not one a sample.
    private static float[]? Sculpt(byte[] data, int samples)
    {
        using var input = new GZipStream(new MemoryStream(data), CompressionMode.Decompress);
        using var output = new MemoryStream();
        input.CopyTo(output);
        var offsets = MemoryMarshal.Cast<byte, float>(output.GetBuffer().AsSpan(0, (int)output.Length)).ToArray();
        return offsets.Length == samples ? offsets : null;
    }

    /// Every CoarseStride-th sample of a tile's heights, each way.
    public static float[] Coarsen(float[] heights, int samples)
    {
        var n = (samples - 1) / CoarseStride + 1;
        var coarse = new float[n * n];
        for (var z = 0; z < n; z++)
            for (var x = 0; x < n; x++)
                coarse[z * n + x] = heights[z * CoarseStride * samples + x * CoarseStride];
        return coarse;
    }

    private int CoarseSamples => Quads / CoarseStride + 1;

    /// The middle of the built tiles, for a camera with nowhere better to start.
    public (double East, double North)? Middle()
    {
        if (Built.Count == 0)
            return null;
        var size = Quads * Spacing;
        return ((Built.Average(t => t.I) + 0.5) * size, (Built.Average(t => t.J) + 0.5) * size);
    }

    public bool IsBuilt(double east, double north)
    {
        var size = Quads * (double)Spacing;
        return Built.Contains(new CellId((int)Math.Floor(east / size), (int)Math.Floor(north / size)));
    }

    // --- The track. ---

    /// From now on the ground's the track's: every tile's read again, shaped.
    public void Use(TrackStore track)
    {
        _track = track;
        _detailSubs = track.Details.ToDictionary(r => (r.Cx, r.Cz), r => r.Sub);
        _details.Clear();
        _detailsIn = false;
        foreach (var tile in _tiles.Values)
            if (track.Coarse(tile.Id) is { } coarse)
            {
                tile.Coarse = coarse;
                tile.CoarseOf = track;
                (tile.MinHeight, tile.MaxHeight) = (MathF.Min(tile.MinHeight, coarse.Min()), MathF.Max(tile.MaxHeight, coarse.Max()));
            }

        ChangedAll();
    }

    /// The track rebuilt round an edit (TrackWork.Change): those tiles' ground taken again (the coarse copy at once, the full samples
    /// once they're read; till then, what was), and those regions of finer ground.
    public void Refresh(IEnumerable<CellId> tiles, IEnumerable<NetworkLines.DetailRegion> regions)
    {
        if (_track is not { } track)
            return;
        foreach (var id in tiles)
        {
            if (!_tiles.TryGetValue(id, out var tile))
                continue;
            tile.Shaping++;
            if (track.Coarse(id) is { } coarse)
            {
                (tile.Coarse, tile.CoarseOf) = (coarse, track);
                (tile.MinHeight, tile.MaxHeight) = (MathF.Min(tile.MinHeight, coarse.Min()), MathF.Max(tile.MaxHeight, coarse.Max()));
            }

            if (tile.Full is not null || tile.LoadingFull)
            {
                tile.LoadingFull = true;
                var shaping = tile.Shaping;
                Task.Run(() => Read(tile, track, true, shaping));
            }

            _changes.Add(RectOf(id));
        }

        _detailSubs = track.Details.ToDictionary(r => (r.Cx, r.Cz), r => r.Sub);
        foreach (var region in regions)
        {
            _details.TryRemove(region, out _);
            _changes.Add((region.Gx0, region.Gz0, region.Gx1, region.Gz1));
        }
    }

    /// The finer ground round the bridge ends has come in: the ground at the full samples round them is drawn again with it.
    public void DetailsArrived()
    {
        if (_detailsIn || _track is null)
            return;
        _detailsIn = true;
        _details.Clear();
        foreach (var region in _track.Details)
            _changes.Add((region.Gx0, region.Gz0, region.Gx1, region.Gz1));
    }

    private void ChangedAll()
    {
        foreach (var id in Built)
            _changes.Add(RectOf(id));
    }

    private (int X0, int Z0, int X1, int Z1) RectOf(CellId id) => (id.I * Quads, -(id.J + 1) * Quads, (id.I + 1) * Quads, -id.J * Quads);

    /// The sample rectangles whose ground has changed since last asked (a tile come in or gone, the track's arrived).
    public List<(int X0, int Z0, int X1, int Z1)> TakeChanges()
    {
        var changes = new List<(int, int, int, int)>(_changes);
        if (changes.Count > 0)
        {
            Version++;
            var middles = _tiles.Values.Where(t => t.Coarse is not null).Select(t => t.Coarse![t.Coarse.Length / 2]).Order().ToList();
            if (middles.Count > 0)
                Fallback = middles[middles.Count / 2];
        }

        _changes.Clear();
        return changes;
    }

    // --- Reading tiles round the camera. ---

    private double DistanceTo(CellId id, double x, double z)
    {
        var size = Quads * (double)Spacing;
        var (x0, z0) = (id.I * size, -(id.J + 1) * size);
        var dx = Math.Max(0.0, Math.Max(x0 - x, x - (x0 + size)));
        var dz = Math.Max(0.0, Math.Max(z0 - z, z - (z0 + size)));
        return Math.Sqrt(dx * dx + dz * dz);
    }

    /// Asks for the coarse copy of every built tile within reach of (x, z) (world metres, x east, z south) and the full samples of
    /// those within full, nearest first, and lets the full samples furthest go once more than MaxFull are held. Main thread, a frame.
    public void Want(double x, double z, double reach, double full)
    {
        _clock++;
        while (_loaded.TryDequeue(out var done))
        {
            // (Read before the track was rebuilt over it: a full read's been asked for again since.)
            if (done.Shaping != done.Tile.Shaping)
            {
                done.Tile.LoadingCoarse &= done.Full;
                continue;
            }

            if (done.Full)
            {
                done.Tile.LoadingFull = false;
                if (done.Of != _track)
                    continue;
                done.Tile.Full = done.Heights;
                done.Tile.FullOf = done.Of;
            }
            else
            {
                done.Tile.LoadingCoarse = false;
                if (done.Of != _track || done.Tile.CoarseOf == _track && done.Tile.Coarse is not null)
                    continue;
                done.Tile.Coarse = done.Heights;
                done.Tile.CoarseOf = done.Of;
            }

            _changes.Add(RectOf(done.Tile.Id));
        }

        var track = _track;
        var loads = 0;
        foreach (var tile in _tiles.Values.Where(t => DistanceTo(t.Id, x, z) <= reach).OrderBy(t => DistanceTo(t.Id, x, z)))
        {
            var near = DistanceTo(tile.Id, x, z) <= full;
            if (near)
                tile.Used = _clock;
            if (loads >= 6)
                continue;
            if ((tile.Coarse is null || tile.CoarseOf != track) && !tile.LoadingCoarse && !(near && (tile.Full is null || tile.FullOf != track)))
            {
                tile.LoadingCoarse = true;
                loads++;
                var shaping = tile.Shaping;
                Task.Run(() => Read(tile, track, false, shaping));
            }
            else if (near && (tile.Full is null || tile.FullOf != track) && !tile.LoadingFull)
            {
                tile.LoadingFull = true;
                loads++;
                var shaping = tile.Shaping;
                Task.Run(() => Read(tile, track, true, shaping));
            }
        }

        var held = _tiles.Values.Where(t => t.Full is not null).ToList();
        if (held.Count > MaxFull)
            foreach (var tile in held.Where(t => t.Used != _clock).OrderBy(t => t.Used).Take(held.Count - MaxFull))
            {
                tile.Full = null;
                _changes.Add(RectOf(tile.Id));
            }
    }

    /// Reads a tile's ground (a worker): as built, the track's change on top, the hand sculpting on that; whole, or its coarse copy.
    private void Read(Tile tile, TrackStore? track, bool full, int shaping)
    {
        try
        {
            var heights = _raw.Load(tile.Id);
            if (track?.Shaped(tile.Id) is { } change)
                for (var k = 0; k < heights.Length; k++)
                    heights[k] += change[k];
            // (The track's change already has the sculpting in it.)
            else if (_sculpt.TryGetValue(tile.Id, out var offsets))
                for (var k = 0; k < heights.Length; k++)
                    heights[k] += offsets[k];
            if (full)
                _loaded.Enqueue((tile, heights, true, track, shaping));
            // (Shaped, its coarse copy's in the store.)
            if (track?.Coarse(tile.Id) is null)
                _loaded.Enqueue((tile, Coarsen(heights, Samples), false, track, shaping));
            _ = tile.Cover.Value;
        }
        catch (Exception e)
        {
            Log.Warn($"Terrain: tile {tile.Id} unreadable ({e.Message})");
        }
    }

    /// Whether every built tile the samples [gx0, gx1] x [gz0, gz1] touch has its full samples in (as they're to be drawn now).
    public bool FullReady(int gx0, int gz0, int gx1, int gz1) => Ready(gx0, gz0, gx1, gz1, t => t.Full is not null && t.FullOf == _track);

    /// Whether every built tile they touch has its coarse copy in.
    public bool CoarseReady(int gx0, int gz0, int gx1, int gz1) =>
        Ready(gx0, gz0, gx1, gz1, t => t.Coarse is not null && (t.CoarseOf == _track || t.Full is not null && t.FullOf == _track));

    private bool Ready(int gx0, int gz0, int gx1, int gz1, Func<Tile, bool> ready)
    {
        for (var k = FloorDiv(gz0, Quads); k <= FloorDiv(gz1, Quads); k++)
            for (var i = FloorDiv(gx0, Quads); i <= FloorDiv(gx1, Quads); i++)
                if (_tiles.TryGetValue(new CellId(i, -k - 1), out var tile) && !ready(tile))
                    return false;
        return true;
    }

    /// Whether any built tile lies inside the sample rectangle (more than touching its edge).
    public bool AnyBuilt(int gx0, int gz0, int gx1, int gz1)
    {
        for (var k = FloorDiv(gz0, Quads); k <= FloorDiv(gz1 - 1, Quads); k++)
            for (var i = FloorDiv(gx0, Quads); i <= FloorDiv(gx1 - 1, Quads); i++)
                if (Built.Contains(new CellId(i, -k - 1)))
                    return true;
        return false;
    }

    /// Lowest and highest ground in the sample rectangle, from the tiles' own ranges.
    public (float Min, float Max) HeightRange(int gx0, int gz0, int gx1, int gz1)
    {
        var (min, max) = (float.MaxValue, float.MinValue);
        for (var k = FloorDiv(gz0, Quads); k <= FloorDiv(gz1 - 1, Quads); k++)
            for (var i = FloorDiv(gx0, Quads); i <= FloorDiv(gx1 - 1, Quads); i++)
                if (_tiles.TryGetValue(new CellId(i, -k - 1), out var tile))
                    (min, max) = (MathF.Min(min, tile.MinHeight), MathF.Max(max, tile.MaxHeight));
        return min <= max ? (min, max) : (0f, 0f);
    }

    // --- Sampling. ---

    public static int FloorDiv(int a, int b) => a >= 0 ? a / b : -((-a + b - 1) / b);

    /// The built tile a sample is read from, and where in it: the tile it falls in by floor division, or on a shared edge, the first
    /// built one of the tile to the west, to the north, to the north-west.
    public static bool Locate(IReadOnlySet<CellId> built, int quads, int gx, int gz, out CellId id, out int sx, out int sz)
    {
        var i = FloorDiv(gx, quads);
        var k = FloorDiv(gz, quads);
        sx = gx - i * quads;
        sz = gz - k * quads;
        if (built.Contains(id = new CellId(i, -k - 1)))
            return true;
        if (sx == 0 && built.Contains(id = new CellId(i - 1, -k - 1)))
        {
            sx = quads;
            return true;
        }

        if (sz == 0 && built.Contains(id = new CellId(i, -k)))
        {
            sz = quads;
            return true;
        }

        if (sx == 0 && sz == 0 && built.Contains(id = new CellId(i - 1, -k)))
        {
            (sx, sz) = (quads, quads);
            return true;
        }

        return false;
    }

    /// The height at a sample: exact from the full samples when they're in, or at a coarse sample; otherwise between the coarse
    /// samples. False outside the built tiles, or where nothing of the tile's in yet.
    public bool TryHeight(int gx, int gz, out float height)
    {
        height = 0f;
        if (!Locate(Built, Quads, gx, gz, out var id, out var sx, out var sz))
            return false;
        var tile = _tiles[id];
        if (tile.Full is { } full)
        {
            height = full[sz * Samples + sx];
            return true;
        }

        if (tile.Coarse is not { } c)
            return false;
        var cs = CoarseSamples;
        var (fx, fz) = (sx / (float)CoarseStride, sz / (float)CoarseStride);
        var (x0, z0) = (Math.Min((int)fx, cs - 2), Math.Min((int)fz, cs - 2));
        var (tx, tz) = (fx - x0, fz - z0);
        var top = c[z0 * cs + x0] + (c[z0 * cs + x0 + 1] - c[z0 * cs + x0]) * tx;
        var bottom = c[(z0 + 1) * cs + x0] + (c[(z0 + 1) * cs + x0 + 1] - c[(z0 + 1) * cs + x0]) * tx;
        height = top + (bottom - top) * tz;
        return true;
    }

    /// The ground height under a point in world metres (x east, z south), between the samples; NaN where none's in.
    public float HeightAt(double x, double z)
    {
        var h = Bilinear(this, x, z);
        return h;
    }

    /// Between a ground's samples at (x, z); NaN off it.
    public static float Bilinear(IGroundHeights ground, double x, double z)
    {
        var (fx, fz) = (x / ground.Spacing, z / ground.Spacing);
        var (gx, gz) = ((int)Math.Floor(fx), (int)Math.Floor(fz));
        var (tx, tz) = ((float)(fx - gx), (float)(fz - gz));
        if (!ground.TryHeight(gx, gz, out var a))
            return float.NaN;
        if (!ground.TryHeight(gx + 1, gz, out var b)) b = a;
        if (!ground.TryHeight(gx, gz + 1, out var c)) c = a;
        if (!ground.TryHeight(gx + 1, gz + 1, out var d)) d = a;
        var top = a + (b - a) * tx;
        var bottom = c + (d - c) * tx;
        return top + (bottom - top) * tz;
    }

    // --- The finer ground round the bridge ends (NetworkLines.DetailRegion). ---

    public IReadOnlyList<NetworkLines.DetailRegion> DetailRegions => _detailsIn ? _track!.Details : [];

    /// How much finer the detail cell at a cell of the grid is (0: none).
    public int DetailSubAt(int cx, int cz) => _detailsIn ? _detailSubs.GetValueOrDefault((cx, cz)) : 0;

    /// A detail region's ground (CellQuads times its Sub, plus one, a side, from its Gx0, Gz0), shaped to the lines, without the hand
    /// sculpting (EditAt, added where it's drawn).
    public float[]? DetailHeights(NetworkLines.DetailRegion region, out int samples)
    {
        samples = NetworkLines.CellQuads * region.Sub + 1;
        var track = _track;
        return track is null ? null : _details.GetOrAdd(region, r => new Lazy<float[]?>(() => track.Detail(r))).Value;
    }

    /// The hand sculpting's offset at a sample (0 where there's none).
    public float EditAt(int gx, int gz) =>
        Locate(Built, Quads, gx, gz, out var id, out var sx, out var sz) && _sculpt.TryGetValue(id, out var offsets) ? offsets[sz * Samples + sx] : 0f;

    // --- What the ground's covered with. ---

    /// The WorldCover classes around a sample, averaged over a square radius metres across: the ground colour (and how much of it is
    /// forest), and how much of each ground texture it calls for (grass, bare earth, water).
    public (float4 Cover, float4 Materials) Ground(int gx, int gz, float radius)
    {
        if (!Locate(Built, Quads, gx, gz, out _, out _, out _))
            return default;

        var x = gx * Spacing;
        var z = gz * Spacing;
        x += WarpLarge * (ValueNoise(x / 140f, z / 140f) * 2f - 1f) + WarpSmall * (ValueNoise(x / 35f + 17.3f, z / 35f) * 2f - 1f);
        z += WarpLarge * (ValueNoise(x / 140f + 41.7f, z / 140f + 9.1f) * 2f - 1f) + WarpSmall * (ValueNoise(x / 35f, z / 35f + 63.2f) * 2f - 1f);

        var (localCover, localMaterials) = Blend(x, z, MathF.Max(radius, LocalRadius), 3);
        var (regionalCover, regionalMaterials) = Blend(x, z, MathF.Max(radius, RegionalRadius), 2);
        return (localCover + (regionalCover - localCover) * RegionalShare, localMaterials + (regionalMaterials - localMaterials) * RegionalShare);
    }

    // How the land cover is blended into the ground: biomes rather than the 10 m cells it comes in. Each class's
    // patch is softened over LocalRadius, its edges pushed about by noise so they wander instead of stepping, and the
    // result is drawn part way to the average over RegionalRadius, so a town or a stretch of farmland reads as one place.
    private const float LocalRadius = 26f;
    private const float RegionalRadius = 160f;
    private const float RegionalShare = 0.35f;
    private const float WarpLarge = 22f;
    private const float WarpSmall = 7f;

    /// Tent-weighted averages of the cover's colour and textures around (x, z) world metres, over (2n + 1)^2 points
    /// out to radius, read across tile edges; points off the built tiles don't count.
    private (float4 Cover, float4 Materials) Blend(float x, float z, float radius, int n)
    {
        var cover = default(float4);
        var materials = default(float4);
        var weights = 0f;
        Tile? last = null;
        for (var j = -n; j <= n; j++)
            for (var i = -n; i <= n; i++)
            {
                var u = (float)i / n;
                var v = (float)j / n;
                var w = MathF.Max(0f, 1f - MathF.Sqrt(u * u + v * v) * 0.8f);
                if (w <= 0f || CoverAt(x + u * radius, z + v * radius, ref last) is not { } c)
                    continue;
                cover += Palette(c) * w;
                materials += MaterialsOf(c) * w;
                weights += w;
            }

        return weights > 0f ? (cover / weights, materials / weights) : default;
    }

    /// The cover class of the cell under a point, from whichever tile it's in; last is the tile the previous point fell in, tried
    /// first.
    private byte? CoverAt(float x, float z, ref Tile? last)
    {
        var tile = last;
        var size = Quads * Spacing;
        var (i, k) = ((int)MathF.Floor(x / size), (int)MathF.Floor(z / size));
        if (tile is null || tile.Id.I != i || tile.Id.J != -k - 1)
        {
            if (!_tiles.TryGetValue(new CellId(i, -k - 1), out tile))
                return null;
            last = tile;
        }

        var cells = tile.CoverCells;
        var cellSize = size / cells;
        var cx = Math.Clamp((int)MathF.Floor((x - i * size) / cellSize), 0, cells - 1);
        var cz = Math.Clamp((int)MathF.Floor((z - k * size) / cellSize), 0, cells - 1);
        var cover = tile.Cover.Value;
        return cover.Length >= cells * cells ? cover[cz * cells + cx] : null;
    }

    /// Smooth value noise in 0..1, for warping the cover's edges.
    private static float ValueNoise(float x, float z)
    {
        var x0 = MathF.Floor(x);
        var z0 = MathF.Floor(z);
        var tx = x - x0;
        var tz = z - z0;
        tx = tx * tx * (3f - 2f * tx);
        tz = tz * tz * (3f - 2f * tz);
        var ix = (int)x0;
        var iz = (int)z0;
        float H(int a, int b)
        {
            var h = (uint)(a * 374761393 + b * 668265263);
            h = (h ^ (h >> 13)) * 1274126177u;
            return (h ^ (h >> 16)) / (float)uint.MaxValue;
        }

        var top = H(ix, iz) + (H(ix + 1, iz) - H(ix, iz)) * tx;
        var bottom = H(ix, iz + 1) + (H(ix + 1, iz + 1) - H(ix, iz + 1)) * tx;
        return top + (bottom - top) * tz;
    }

    /// Each class's ground texture: x grass (and the forest floor), y bare earth, z water.
    private static float4 MaterialsOf(byte cover) => cover switch
    {
        50 => new float4(0.35f, 0.65f, 0f, 0f), // built-up: yards and verges between the hard ground
        60 or 70 => new float4(0f, 1f, 0f, 0f),
        80 => new float4(0f, 0f, 1f, 0f),
        _ => new float4(1f, 0f, 0f, 0f),
    };

    /// Linear albedo for each ESA WorldCover class; alpha is how much of it is tree canopy.
    private static float4 Palette(byte cover) => cover switch
    {
        10 => new float4(0.040f, 0.062f, 0.026f, 1f),   // tree cover
        20 => new float4(0.072f, 0.082f, 0.044f, 0.3f), // shrubland
        30 => new float4(0.078f, 0.100f, 0.044f, 0f),   // grassland
        40 => new float4(0.100f, 0.100f, 0.054f, 0f),   // cropland
        50 => new float4(0.062f, 0.074f, 0.048f, 0.2f), // built-up: roofs and roads among lawns and street trees
        60 => new float4(0.110f, 0.100f, 0.082f, 0f),   // bare
        70 => new float4(0.700f, 0.720f, 0.750f, 0f),   // snow and ice
        80 => new float4(0.015f, 0.030f, 0.040f, 0f),   // water
        90 => new float4(0.050f, 0.074f, 0.040f, 0.2f), // wetland
        95 => new float4(0.032f, 0.058f, 0.030f, 0.8f), // mangroves
        100 => new float4(0.090f, 0.095f, 0.060f, 0f),  // moss and lichen
        _ => new float4(0.078f, 0.100f, 0.044f, 0f),
    };
}
