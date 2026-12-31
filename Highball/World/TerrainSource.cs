using System.Collections.Concurrent;
using RailWerkz.Core.IO;
using RailWerkz.Core.Logging;

namespace Highball.World;

/// The heights and land cover of the route's downloaded tiles (Content/Route/NorthAmerica/Tiles), addressed by global sample: 1 m apart, gx east
/// and gz south (minus north) from a tile corner chosen when it's opened (Origin), so the world's coordinates stay small enough for
/// floats wherever on the continent the tiles are. Tile (I, J), in the route's tiles, covers gx 2048 (I - Origin.I) to 2048 (I + 1 -
/// Origin.I) and gz -2048 (J + 1 - Origin.J) to -2048 (J - Origin.J), its rows running north to south.
///
/// Streamed, in three tiers. Every downloaded tile is known (from the tiles' index: its detail, its lowest and highest ground), which
/// is all that's needed to decide where the terrain is and how it's divided. The tiles within the view's reach of the camera (or of
/// where it's heading) are read on the tile streamer's workers, nearest first and those ahead before those behind: their heights every
/// 8 m (Coarse.bin) and their land cover; a tile's splat is worked out once it and every tile round it are in, so it's worked out once.
/// The full 1 m heights of 1 m tiles near the camera load the same way and drop out when they're far away. Tiles well past the reach
/// are let go. A sample on an edge two tiles share always comes from the same one of them (Locate, over every tile known), so meshes
/// built on either side of the edge agree exactly, whichever detail either is, whatever's loaded.
public sealed class TerrainSource : IDisposable
{
    public const int CoarseStride = 8;
    private const int MaxFull = 40;

    /// The streamer's bands: coarse heights and cover first, then splats, then the guides and track (TrackGuides.Band,
    /// TrackNetwork.Band), then full heights.
    private const int CoarseBand = 0, SplatBand = 1, FullBand = 3;

    public sealed class TileData
    {
        /// Its place relative to the origin (the route's tile less Origin).
        public required Tile Id { get; init; }
        public required TileDetail Detail { get; init; }
        /// Every CoarseStride-th sample, rows north to south.
        public required float[] Coarse { get; init; }
        public required float MinHeight { get; init; }
        public required float MaxHeight { get; init; }
        /// The full 1 m heights (a 1 m tile's, while loaded), rows north to south.
        public volatile float[]? Full;
        /// Its land cover: a WorldCover class for each 8 m cell (CoverCells a side), rows north to south; null where it was downloaded
        /// without it (taken for grassland).
        public byte[]? Cover { get; init; }
        /// The ground's look worked out from the cover round it (Splat), for each 16 m cell (SplatCells a side), rows north to south,
        /// three words each: the ground's colour (linear, square-rooted, in RGB; how much is tree canopy in A), each a byte; then its
        /// materials, water and dryness (GroundMix.Pack).
        public volatile uint[]? Splat;
        public bool Splatting;
        public bool Loading;
        /// Its full heights couldn't be read: patches over it are built from its coarse heights instead of waiting.
        public bool FullFailed;
        public long Used;
        /// Goes up whenever its full heights come or go.
        public volatile int HeightsVersion;
        /// What's been edited over it in the editor (its paint, its heights shaped), if anything has.
        public volatile TileEdits? Edits;
        /// The retaining walls near it (SetRetaining), if there are any.
        public volatile WallLine[]? Walls;
        /// The curbs near it the ground's cut along (SetRoadCuts), if there are any.
        public volatile GroundCuts[]? Cuts;
    }

    /// The route's tiles' edits, read as the tiles are: one for as long as the game runs, whatever sources are opened over it.
    public static TileEditStore Edits { get; } = new();

    public int Quads { get; } = (int)Tiles.Size;

    /// Cells of land cover a tile has a side (8 m), and of its splat (16 m).
    public const int CoverCells = TileFiles.CoverCells;

    /// The land cover's class for water.
    public const byte WaterClass = 80;
    public const int SplatCells = 128;

    /// A splat cell's words.
    public const int SplatWords = 3;
    public int Samples => Quads + 1;
    public int CoarseSamples => Quads / CoarseStride + 1;
    public float Spacing { get; } = 1f;

    /// The route's tile that's (0, 0) here.
    public Tile Origin { get; }

    /// The workers every layer reads its tiles on, nearest the camera first.
    public TileStreamer Streamer { get; }

    // (Swapped whole when tiles come or go, so the worker threads building patches always read a consistent set.)
    private volatile Dictionary<Tile, TileFiles.TileEntry> _known = [];
    private volatile HashSet<Tile> _built = [];
    private volatile Dictionary<Tile, TileData> _tiles = [];

    // (Main thread.)
    private readonly HashSet<Tile> _wanted = [];
    private readonly HashSet<Tile> _loading = [];
    private (Tile Camera, Tile Ahead, int Reach)? _streamedAt;
    /// Tiles whose splat may now be ready to work out: those that have just come in, and those round them (main thread).
    private readonly HashSet<Tile> _splatsDue = [];

    /// The tiles holding full heights (main thread), so the cap on them isn't a look through every tile.
    private readonly HashSet<TileData> _full = [];

    /// The most tiles held in at once (their coarse heights, cover and splat, about 450 KB each): the nearest are kept when the view
    /// reaches further than this many.
    private const int MaxHeld = 3000;

    // (From the workers.)
    private readonly ConcurrentQueue<TileData> _arrived = new();
    private readonly ConcurrentQueue<Tile> _failed = new();

    /// Tiles whose coarse heights couldn't be read (main thread): not waited for, and read again only if they're downloaded again.
    private readonly HashSet<Tile> _unreadable = [];
    private readonly ConcurrentQueue<(Tile Tile, uint[] Splat)> _splatted = new();
    private readonly ConcurrentQueue<(TileData Tile, float[]? Heights)> _loaded = new();
    private readonly List<(int X0, int Z0, int X1, int Z1)> _changes = [];
    private long _clock;

    /// Where the streamer's priorities are measured from (the camera and where it's heading, sample metres here), and which way it
    /// faces (x, z): set each frame by Stream, read on the workers.
    private volatile float[] _focus = [0f, 0f, 0f, 0f, 0f, -1f];

    public IReadOnlyDictionary<Tile, TileData> TilesHeld => _tiles;
    public IReadOnlySet<Tile> Built => _built;

    /// Goes up whenever the tiles known change (downloaded, deleted).
    public int Version { get; private set; }

    /// Goes up whenever a tile's taken in or let go, or its splat's worked out.
    public int TilesVersion { get; private set; }

    /// Goes up whenever the ground changes: a tile's heights taken in or let go (what's drawn far, like the horizon, follows it).
    public int GroundVersion { get; private set; }

    private TerrainSource(Tile origin, Dictionary<Tile, TileFiles.TileEntry> known)
    {
        Origin = origin;
        Streamer = new TileStreamer(Priority);
        Know(known);
    }

    /// The source for the tiles downloaded (the tiles' index), its origin the tile nearest the middle of them. Nothing's read yet.
    public static Task<TerrainSource> Open(Dictionary<Tile, TileFiles.TileEntry> known) => Task.Run(() =>
    {
        var origin = new Tile(0, 0);
        if (known.Count > 0)
        {
            var (i, j) = (known.Keys.Average(t => t.I), known.Keys.Average(t => t.J));
            origin = known.Keys.MinBy(t => (t.I - i) * (t.I - i) + (t.J - j) * (t.J - j));
        }

        return new TerrainSource(origin, known);
    });

    /// The tiles known brought in line with those downloaded (main thread): a tile that's new, changed or gone is let go (read again
    /// if it's wanted), the splats round it worked out again, and the patches over it built again (TakeTileChanges). Those tiles given
    /// back (the route's).
    public List<Tile> Know(Dictionary<Tile, TileFiles.TileEntry> downloaded)
    {
        var known = downloaded.ToDictionary(d => Local(d.Key), d => d.Value);
        var current = _known;
        var changed = known.Where(k => !current.TryGetValue(k.Key, out var was) || was != k.Value).Select(k => k.Key)
            .Concat(current.Keys.Where(k => !known.ContainsKey(k))).ToList();
        if (changed.Count == 0 && current.Count == known.Count)
            return [];

        _known = known;
        _built = [.. known.Keys];
        var tiles = new Dictionary<Tile, TileData>(_tiles);
        foreach (var id in changed)
        {
            tiles.Remove(id);
            _unreadable.Remove(id);
            AddChange(id);
            for (var dj = -1; dj <= 1; dj++)
                for (var di = -1; di <= 1; di++)
                    if (tiles.TryGetValue(new Tile(id.I + di, id.J + dj), out var round))
                        round.Splat = null;
        }

        _tiles = tiles;
        _streamedAt = null;
        foreach (var id in changed)
            DueRound(id);
        Version++;
        TilesVersion++;
        GroundVersion++;
        return [.. changed.Select(Route)];
    }

    private Tile Local(Tile route) => new(route.I - Origin.I, route.J - Origin.J);

    /// The route's tile from one here.
    public Tile Route(Tile local) => new(local.I + Origin.I, local.J + Origin.J);

    /// The route's metres (x east, z south) from the world's (metres from the origin tile), and back.
    public (double X, double Z) ToRoute(double x, double z) => (x + Origin.I * Tiles.Size, z - Origin.J * Tiles.Size);

    public (double X, double Z) FromRoute((double X, double Z) p) => (p.X - Origin.I * Tiles.Size, p.Z + Origin.J * Tiles.Size);

    /// Where a ray from a place (world metres) the way given first meets the ground, if it does within reach: marched out in steps
    /// growing with the distance, then narrowed down between the last step above and the first below.
    public (double X, double Y, double Z)? RayToGround((double X, double Y, double Z) from, (double X, double Y, double Z) way, double reach)
    {
        var length = Math.Sqrt(way.X * way.X + way.Y * way.Y + way.Z * way.Z);
        var (dx, dy, dz) = (way.X / length, way.Y / length, way.Z / length);

        bool Below(double t)
        {
            var (x, z) = (from.X + dx * t, from.Z + dz * t);
            return TryHeightAt(x, z, out var ground) && from.Y + dy * t <= ground;
        }

        var (near, t) = (0.0, 0.5);
        while (t < reach)
        {
            if (Below(t))
            {
                for (var k = 0; k < 24; k++)
                {
                    var mid = (near + t) * 0.5;
                    if (Below(mid))
                        t = mid;
                    else
                        near = mid;
                }

                var (x, z) = (from.X + dx * t, from.Z + dz * t);
                return (x, HeightAt(x, z), z);
            }

            near = t;
            t += Math.Max(0.5, t * 0.01);
        }

        return null;
    }

    /// The ground under the trackbed at a place in the route's metres.
    public Func<double, double, double> GroundAtRoute() => (x, z) =>
    {
        var (wx, wz) = FromRoute((x, z));
        return GroundAt(wx, wz);
    };

    /// The ground under the trackbed at a place in the route's metres where it's in; nothing (NaN) where it isn't yet (so what's worked
    /// out from it waits for it rather than taking a guess).
    public Func<double, double, double> LoadedGroundAtRoute() => (x, z) =>
    {
        var (wx, wz) = FromRoute((x, z));
        return HasGround(wx, wz) ? GroundAt(wx, wz) : double.NaN;
    };

    private void AddChange(Tile id)
    {
        lock (_changes)
            _changes.Add((id.I * Quads, -(id.J + 1) * Quads, (id.I + 1) * Quads, -id.J * Quads));
        WallsChange(id.I * Quads, -(id.J + 1) * Quads, (id.I + 1) * Quads, -id.J * Quads);
    }

    /// The sample rectangles of the tiles that have come or gone since last asked, for the terrain to build the patches over them
    /// again.
    private static readonly List<(int X0, int Z0, int X1, int Z1)> NoChanges = [];

    public List<(int X0, int Z0, int X1, int Z1)> TakeTileChanges()
    {
        lock (_changes)
        {
            if (_changes.Count == 0)
                return NoChanges;
            var changes = _changes.ToList();
            _changes.Clear();
            return changes;
        }
    }

    // --- Streaming. ---

    /// A job's priority on the streamer (a route tile and its band): how far the tile is from the camera, or from where it's heading
    /// (whichever's nearer), half as far again behind the camera, and later bands after; null if it's no longer wanted.
    private double? Priority(Tile route, int band)
    {
        var id = Local(route);
        if (band == CoarseBand && !_wantedSnapshot.Contains(id))
            return null;
        // (A tile's splat or full heights, once it's been let go: its data's gone with it, and it's read again whole if it's wanted again.)
        if (band is SplatBand or FullBand && !_tiles.ContainsKey(id))
            return null;
        var f = _focus;
        var (x, z) = ((id.I + 0.5) * Quads * Spacing, -(id.J + 0.5) * Quads * Spacing);
        var (dx, dz) = (x - f[0], z - f[1]);
        var near = Math.Sqrt(dx * dx + dz * dz);
        var ahead = Math.Sqrt((x - f[2]) * (x - f[2]) + (z - f[3]) * (z - f[3]));
        var behind = dx * f[4] + dz * f[5] < 0.0 ? 0.5 : 0.0;
        return Math.Min(near * (1.0 + behind), ahead * 1.25) + band * 500.0;
    }

    private volatile HashSet<Tile> _wantedSnapshot = [];

    /// Once a frame, on the main thread, from the camera (x, z sample metres here), where it's heading, which way it faces, how far
    /// the view reaches and how far round it full heights are wanted: what's been read taken in; when the camera's moved into another
    /// tile (or the reach has changed), the tiles within reach asked for and those well past it let go; splats asked for where a tile
    /// and all round it are in; full heights asked for near the camera.
    public void Stream(double x, double z, double aheadX, double aheadZ, (double X, double Z) facing, double reach, double fullRadius)
    {
        _clock++;
        _focus = [(float)x, (float)z, (float)aheadX, (float)aheadZ, (float)facing.X, (float)facing.Z];
        var size = Quads * Spacing;

        // (What's been read: the coarse heights and cover of tiles still wanted taken in, splats set, full heights set.)
        var tiles = _tiles;
        Dictionary<Tile, TileData>? changed = null;
        var letGo = false;
        while (_arrived.TryDequeue(out var tile))
        {
            _loading.Remove(tile.Id);
            if (!_wanted.Contains(tile.Id) || !_known.ContainsKey(tile.Id) || tiles.ContainsKey(tile.Id))
                continue;
            tile.Walls = RetainingNear(tile.Id);
            tile.Cuts = CutsNear(tile.Id);
            (changed ??= new Dictionary<Tile, TileData>(tiles))[tile.Id] = tile;
            AddChange(tile.Id);
            DueRound(tile.Id);
        }

        while (_failed.TryDequeue(out var failed))
        {
            _loading.Remove(failed);
            _unreadable.Add(failed);
            DueRound(failed);
        }

        while (_splatted.TryDequeue(out var done))
            if ((changed ?? tiles).TryGetValue(done.Tile, out var tile))
            {
                tile.Splat = done.Splat;
                tile.Splatting = false;
                TilesVersion++;
            }

        while (_loaded.TryDequeue(out var done))
        {
            done.Tile.Loading = false;
            FullVersion++;
            if (done.Heights is null)
            {
                done.Tile.FullFailed = true;
                continue;
            }

            // (Not kept for a tile let go while they were read: nothing would ever let them go.)
            if (!(changed ?? tiles).TryGetValue(done.Tile.Id, out var held) || !ReferenceEquals(held, done.Tile))
                continue;
            done.Tile.Full = done.Heights;
            done.Tile.HeightsVersion++;
            _full.Add(done.Tile);
        }

        // (Where the camera is, and where it's heading: when either's in another tile, or the reach changes, what's wanted chosen again.)
        var ring = (int)Math.Ceiling(Math.Min(reach, 400000.0) / size) + 1;
        var at = (Tiles.Under(x, z), Tiles.Under(aheadX, aheadZ), ring);
        if (_streamedAt != at)
        {
            _streamedAt = at;
            _wanted.Clear();
            foreach (var centre in (ReadOnlySpan<Tile>)[at.Item1, at.Item2])
                for (var dj = -ring; dj <= ring; dj++)
                    for (var di = -ring; di <= ring; di++)
                    {
                        var id = new Tile(centre.I + di, centre.J + dj);
                        if (_known.ContainsKey(id))
                            _wanted.Add(id);
                    }

            // (Past the most that's held, the nearest.)
            if (_wanted.Count > MaxHeld)
            {
                var nearest = _wanted.OrderBy(t => Priority(Route(t), CoarseBand)).Take(MaxHeld).ToList();
                _wanted.Clear();
                _wanted.UnionWith(nearest);
            }

            _wantedSnapshot = [.. _wanted];
            foreach (var (dropped, band) in Streamer.Reorder())
                if (band == CoarseBand)
                    _loading.Remove(Local(dropped));

            foreach (var id in _wanted.OrderBy(t => Priority(Route(t), CoarseBand)))
                if (!(changed ?? tiles).ContainsKey(id) && !_unreadable.Contains(id) && _loading.Add(id))
                    LoadCoarse(id);

            // (Let go once well past the reach of both, so tiles at the edge don't come and go.)
            int Away(Tile t, Tile c) => Math.Max(Math.Abs(t.I - c.I), Math.Abs(t.J - c.J));
            foreach (var id in (changed ?? tiles).Keys.Where(t => Math.Min(Away(t, at.Item1), Away(t, at.Item2)) > ring + 2 ||
                                                              (_wanted.Count >= MaxHeld && !_wanted.Contains(t))).ToList())
            {
                (changed ??= new Dictionary<Tile, TileData>(tiles)).Remove(id, out var gone);
                if (gone is not null)
                {
                    // (Its full heights let go with it: what's still holding the tile (a frame's snapshot, a plant cell) doesn't hold them.)
                    _full.Remove(gone);
                    gone.Full = null;
                    letGo = true;
                }

                AddChange(id);
            }
        }

        if (changed is not null)
        {
            _tiles = tiles = changed;
            TilesVersion++;
            GroundVersion++;
        }

        // (Tiles let go: their splats and full heights not yet read dropped from the streamer's queue (Priority), not read for nothing.)
        if (letGo)
            foreach (var (dropped, band) in Streamer.Reorder())
                if (band == CoarseBand)
                    _loading.Remove(Local(dropped));

        // (A tile's splat once it and every tile known round it are in: looked at only round the tiles that have just come in.)
        if (_splatsDue.Count > 0)
        {
            foreach (var due in _splatsDue)
            {
                if (!tiles.TryGetValue(due, out var tile) || tile.Splat is not null || tile.Splatting)
                    continue;
                var ready = true;
                for (var dj = -1; dj <= 1 && ready; dj++)
                    for (var di = -1; di <= 1 && ready; di++)
                    {
                        var round = new Tile(tile.Id.I + di, tile.Id.J + dj);
                        ready = !_known.ContainsKey(round) || tiles.ContainsKey(round) || _unreadable.Contains(round);
                    }

                if (!ready)
                    continue;
                tile.Splatting = true;
                var (snapshot, id) = (tiles, tile.Id);
                Streamer.Enqueue(Route(id), SplatBand, () => _splatted.Enqueue((id, Splat(snapshot, id))));
            }

            _splatsDue.Clear();
        }

        WantFull(tiles, x, z, aheadX, aheadZ, fullRadius);
    }

    /// A tile and those round it marked to be looked at for their splats.
    private void DueRound(Tile id)
    {
        for (var dj = -1; dj <= 1; dj++)
            for (var di = -1; di <= 1; di++)
                _splatsDue.Add(new Tile(id.I + di, id.J + dj));
    }

    /// A tile's coarse heights and cover read on the streamer.
    private void LoadCoarse(Tile id)
    {
        var entry = _known[id];
        var folder = TileFiles.FolderOf(Route(id));
        Streamer.Enqueue(Route(id), CoarseBand, () =>
        {
            try
            {
                _arrived.Enqueue(ReadCoarse(id, entry.Detail, folder));
            }
            catch (Exception e)
            {
                Log.Warn($"Terrain: {TileFiles.NameOf(Route(id))} unreadable ({e.Message})");
                _failed.Enqueue(id);
            }
        });
    }

    /// A tile's coarse heights (Coarse.bin, with its lowest and highest ground) and its land cover, rows north to south.
    private TileData ReadCoarse(Tile id, TileDetail detail, string folder)
    {
        using var r = Files.OpenDeflated(Path.Combine(folder, "Coarse.bin"), "HBK1"u8);
        var cs = r.ReadInt32();
        if (cs != CoarseSamples)
            throw new InvalidDataException($"{cs} coarse samples, not {CoarseSamples}");
        var (min, max) = (r.ReadSingle(), r.ReadSingle());
        var stored = new float[cs * cs];
        r.ReadExactly(stored.AsSpan());
        var coarse = NorthFirst(stored, cs);
        var cover = ReadCover(folder);
        if (cover is not null && WaterTile.Of(Route(id)) is { } water)
            FollowWater(cover, water, coarse, cs);
        return new TileData
        {
            Id = id, Detail = detail, Coarse = coarse, MinHeight = min, MaxHeight = max, Cover = cover,
            Edits = TerrainSource.Edits.Find(Route(id)),
        };
    }

    /// A tile's land cover made to follow its water from OpenStreetMap: water where a cell's middle is in it, or a waterway
    /// runs through it (so grass isn't planted in a stream narrower than a cell); where the cover says water
    /// that OSM hasn't, and it isn't the sea (ground at sea level), what most of the land round it is (grassland if none is).
    public static void FollowWater(byte[] cover, WaterTile water, float[] coarse, int coarseSide)
    {
        var wet = water.Over(CoverCells, 0.5f).Wet;
        var step = (coarseSide - 1) / CoverCells;
        var was = (byte[])cover.Clone();
        Span<int> counts = stackalloc int[256];
        for (var z = 0; z < CoverCells; z++)
            for (var x = 0; x < CoverCells; x++)
            {
                var at = z * CoverCells + x;
                if (wet[at])
                {
                    cover[at] = 80;
                    continue;
                }
                if (was[at] != 80 || coarse[Math.Min(z * step + step / 2, coarseSide - 1) * coarseSide + Math.Min(x * step + step / 2, coarseSide - 1)] <= 0.5f)
                    continue;
                counts.Clear();
                for (var dz = -2; dz <= 2; dz++)
                    for (var dx = -2; dx <= 2; dx++)
                        if ((uint)(z + dz) < CoverCells && (uint)(x + dx) < CoverCells && was[(z + dz) * CoverCells + x + dx] is var c and not 80)
                            counts[c]++;
                var best = 30;
                for (var c = 0; c < 256; c++)
                    if (counts[c] > counts[best])
                        best = c;
                cover[at] = (byte)best;
            }
    }

    /// A 1 m tile's full heights from its Heights.bin, rows north to south.
    private float[] ReadFull(string folder)
    {
        using var r = Files.OpenDeflated(Path.Combine(folder, "Heights.bin"), "HBH1"u8);
        var samples = r.ReadInt32();
        r.ReadSingle();
        if (samples != Samples)
            throw new InvalidDataException($"{samples} samples, not {Samples}");
        var stored = new float[samples * samples];
        r.ReadExactly(stored.AsSpan());
        return NorthFirst(stored, samples);
    }

    /// A tile's land cover from its Cover.bin (rows north to south), or null if it has none.
    private static byte[]? ReadCover(string folder)
    {
        var path = Path.Combine(folder, "Cover.bin");
        if (!File.Exists(path))
            return null;
        using var r = Files.OpenDeflated(path, "HBC1"u8);
        if (r.ReadInt32() != CoverCells)
            throw new InvalidDataException("not a cover file");
        var stored = new byte[CoverCells * CoverCells];
        r.ReadExactly(stored.AsSpan());
        return NorthFirst(stored, CoverCells);
    }

    /// A square grid stored as the tiles' files keep it (rows south to north) turned round to rows north to south, as it's held.
    private static T[] NorthFirst<T>(T[] stored, int side)
    {
        var held = new T[stored.Length];
        for (var row = 0; row < side; row++)
            Array.Copy(stored, (side - 1 - row) * side, held, row * side, side);
        return held;
    }

    // --- Full heights near the camera. ---

    /// Asks for the full heights of every 1 m tile in that's within radius metres of (x, z), or of (aheadX, aheadZ), nearest first,
    /// and lets the others go once more than MaxFull are held.
    private void WantFull(Dictionary<Tile, TileData> tiles, double x, double z, double aheadX, double aheadZ, double radius)
    {
        var size = Quads * Spacing;
        double DistanceTo(Tile id, double px, double pz)
        {
            var x0 = id.I * size;
            var z0 = -(id.J + 1) * size;
            var dx = Math.Max(0.0, Math.Max(x0 - px, px - (x0 + size)));
            var dz = Math.Max(0.0, Math.Max(z0 - pz, pz - (z0 + size)));
            return Math.Sqrt(dx * dx + dz * dz);
        }

        // (Only the tiles round the two points, not every tile held.)
        var reach = (int)Math.Ceiling(radius / size) + 1;
        var near = new List<TileData>();
        foreach (var (px, pz) in (ReadOnlySpan<(double, double)>)[(x, z), (aheadX, aheadZ)])
        {
            var (ci, cj) = Tiles.Under(px, pz);
            for (var dj = -reach; dj <= reach; dj++)
                for (var di = -reach; di <= reach; di++)
                    if (tiles.TryGetValue(new Tile(ci + di, cj + dj), out var tile) && tile.Detail == TileDetail.Fine &&
                        DistanceTo(tile.Id, px, pz) <= radius && !near.Contains(tile))
                        near.Add(tile);
        }

        foreach (var id in FullAsked)
            if (tiles.TryGetValue(id, out var asked) && asked.Detail == TileDetail.Fine && !near.Contains(asked))
                near.Add(asked);

        foreach (var tile in near.OrderBy(t => DistanceTo(t.Id, x, z)))
        {
            tile.Used = _clock;
            if (tile.Full is not null || tile.Loading || tile.FullFailed)
                continue;
            tile.Loading = true;
            var (folder, held) = (TileFiles.FolderOf(Route(tile.Id)), tile);
            Streamer.Enqueue(Route(tile.Id), FullBand, () =>
            {
                try
                {
                    _loaded.Enqueue((held, ReadFull(folder)));
                }
                catch (Exception e)
                {
                    Log.Warn($"Terrain: {TileFiles.NameOf(Route(held.Id))} unreadable ({e.Message})");
                    _loaded.Enqueue((held, null));
                }
            });
        }

        if (_full.Count <= MaxFull)
            return;
        foreach (var tile in _full.Where(t => t.Used != _clock).OrderBy(t => t.Used).Take(_full.Count - MaxFull).ToList())
        {
            tile.Full = null;
            tile.HeightsVersion++;
            _full.Remove(tile);
        }
    }

    /// Whether every 1 m tile whose samples [gx0, gx1] x [gz0, gz1] touch has its full heights in memory. (An 8 m tile has no more
    /// than its coarse heights: it's always as ready as it will be, for the normals of a finer patch beside it.)
    public bool FullReady(int gx0, int gz0, int gx1, int gz1)
    {
        var tiles = _tiles;
        for (var k = FloorDiv(gz0, Quads); k <= FloorDiv(gz1, Quads); k++)
            for (var i = FloorDiv(gx0, Quads); i <= FloorDiv(gx1, Quads); i++)
                if (tiles.TryGetValue(new Tile(i, -k - 1), out var tile) && tile.Detail == TileDetail.Fine && tile.Full is null && !tile.FullFailed)
                    return false;
        return true;
    }

    /// Whether every tile wanted that the samples [gx0, gx1] x [gz0, gz1] touch is in (its coarse heights read), so a patch over them
    /// isn't built with holes that are about to fill. Tiles not wanted (past the reach) don't hold it up. Main thread.
    public bool CoarseReady(int gx0, int gz0, int gx1, int gz1)
    {
        var tiles = _tiles;
        for (var k = FloorDiv(gz0, Quads); k <= FloorDiv(gz1, Quads); k++)
            for (var i = FloorDiv(gx0, Quads); i <= FloorDiv(gx1, Quads); i++)
            {
                var id = new Tile(i, -k - 1);
                if (_wanted.Contains(id) && !tiles.ContainsKey(id) && !_unreadable.Contains(id))
                    return false;
            }

        return true;
    }

    /// Whether any 1 m tile, or tile whose heights have been shaped (by hand or under the track), lies inside the sample rectangle (more than touching its edge):
    /// the only ground drawn finer than 8 m.
    public bool AnyFine(int gx0, int gz0, int gx1, int gz1)
    {
        var (known, tiles) = (_known, _tiles);
        for (var k = FloorDiv(gz0, Quads); k <= FloorDiv(gz1 - 1, Quads); k++)
            for (var i = FloorDiv(gx0, Quads); i <= FloorDiv(gx1 - 1, Quads); i++)
            {
                var id = new Tile(i, -k - 1);
                if (known.TryGetValue(id, out var tile) && tile.Detail == TileDetail.Fine ||
                    tiles.TryGetValue(id, out var held) && held.Edits is { } edits && (edits.Heights.Any || edits.Trackbed.Any))
                    return true;
            }

        return false;
    }

    /// Whether any known tile lies inside the sample rectangle (more than touching its edge).
    public bool AnyBuilt(int gx0, int gz0, int gx1, int gz1)
    {
        var built = _built;
        for (var k = FloorDiv(gz0, Quads); k <= FloorDiv(gz1 - 1, Quads); k++)
            for (var i = FloorDiv(gx0, Quads); i <= FloorDiv(gx1 - 1, Quads); i++)
                if (built.Contains(new Tile(i, -k - 1)))
                    return true;
        return false;
    }

    /// Lowest and highest ground in the sample rectangle, from the tiles' own ranges (known without reading them).
    public (float Min, float Max) HeightRange(int gx0, int gz0, int gx1, int gz1)
    {
        var (min, max) = (float.MaxValue, float.MinValue);
        var known = _known;
        for (var k = FloorDiv(gz0, Quads); k <= FloorDiv(gz1 - 1, Quads); k++)
            for (var i = FloorDiv(gx0, Quads); i <= FloorDiv(gx1 - 1, Quads); i++)
                if (known.TryGetValue(new Tile(i, -k - 1), out var tile))
                    (min, max) = (MathF.Min(min, tile.MinHeight), MathF.Max(max, tile.MaxHeight));
        return min <= max ? (min, max) : (0f, 0f);
    }

    public void Dispose() => Streamer.Dispose();

    // --- Sampling. ---

    public static int FloorDiv(int a, int b) => a >= 0 ? a / b : -((-a + b - 1) / b);

    /// The built tile a sample is read from, and where in it. The tile it falls in by floor division, or on a shared edge, the first
    /// built one of: the tile to the west, to the north, to the north-west. Which tile a sample's from never changes as tiles load.
    private bool Locate(HashSet<Tile> built, int gx, int gz, out Tile id, out int sx, out int sz)
    {
        var i = FloorDiv(gx, Quads);
        var k = FloorDiv(gz, Quads);
        sx = gx - i * Quads;
        sz = gz - k * Quads;
        if (built.Contains(id = new Tile(i, -k - 1)))
            return true;
        if (sx == 0 && built.Contains(id = new Tile(i - 1, -k - 1)))
        {
            sx = Quads;
            return true;
        }

        if (sz == 0 && built.Contains(id = new Tile(i, -k)))
        {
            sz = Quads;
            return true;
        }

        if (sx == 0 && sz == 0 && built.Contains(id = new Tile(i - 1, -k)))
        {
            (sx, sz) = (Quads, Quads);
            return true;
        }

        return false;
    }

    /// The height at a sample: exact from the full heights when they're loaded, or at a coarse sample; otherwise interpolated between
    /// coarse samples; then shaped by its tile's height edits, if it has any there, and last by its trackbed. False outside the built
    /// tiles.
    public bool TryHeight(int gx, int gz, out float height) => TryHeight(gx, gz, out height, true);

    /// A tunnel's mouth as the coarser patches keep it open (Opened): its portal's middle (samples), the way along the track out of it,
    /// how far across either side of its middle its inside reaches, and the track's height there; how far along the way out its portal's
    /// line runs for each metre across (to the way's left: -WayZ, WayX), its headwall turned from square (TrackTunnel.SkewFrom).
    public readonly record struct Mouth(double X, double Z, double WayX, double WayZ, double Half, float Level, double Skew = 0.0)
    {
        /// How far either side of its middle, along or across, it reaches with a reach round it.
        public double Extent(double reach) => (Half + reach) * (1.0 + Math.Abs(Skew));
    }

    /// The tunnels' mouths round the route held (set by the world, RouteWorld.OpenMouths), read by the patches being built.
    private volatile Mouth[] _mouths = [];

    /// A tunnel's inside, for what flies through it (InTunnel): its middle's points (samples) a step apart from portal to portal, the
    /// track's height at each, how far across either side of its middle it reaches, and how high over the track it's clear.
    public sealed record Inside((double X, double Z)[] Points, float[] Levels, double Half, double Clear);

    /// A box tunnel's wing wall, for the finest patches' samples beside it drawn against it (ToWalls): its tunnel's middle a sample apart
    /// from its portal to the wall's end, the way across to the wall from each, how far out its inner face is there and the height of its
    /// top.
    public sealed record Wall((double X, double Z)[] Points, (double X, double Z)[] Across, float[] Out, float[] Tops)
    {
        public bool Same(Wall other) =>
            Points.AsSpan().SequenceEqual(other.Points) && Across.AsSpan().SequenceEqual(other.Across) && Out.AsSpan().SequenceEqual(other.Out) &&
            Tops.AsSpan().SequenceEqual(other.Tops);

        /// How far round its points what it moves reaches (samples).
        public (double X0, double Z0, double X1, double Z1) Bounds { get; } = BoundsOf(Points, Out);

        private static (double, double, double, double) BoundsOf((double X, double Z)[] points, float[] outs)
        {
            var reach = outs.Max() + Trackbed.Wing + WallBand + 1.0;
            return (points.Min(p => p.X) - reach, points.Min(p => p.Z) - reach, points.Max(p => p.X) + reach, points.Max(p => p.Z) + reach);
        }
    }

    /// How far either side of a wing wall a sample's drawn against it (samples: a diagonal's reach, so no triangle of the ground reaches
    /// across it from the cut to behind it but between its faces), and how far off its faces those are drawn (so the ground doesn't
    /// flicker through them).
    public const double WallBand = 1.5, WallTuck = 0.01;

    /// How far past a step of a wing wall's line, at a joint with the next, a sample's still taken as square to it (shares of the step).
    private const double JointSlack = 0.25;

    /// The box tunnels' wing walls round the route held (set with their mouths).
    private volatile Wall[] _walls = [];

    /// The wing walls set: the patches round those that have come, gone or moved built again.
    public void SetWalls(Wall[] walls)
    {
        var was = _walls;
        _walls = walls;
        foreach (var w in was.Where(w => !walls.Any(w.Same)).Concat(walls.Where(w => !was.Any(w.Same))))
        {
            var (x0, z0, x1, z1) = w.Bounds;
            HeightsEdited((int)Math.Floor(x0), (int)Math.Floor(z0), (int)Math.Ceiling(x1), (int)Math.Ceiling(z1));
        }
    }

    /// The wing walls within reach of a sample rectangle.
    public Wall[] WallsNear(int gx0, int gz0, int gx1, int gz1) =>
        [.. _walls.Where(w => w.Bounds is var b && b.X1 >= gx0 && b.X0 <= gx1 && b.Z1 >= gz0 && b.Z0 <= gz1)];

    /// Whether a patch over a sample rectangle, its samples so many apart, has a tunnel's portal in it: a mouth within the reach its
    /// samples would be let down in (Opened), or a box's wing wall, or a retaining wall near it. Such a patch is split down to the finest wherever that's in (Terrain),
    /// so no coarser one ever slopes across a mouth or over a wall.
    public bool AnyPortal(int gx0, int gz0, int gx1, int gz1, int step)
    {
        var reach = Trackbed.Lining + Trackbed.Mouth + step * 2;
        foreach (var m in _mouths)
            if (m.Extent(reach) is var e && m.X + e >= gx0 && m.X - e <= gx1 && m.Z + e >= gz0 && m.Z - e <= gz1)
                return true;
        foreach (var w in _walls)
            if (w.Bounds is var b && b.X1 >= gx0 && b.X0 <= gx1 && b.Z1 >= gz0 && b.Z0 <= gz1)
                return true;
        foreach (var w in _retaining)
            if (w.Bounds is var b && b.X1 >= gx0 && b.X0 <= gx1 && b.Z1 >= gz0 && b.Z0 <= gz1)
                return true;
        return false;
    }

    /// Where a finest patch's sample beside a wing wall is drawn (samples, from where it is): one within WallBand in front of it against
    /// its inner face, at its height (the track's: Trackbed); one within WallBand behind its inner face against its back, at its top. So
    /// the ground runs flat to the wall's foot in front and from its top behind, never across it, whatever the samples' spacing.
    /// (Each found square to a step of its line; where the track curves those fan out, leaving a sliver between two square to neither,
    /// so at a joint between two a little past either's end is taken as the nearer's: none beside it left to reach across it.)
    public static (float X, float Z, float? Height) ToWalls(int gx, int gz, Wall[] near)
    {
        foreach (var wall in near)
        {
            var points = wall.Points;
            for (var k = 0; k + 1 < points.Length; k++)
            {
                var (ax, az) = points[k];
                var (wx, wz) = (points[k + 1].X - ax, points[k + 1].Z - az);
                var length2 = wx * wx + wz * wz;
                if (length2 < 1e-9)
                    continue;
                var t = ((gx - ax) * wx + (gz - az) * wz) / length2;
                if (t < (k > 0 ? -JointSlack : 0.0) || t > (k + 2 < points.Length ? 1.0 + JointSlack : 1.0))
                    continue;
                t = Math.Clamp(t, 0.0, 1.0);
                var (cx, cz) = (wall.Across[k].X + (wall.Across[k + 1].X - wall.Across[k].X) * t, wall.Across[k].Z + (wall.Across[k + 1].Z - wall.Across[k].Z) * t);
                var c = Math.Sqrt(cx * cx + cz * cz);
                (cx, cz) = (cx / c, cz / c);
                var e = (gx - ax - wx * t) * cx + (gz - az - wz * t) * cz;
                var inner = wall.Out[k] + (wall.Out[k + 1] - wall.Out[k]) * t;
                if (e <= inner - WallBand || e >= inner + WallBand)
                    continue;
                var front = e <= inner;
                var to = front ? inner - WallTuck : inner + Trackbed.Wing + WallTuck;
                var top = wall.Tops[k] + (wall.Tops[k + 1] - wall.Tops[k]) * (float)t;
                return ((float)(cx * (to - e)), (float)(cz * (to - e)), front ? null : top);
            }
        }

        return (0f, 0f, null);
    }

    /// The tunnels' insides round the route held (set with their mouths).
    private volatile Inside[] _insides = [];

    /// The tunnels' insides set (SetMouths).
    public void SetInsides(Inside[] insides) => _insides = insides;

    /// Whether a place (samples, and a height) is inside a tunnel (between its portals, within its sides, under its roof), and if so, the
    /// track's height there and how high over it it's clear.
    public bool InTunnel(double x, double y, double z, out float level, out float clear)
    {
        (level, clear) = (0f, 0f);
        foreach (var inside in _insides)
        {
            var points = inside.Points;
            for (var k = 0; k + 1 < points.Length; k++)
            {
                var (ax, az, bx, bz) = (points[k].X, points[k].Z, points[k + 1].X, points[k + 1].Z);
                var (wx, wz) = (bx - ax, bz - az);
                var length2 = wx * wx + wz * wz;
                if (length2 < 1e-9)
                    continue;
                var t = ((x - ax) * wx + (z - az) * wz) / length2;
                if (t < 0.0 || t > 1.0)
                    continue;
                var (px, pz) = (ax + wx * t - x, az + wz * t - z);
                if (px * px + pz * pz > inside.Half * inside.Half)
                    continue;
                var at = (float)(inside.Levels[k] + (inside.Levels[k + 1] - inside.Levels[k]) * t);
                if (y > at + inside.Clear)
                    continue;
                (level, clear) = (at, (float)inside.Clear);
                return true;
            }
        }

        return false;
    }

    /// The tunnels' mouths set: the patches round those that have come, gone or moved built again.
    public void SetMouths(Mouth[] mouths)
    {
        var was = _mouths;
        _mouths = mouths;
        foreach (var m in was.Except(mouths).Concat(mouths.Except(was)))
        {
            var reach = (int)Math.Ceiling(m.Extent(Trackbed.Lining + Trackbed.Mouth + OpenedSteps * 2 + 2));
            HeightsEdited((int)m.X - reach, (int)m.Z - reach, (int)m.X + reach, (int)m.Z + reach);
        }
    }

    /// How far apart (samples) a coarser patch's samples are at most for a tunnel's mouth to be kept open in it (further off, past
    /// seeing).
    public const int OpenedSteps = 32;

    /// How far under the track at a tunnel's mouth a coarser patch's ground is let down (under its floor and the track's bed).
    public const float OpenedUnder = 0.5f;

    /// A height in a patch whose samples are so many apart (coarser than the finest, which has the mouth's samples missing, IsHole): where
    /// a tunnel's mouth is within a sample of it, along or across, let down a little under the track there. Every sample round the mouth
    /// let down, the ground rises from it only past its sides, so none of it slopes across the mouth (a sample across only half one's
    /// reach left the ground sloping up over its corners).
    public float Opened(int gx, int gz, int step, float height, Mouth[] near)
    {
        foreach (var m in near)
        {
            var (dx, dz) = (gx - m.X, gz - m.Z);
            var across = -dx * m.WayZ + dz * m.WayX;
            var along = dx * m.WayX + dz * m.WayZ - across * m.Skew;
            if (Math.Abs(along) <= Trackbed.Mouth + step && Math.Abs(across) <= m.Half + Trackbed.Lining + step)
                height = MathF.Min(height, m.Level - OpenedUnder);
        }

        return height;
    }

    /// The tunnels' mouths within reach of a sample rectangle, for a patch whose samples are so many apart; none past OpenedSteps.
    public Mouth[] MouthsNear(int gx0, int gz0, int gx1, int gz1, int step)
    {
        var mouths = _mouths;
        if (mouths.Length == 0 || step > OpenedSteps)
            return [];
        var reach = Trackbed.Lining + Trackbed.Mouth + step * 2;
        return [.. mouths.Where(m => m.Extent(reach) is var e && m.X + e >= gx0 && m.X - e <= gx1 && m.Z + e >= gz0 && m.Z - e <= gz1)];
    }

    /// Whether there's no ground at a sample: a tunnel's mouth (Trackbed: its portal's headwall and lining stand over it).
    public bool IsHole(int gx, int gz) =>
        Locate(_built, gx, gz, out var id, out var sx, out var sz) && _tiles.TryGetValue(id, out var tile) && tile.Edits is { Trackbed: { Any: true } bed } &&
        bed.Get(sx, sz).On == 6;

    /// The height at a sample shaped by hand but not by the trackbed: the ground a crossing's road is laid on.
    private bool TryGround(int gx, int gz, out float height) => TryHeight(gx, gz, out height, true, false);

    /// The height at a sample as it was downloaded, its edits left out.
    public bool TryBaseHeight(int gx, int gz, out float height) => TryHeight(gx, gz, out height, false);

    private bool TryHeight(int gx, int gz, out float height, bool edited, bool trackbed = true, bool walled = true)
    {
        var tiles = _tiles;
        if (!Locate(_built, gx, gz, out var id, out var sx, out var sz) || !tiles.TryGetValue(id, out var tile))
        {
            height = 0f;
            return false;
        }

        if (tile.Full is { } full)
            height = full[sz * Samples + sx];
        else
            height = CoarseHeight(tile.Coarse, sx, sz);
        var sample = default(TrackbedSample);
        if (edited && tile.Edits is { } edits)
        {
            if (edits.Heights.Any && edits.Heights.Get(sx, sz) is { Mask: > 0 } edit)
                height += (edit.Target - height) * (edit.Mask / 255f);
            if (trackbed && edits.Trackbed is { Any: true } bed && (sample = bed.Get(sx, sz)).On > 0)
                height = Trackbed.Apply(sample, height);
        }

        // (Last, laid to the retaining wall by it, if there's one: but a track's or a road's own bed, unless it's in a turntable's pit.)
        if (edited && trackbed && walled && tile.Walls is { } walls && NearestWall(walls, gx, gz) is var (wall, place) && (!Trackbed.OnBed(sample) || wall.Closed && !place.High))
            height = wall.Shape(gx, gz, place, height);

        return true;
    }

    /// A height between a tile's coarse samples, at a sample in it.
    private float CoarseHeight(float[] c, int sx, int sz)
    {
        var cs = CoarseSamples;
        var fx = sx / (float)CoarseStride;
        var fz = sz / (float)CoarseStride;
        var x0 = Math.Min((int)fx, cs - 2);
        var z0 = Math.Min((int)fz, cs - 2);
        var tx = fx - x0;
        var tz = fz - z0;
        var top = c[z0 * cs + x0] + (c[z0 * cs + x0 + 1] - c[z0 * cs + x0]) * tx;
        var bottom = c[(z0 + 1) * cs + x0] + (c[(z0 + 1) * cs + x0 + 1] - c[(z0 + 1) * cs + x0]) * tx;
        return top + (bottom - top) * tz;
    }

    // --- Edits. ---

    /// A tile's edits (a tile here), made if it had none, and held with it if it's in.
    public TileEdits EditsOf(Tile id)
    {
        var edits = Edits.Open(Route(id));
        if (_tiles.TryGetValue(id, out var tile))
            tile.Edits = edits;
        return edits;
    }

    /// The heights in the sample rectangle shaped: the patches over it built again, and what grows on it.
    public void HeightsEdited(int gx0, int gz0, int gx1, int gz1)
    {
        lock (_changes)
            _changes.Add((gx0, gz0, gx1, gz1));
        lock (_plantChanges)
            _plantChanges.Add((gx0, gz0, gx1, gz1));
        WallsChange(gx0, gz0, gx1, gz1);
        if (!WatchFences)
            return;
        lock (_fenceChanges)
            _fenceChanges.Add((gx0, gz0, gx1, gz1));
    }

    // --- Fences. ---

    /// Whether there are fences stood on the ground (RouteWorld.UpdateFences), and where it's changed since the world last asked.
    public volatile bool WatchFences;
    private readonly List<(int X0, int Z0, int X1, int Z1)> _fenceChanges = [];

    public List<(int X0, int Z0, int X1, int Z1)> TakeFenceChanges()
    {
        lock (_fenceChanges)
        {
            if (_fenceChanges.Count == 0)
                return NoChanges;
            var changes = _fenceChanges.ToList();
            _fenceChanges.Clear();
            return changes;
        }
    }

    // --- Retaining walls. ---

    /// The retaining walls round the route held, their lines in samples here, measured (set by the world, RouteWorld.UpdateWalls).
    private volatile WallLine[] _retaining = [];

    /// Where the ground's changed near one since the world last asked (TakeWallChanges): their heights are measured again.
    private readonly List<(int X0, int Z0, int X1, int Z1)> _wallChanges = [];

    private void WallsChange(int gx0, int gz0, int gx1, int gz1)
    {
        if (_retaining.Length == 0)
            return;
        lock (_wallChanges)
            _wallChanges.Add((gx0, gz0, gx1, gz1));
    }

    public List<(int X0, int Z0, int X1, int Z1)> TakeWallChanges()
    {
        lock (_wallChanges)
        {
            if (_wallChanges.Count == 0)
                return NoChanges;
            var changes = _wallChanges.ToList();
            _wallChanges.Clear();
            return changes;
        }
    }

    /// The retaining walls set: the patches round those that have come, gone or changed built again. Main thread.
    public void SetRetaining(WallLine[] walls)
    {
        var was = _retaining;
        _retaining = walls;
        foreach (var tile in _tiles.Values)
            tile.Walls = RetainingNear(tile.Id);
        foreach (var w in was.Where(w => !walls.Any(w.Same)).Concat(walls.Where(w => !was.Any(w.Same))))
        {
            var (x0, z0, x1, z1) = w.Bounds;
            HeightsEdited((int)Math.Floor(x0), (int)Math.Floor(z0), (int)Math.Ceiling(x1), (int)Math.Ceiling(z1));
        }
    }

    /// The retaining walls within reach of a sample rectangle.
    public WallLine[] RetainingNear(int gx0, int gz0, int gx1, int gz1)
    {
        var walls = _retaining;
        return walls.Length == 0 ? walls : [.. walls.Where(w => w.Bounds is var b && b.X1 >= gx0 && b.X0 <= gx1 && b.Z1 >= gz0 && b.Z0 <= gz1)];
    }

    private WallLine[]? RetainingNear(Tile id) =>
        RetainingNear(id.I * Quads, -(id.J + 1) * Quads, (id.I + 1) * Quads, -id.J * Quads) is { Length: > 0 } near ? near : null;

    // --- Curbs. ---

    /// The curbs the ground's cut along, by the tile of the roads they're of (RoadMeshes.Cuts, as it was given), in samples here.
    private IReadOnlyDictionary<Tile, GroundCuts>? _cutsGiven;
    private volatile Dictionary<Tile, (GroundCuts Given, GroundCuts Here)> _cuts = [];

    /// The roads' curbs as they are now: the patches and what grows round those that have come, gone or changed built again. Main thread.
    public void SetRoadCuts(IReadOnlyDictionary<Tile, GroundCuts> given)
    {
        if (ReferenceEquals(given, _cutsGiven))
            return;
        _cutsGiven = given;
        var was = _cuts;
        var now = new Dictionary<Tile, (GroundCuts Given, GroundCuts Here)>();
        var (x, z) = FromRoute((0.0, 0.0));
        foreach (var (tile, cuts) in given)
            now[tile] = was.TryGetValue(tile, out var had) && ReferenceEquals(had.Given, cuts) ? had : (cuts, cuts.Moved(x, z));
        _cuts = now;
        foreach (var tile in _tiles.Values)
            tile.Cuts = CutsNear(tile.Id);
        // (Only round the stretches that aren't as they were, a few cells of the ground at a time.)
        const double Cell = 32.0;
        var cells = new HashSet<(int I, int J)>();
        foreach (var tile in was.Keys.Union(now.Keys))
        {
            var (before, after) = (was.TryGetValue(tile, out var b) ? b.Here : null, now.TryGetValue(tile, out var a) ? a.Here : null);
            if (ReferenceEquals(before, after))
                continue;
            var changed = new HashSet<GroundCut>(before?.All ?? []);
            changed.SymmetricExceptWith(after?.All ?? []);
            foreach (var cut in changed)
                cells.Add(((int)Math.Floor(cut.A.X / Cell), (int)Math.Floor(cut.A.Z / Cell)));
        }

        foreach (var (i, j) in cells)
            HeightsEdited((int)(i * Cell) - RoundCuts, (int)(j * Cell) - RoundCuts, (int)((i + 1) * Cell) + RoundCuts, (int)((j + 1) * Cell) + RoundCuts);
    }

    /// How far round the start of a stretch of curb the ground's built again (metres: past the longest there is).
    private const int RoundCuts = 6;

    /// The curbs within reach of a sample rectangle.
    public GroundCut[] CutsNear(int gx0, int gz0, int gx1, int gz1)
    {
        List<GroundCut>? found = null;
        foreach (var (_, cuts) in _cuts.Values)
            if (cuts.Meets(gx0 - 2, gz0 - 2, gx1 + 2, gz1 + 2))
                foreach (var cut in cuts.All)
                    if (cut.Bounds is var b && b.X1 >= gx0 - 2 && b.X0 <= gx1 + 2 && b.Z1 >= gz0 - 2 && b.Z0 <= gz1 + 2)
                        (found ??= []).Add(cut);
        return found is null ? [] : [.. found];
    }

    private GroundCuts[]? CutsNear(Tile id)
    {
        var near = _cuts.Values.Where(c => c.Here.Meets(id.I * Quads - 2, -(id.J + 1) * Quads - 2, (id.I + 1) * Quads + 2, -id.J * Quads + 2)).Select(c => c.Here).ToArray();
        return near.Length > 0 ? near : null;
    }

    /// The nearest of some walls to a place (samples), if the ground there's shaped by it.
    public static (WallLine Wall, WallLine.Place Place)? NearestWall(WallLine[] walls, double x, double z)
    {
        (WallLine, WallLine.Place)? best = null;
        var least = double.MaxValue;
        foreach (var wall in walls)
            if (wall.Bounds is var b && x >= b.X0 && x <= b.X1 && z >= b.Z0 && z <= b.Z1 && wall.Nearest(x, z) is var place && place.Off < Math.Min(least, wall.ReachAt(place)))
                (best, least) = ((wall, place), place.Off);
        return best;
    }

    /// How far off a wall a place between the samples is read as the ground right against it (samples: past a square's diagonal, the
    /// samples round it are all on its own side).
    public const double WallNear = 1.5;

    /// The ground's height at a place right by a wall, on its own side of it; null further off (between the samples there as anywhere).
    public static float? ByWall(WallLine[]? walls, double x, double z) =>
        walls is not null && NearestWall(walls, x, z) is var (wall, place) && !place.Past && place.Off < WallNear ? wall.Edge(place.Along, place.High) : null;

    /// The ground's height under a point in world metres as it is without the retaining walls, interpolated; outside the tiles in, from
    /// what's known of them.
    public float UnwalledHeightAt(double x, double z)
    {
        var (gx, gz) = ((int)Math.Floor(x / Spacing), (int)Math.Floor(z / Spacing));
        var (tx, tz) = ((float)(x / Spacing - gx), (float)(z / Spacing - gz));
        if (!TryHeight(gx, gz, out var a, true, true, false))
            return KnownHeight(gx, gz);
        if (!TryHeight(gx + 1, gz, out var b, true, true, false)) b = a;
        if (!TryHeight(gx, gz + 1, out var c, true, true, false)) c = a;
        if (!TryHeight(gx + 1, gz + 1, out var d, true, true, false)) d = a;
        var top = a + (b - a) * tx;
        var bottom = c + (d - c) * tx;
        return top + (bottom - top) * tz;
    }

    /// The sample rectangles whose heights have been shaped since the vegetation last asked (TakePlantChanges).
    private readonly List<(int X0, int Z0, int X1, int Z1)> _plantChanges = [];

    /// The sample rectangles shaped since last asked, for the vegetation to stand what grows on them again.
    public List<(int X0, int Z0, int X1, int Z1)> TakePlantChanges()
    {
        lock (_plantChanges)
        {
            if (_plantChanges.Count == 0)
                return NoChanges;
            var changes = _plantChanges.ToList();
            _plantChanges.Clear();
            return changes;
        }
    }

    /// A stroke shaping the ground done: what's drawn far (the horizon) worked out again.
    public void GroundEdited() => GroundVersion++;

    /// The ground height under a point in world metres (x east, z south), interpolated; false outside the tiles.
    public bool TryHeightAt(double x, double z, out float height)
    {
        height = 0f;
        if (!TryHeight((int)Math.Floor(x / Spacing), (int)Math.Floor(z / Spacing), out _))
            return false;
        height = HeightAt(x, z);
        return true;
    }

    /// Where a known tile isn't in, the middle of its lowest and highest ground (for what looks far, like the horizon); 0 off the tiles.
    private float KnownHeight(int gx, int gz)
    {
        if (!Locate(_built, gx, gz, out var id, out _, out _) || !_known.TryGetValue(id, out var entry))
            return 0f;
        return (entry.MinHeight + entry.MaxHeight) * 0.5f;
    }

    /// The ground height under a point in world metres (x east, z south), interpolated; outside the tiles in, from what's known of
    /// them (KnownHeight).
    public float HeightAt(double x, double z)
    {
        var fx = x / Spacing;
        var fz = z / Spacing;
        var gx = (int)Math.Floor(fx);
        var gz = (int)Math.Floor(fz);
        if (!TryHeight(gx, gz, out _))
            return KnownHeight(gx, gz);
        // (By a retaining wall the samples round it are either side of it: on its own side, the ground right against it.)
        if (_retaining.Length > 0 && Locate(_built, gx, gz, out var id, out _, out _) && _tiles.TryGetValue(id, out var tile) && ByWall(tile.Walls, fx, fz) is { } beside)
            return beside;
        // (By a curb, as the ground's cut along it.)
        if (_cuts.Count > 0 && Locate(_built, gx, gz, out var on, out _, out _) && _tiles.TryGetValue(on, out var held) && held.Cuts is { } cuts &&
            GroundCuts.HeightBy(cuts, fx, fz, false, (px, pz) => BetweenSamples(px, pz) ?? KnownHeight(gx, gz)) is { } cut)
            return (float)cut;
        return BetweenSamples(fx, fz) ?? KnownHeight(gx, gz);
    }

    /// The ground's height at a place (samples) between those round it; null where it isn't in.
    private float? BetweenSamples(double fx, double fz)
    {
        var (gx, gz) = ((int)Math.Floor(fx), (int)Math.Floor(fz));
        var (tx, tz) = ((float)(fx - gx), (float)(fz - gz));
        if (!TryHeight(gx, gz, out var a))
            return null;
        if (!TryHeight(gx + 1, gz, out var b)) b = a;
        if (!TryHeight(gx, gz + 1, out var c)) c = a;
        if (!TryHeight(gx + 1, gz + 1, out var d)) d = a;
        var top = a + (b - a) * tx;
        var bottom = c + (d - c) * tx;
        return top + (bottom - top) * tz;
    }

    /// Whether the ground under a point in world metres is in at its full detail (its tile's heights taken in, not just their coarse
    /// stand-in): what's read there is as it'll stay.
    public bool GroundLoaded(double x, double z) =>
        Locate(_built, (int)Math.Floor(x / Spacing), (int)Math.Floor(z / Spacing), out var id, out _, out _)
        && _tiles.TryGetValue(id, out var tile) && (tile.Detail != TileDetail.Fine || tile.Full is not null || tile.FullFailed);

    /// Whether the land cover at a point in world metres is water (none known where its tile's not in).
    public bool WaterAt(double x, double z)
    {
        if (!Locate(_built, (int)Math.Floor(x / Spacing), (int)Math.Floor(z / Spacing), out var id, out var sx, out var sz) ||
            !_tiles.TryGetValue(id, out var tile) || tile.Cover is not { } cover)
            return false;
        var (cx, cz) = (Math.Min(sx * CoverCells / Quads, CoverCells - 1), Math.Min(sz * CoverCells / Quads, CoverCells - 1));
        return cover[cz * CoverCells + cx] == 80;
    }

    /// Whether the ground under a point in world metres is in at all (its tile's heights read, coarse or full): GroundAt's not a guess
    /// from what's known of the tiles round it.
    public bool HasGround(double x, double z) => TryGround((int)Math.Floor(x / Spacing), (int)Math.Floor(z / Spacing), out _);

    /// Counts up whenever a tile's full heights come in (or fail to), so what waits for them knows to look again.
    public int FullVersion { get; private set; }

    /// Tiles (here) whose full heights are wanted wherever the camera is (the gaps under their track looked for).
    public List<Tile> FullAsked { get; set; } = [];

    /// The ground under a point in world metres as shaped by hand, the trackbed left out (TryGround), interpolated; outside the tiles
    /// in, from what's known of them.
    public float GroundAt(double x, double z)
    {
        var fx = x / Spacing;
        var fz = z / Spacing;
        var gx = (int)Math.Floor(fx);
        var gz = (int)Math.Floor(fz);
        var tx = (float)(fx - gx);
        var tz = (float)(fz - gz);
        if (!TryGround(gx, gz, out var a))
            return KnownHeight(gx, gz);
        if (!TryGround(gx + 1, gz, out var b)) b = a;
        if (!TryGround(gx, gz + 1, out var c)) c = a;
        if (!TryGround(gx + 1, gz + 1, out var d)) d = a;
        var top = a + (b - a) * tx;
        var bottom = c + (d - c) * tx;
        return top + (bottom - top) * tz;
    }

    /// The ground's colour (linear; alpha, how much is tree canopy) at a sample, from its tile's splat (nearest cell).
    public float4 Ground(int gx, int gz)
    {
        if (!Locate(_built, gx, gz, out var id, out var sx, out var sz) || !_tiles.TryGetValue(id, out var tile) || tile.Splat is not { } splat)
            return default;
        var (cx, cz) = (Math.Min(sx * SplatCells / Quads, SplatCells - 1), Math.Min(sz * SplatCells / Quads, SplatCells - 1));
        var color = splat[(cz * SplatCells + cx) * SplatWords];
        float Byte(uint word, int k) => ((word >> (k * 8)) & 0xFF) / 255f;
        float Square(float v) => v * v;
        return new float4(Square(Byte(color, 0)), Square(Byte(color, 1)), Square(Byte(color, 2)), Byte(color, 3));
    }

    /// How much tree canopy the land cover has at a place (world metres; 0 to 1), blended between the four splat cells round it as the
    /// terrain draws it: what painting vegetation starts from where nothing's been painted.
    public float CanopyAt(double x, double z)
    {
        var cell = Quads / (double)SplatCells;
        var (qx, qz) = (x / cell - 0.5, z / cell - 0.5);
        var (cx, cz) = (Math.Floor(qx), Math.Floor(qz));
        var (fx, fz) = ((float)(qx - cx), (float)(qz - cz));
        var canopy = 0f;
        for (var k = 0; k < 4; k++)
        {
            var (ox, oz) = (k & 1, k >> 1);
            var w = (ox == 1 ? fx : 1f - fx) * (oz == 1 ? fz : 1f - fz);
            canopy += Ground((int)Math.Floor((cx + ox + 0.5) * cell), (int)Math.Floor((cz + oz + 0.5) * cell)).W * w;
        }

        return canopy;
    }

    // How the land cover is blended into the ground (v2's): biomes rather than the cells it comes in. Each class's patch is softened
    // over LocalRadius, its edges pushed about by noise so they wander instead of stepping, and the result drawn part way to the
    // average over RegionalRadius, so a town or a stretch of farmland reads as one place.
    private const float LocalRadius = 26f;
    private const float RegionalRadius = 160f;
    private const float RegionalShare = 0.35f;
    private const float WarpLarge = 22f;
    private const float WarpSmall = 7f;

    /// A tile's splat (TileData.Splat), from the cover of the tiles given (its own and those round it). The covers of it and the eight
    /// round it gathered first (nothing blended reaches further than a tile), and each class's colour and textures looked up from a
    /// table, so the 1.2 million cover reads a tile takes are array reads.
    private uint[] Splat(Dictionary<Tile, TileData> tiles, Tile id)
    {
        var round = new byte[]?[9];
        var present = new bool[9];
        var heights = new float[]?[9];
        for (var dj = -1; dj <= 1; dj++)
            for (var di = -1; di <= 1; di++)
                if (tiles.TryGetValue(new Tile(id.I + di, id.J + dj), out var tile))
                    (round[(dj + 1) * 3 + di + 1], present[(dj + 1) * 3 + di + 1], heights[(dj + 1) * 3 + di + 1]) = (tile.Cover, true, tile.Coarse);

        var splat = new uint[SplatCells * SplatCells * SplatWords];
        var cell = Quads / (float)SplatCells;
        var (x0, z0) = (id.I * Quads, -(id.J + 1) * Quads);

        // (How dry the land is, worked out on a lattice DrynessStep apart in world metres and blended between its nodes: a node on an
        // edge two tiles share comes out the same from either, so the ground's colour runs on across it.)
        var nodes = Quads / DrynessStep + 1;
        var dryness = new float[nodes * nodes];
        for (var j = 0; j < nodes; j++)
            for (var i = 0; i < nodes; i++)
                dryness[j * nodes + i] = Dryness(id, round, present, x0 + i * DrynessStep, z0 + j * DrynessStep);

        Span<float> mix = stackalloc float[GroundPaint.Most];
        var route = Route(id);
        for (var row = 0; row < SplatCells; row++)
            for (var column = 0; column < SplatCells; column++)
            {
                var x = x0 + (column + 0.5f) * cell;
                var z = z0 + (row + 0.5f) * cell;
                var (nx, nz) = ((column + 0.5f) * cell / DrynessStep, (row + 0.5f) * cell / DrynessStep);
                var (ni, nj) = (Math.Min((int)nx, nodes - 2), Math.Min((int)nz, nodes - 2));
                var (fx, fz) = (nx - ni, nz - nj);
                var top = dryness[nj * nodes + ni] + (dryness[nj * nodes + ni + 1] - dryness[nj * nodes + ni]) * fx;
                var bottom = dryness[(nj + 1) * nodes + ni] + (dryness[(nj + 1) * nodes + ni + 1] - dryness[(nj + 1) * nodes + ni]) * fx;
                var dry = top + (bottom - top) * fz;
                var lie = LieAt(heights, id, x, z);
                x += WarpLarge * (ValueNoise(x / 140f, z / 140f) * 2f - 1f) + WarpSmall * (ValueNoise(x / 35f + 17.3f, z / 35f) * 2f - 1f);
                z += WarpLarge * (ValueNoise(x / 140f + 41.7f, z / 140f + 9.1f) * 2f - 1f) + WarpSmall * (ValueNoise(x / 35f, z / 35f + 63.2f) * 2f - 1f);
                var (localCover, localMaterials, localLand) = Blend(id, round, present, x, z, LocalRadius, 3, dry * (1f - 0.6f * lie));
                var (regionalCover, regionalMaterials, regionalLand) = Blend(id, round, present, x, z, RegionalRadius, 2, dry * (1f - 0.6f * lie));
                var cover = localCover + (regionalCover - localCover) * RegionalShare;
                var materials = localMaterials + (regionalMaterials - localMaterials) * RegionalShare;
                var land = new GroundMix.Land(localLand.Main + (regionalLand.Main - localLand.Main) * RegionalShare, localLand.Rough + (regionalLand.Rough - localLand.Rough) * RegionalShare);
                mix.Clear();
                (mix[0], mix[GroundMix.LandsOwn]) = (materials.X, materials.Y);
                GroundMix.Add(mix, (route.I + (column + 0.5) / SplatCells) * Tiles.Size, (-(route.J + 1) + (row + 0.5) / SplatCells) * Tiles.Size, land,
                    new GroundMix.Lie(lie, Vegetation.Smooth(0.03f, 0.25f, localMaterials.Z), regionalMaterials.Z), dry);
                static uint B(float v) => (uint)Math.Clamp((int)MathF.Round(v * 255f), 0, 255);
                splat[(row * SplatCells + column) * SplatWords] = B(MathF.Sqrt(cover.X)) | B(MathF.Sqrt(cover.Y)) << 8 | B(MathF.Sqrt(cover.Z)) << 16 | B(cover.W) << 24;
                (splat[(row * SplatCells + column) * SplatWords + 1], splat[(row * SplatCells + column) * SplatWords + 2]) = GroundMix.Pack(mix, materials.Z, dry, land.Main.Y);
            }

        return splat;
    }

    /// How low and flat the ground is at a place (world metres; 0 to 1): how far it's under the ground round it, 64 and 160 m off, from the
    /// tiles' coarse heights.
    private float LieAt(float[]?[] round, Tile id, float x, float z)
    {
        float? At(float px, float pz)
        {
            var (gx, gz) = ((int)MathF.Round(px / CoarseStride), (int)MathF.Round(pz / CoarseStride));
            var across = Quads / CoarseStride;
            var (i, k) = (FloorDiv(gx, across), FloorDiv(gz, across));
            return round[(-k - 1 - id.J + 1) * 3 + i - id.I + 1] is { } coarse ? coarse[(gz - k * across) * CoarseSamples + gx - i * across] : null;
        }

        if (At(x, z) is not { } here)
            return 0f;
        var (sum, count) = (0f, 0);
        for (var k = 0; k < 16; k++)
        {
            var (sin, cos) = MathF.SinCos(k * MathF.PI / 4f);
            var off = k < 8 ? 64f : 160f;
            if (At(x + cos * off, z + sin * off) is not { } there)
                continue;
            sum += there;
            count++;
        }

        if (count < 8)
            return 0f;
        var (east, west, south, north) = (At(x + 16f, z) ?? here, At(x - 16f, z) ?? here, At(x, z + 16f) ?? here, At(x, z - 16f) ?? here);
        var slope = MathF.Sqrt((east - west) * (east - west) + (south - north) * (south - north)) / 32f;
        return Vegetation.Smooth(0.6f, 3.5f, sum / count - here) * (1f - Vegetation.Smooth(0.03f, 0.1f, slope));
    }

    /// Each class's colour and textures (Palette, MaterialsOf) where the land's humid and where it's arid, looked up.
    private static readonly float4[] Palettes = [.. Enumerable.Range(0, 256).Select(c => Palette((byte)c, 0f))];
    private static readonly float4[] AridPalettes = [.. Enumerable.Range(0, 256).Select(c => Palette((byte)c, 1f))];
    private static readonly float4[] Materials = [.. Enumerable.Range(0, 256).Select(c => MaterialsOf((byte)c, 0f))];
    private static readonly GroundMix.Land[] Lands = [.. Enumerable.Range(0, 256).Select(c => LandOf((byte)c))];
    private static readonly float4[] AridMaterials = [.. Enumerable.Range(0, 256).Select(c => MaterialsOf((byte)c, 1f))];

    /// Tent-weighted averages of the cover's colour, its textures and how much of it is each kind of land (GroundMix.Land) around (x, z) world metres, over (2n + 1)^2 points out to radius,
    /// read across tile edges (from the covers round the tile id), as they look as dry as given (0 humid to 1 arid); points off the
    /// tiles don't count.
    private (float4 Cover, float4 Materials, GroundMix.Land Land) Blend(Tile id, byte[]?[] round, bool[] present, float x, float z, float radius, int n, float dryness)
    {
        var (cover, arid) = (default(float4), default(float4));
        var (materials, aridMaterials, main, rough) = (default(float4), default(float4), default(float4), default(float4));
        var weights = 0f;
        for (var j = -n; j <= n; j++)
            for (var i = -n; i <= n; i++)
            {
                var (u, v) = ((float)i / n, (float)j / n);
                var w = MathF.Max(0f, 1f - MathF.Sqrt(u * u + v * v) * 0.8f);
                if (w <= 0f || CoverAt(id, round, present, x + u * radius, z + v * radius) is not { } c)
                    continue;
                cover += Palettes[c] * w;
                arid += AridPalettes[c] * w;
                materials += Materials[c] * w;
                aridMaterials += AridMaterials[c] * w;
                main += Lands[c].Main * w;
                rough += Lands[c].Rough * w;
                weights += w;
            }

        if (weights <= 0f)
            return (Palette(30, dryness), MaterialsOf(30, dryness), LandOf(30));
        return ((cover + (arid - cover) * dryness) / weights, (materials + (aridMaterials - materials) * dryness) / weights, new GroundMix.Land(main / weights, rough / weights));
    }

    // How dry the land is, from its own cover rather than where it is (the West runs from rainforest to desert): each class's say in
    // it (Aridity), averaged out to DrynessRadius, between DryFrom and DryTo going from humid to arid.
    private const int DrynessStep = 128;
    private const float DrynessRadius = 600f;
    private const float DryFrom = 0.3f;
    private const float DryTo = 0.65f;

    /// How dry the land round (x, z) world metres is, 0 (humid) to 1 (arid), from the cover out to DrynessRadius (read across tile
    /// edges as Blend reads it); humid where none of it has a say.
    private float Dryness(Tile id, byte[]?[] round, bool[] present, float x, float z)
    {
        const int n = 6;
        var (sum, weights) = (0f, 0f);
        for (var j = -n; j <= n; j++)
            for (var i = -n; i <= n; i++)
            {
                var (u, v) = ((float)i / n, (float)j / n);
                var w = MathF.Max(0f, 1f - MathF.Sqrt(u * u + v * v) * 0.8f);
                if (w <= 0f || CoverAt(id, round, present, x + u * DrynessRadius, z + v * DrynessRadius) is not { } c || Aridity(c) is not { } a)
                    continue;
                sum += a * w;
                weights += w;
            }

        if (weights <= 0f)
            return 0f;
        var t = Math.Clamp((sum / weights - DryFrom) / (DryTo - DryFrom), 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    /// How much a class says the land's arid, 0 to 1: scrub most, then bare ground (in a wet place, yards and diggings), grassland
    /// and farmland a little, woods and wetland none. Towns, water, snow and moss say nothing either way.
    private static float? Aridity(int cover) => cover switch
    {
        10 or 90 or 95 => 0f,
        20 => 1f,
        30 => 0.35f,
        40 => 0.15f,
        60 => 0.6f,
        _ => null,
    };

    /// The cover class of the 8 m cell under a point (world metres), from whichever of the tiles round id it's in (grassland in one
    /// downloaded without its cover); null off the tiles.
    private int? CoverAt(Tile id, byte[]?[] round, bool[] present, float x, float z)
    {
        var size = Quads / (float)CoverCells;
        var (cx, cz) = ((int)MathF.Floor(x / size), (int)MathF.Floor(z / size));
        var (i, k) = (FloorDiv(cx, CoverCells), FloorDiv(cz, CoverCells));
        var (di, dj) = (i - id.I, -k - 1 - id.J);
        if (di < -1 || di > 1 || dj < -1 || dj > 1)
            return null;
        var at = (dj + 1) * 3 + di + 1;
        if (!present[at])
            return null;
        return round[at] is { } cover ? cover[(cz - k * CoverCells) * CoverCells + (cx - i * CoverCells)] : 30;
    }

    /// Smooth value noise in 0..1, for warping the cover's edges.
    private static float ValueNoise(float x, float z)
    {
        var (x0, z0) = (MathF.Floor(x), MathF.Floor(z));
        var (tx, tz) = (x - x0, z - z0);
        tx = tx * tx * (3f - 2f * tx);
        tz = tz * tz * (3f - 2f * tz);
        var (ix, iz) = ((int)x0, (int)z0);
        static float H(int a, int b)
        {
            var h = (uint)(a * 374761393 + b * 668265263);
            h = (h ^ (h >> 13)) * 1274126177u;
            return (h ^ (h >> 16)) / (float)uint.MaxValue;
        }

        var top = H(ix, iz) + (H(ix + 1, iz) - H(ix, iz)) * tx;
        var bottom = H(ix, iz + 1) + (H(ix + 1, iz + 1) - H(ix, iz + 1)) * tx;
        return top + (bottom - top) * tz;
    }

    /// Which of the lands with a mix of their own (GroundMix.Land) a class is.
    private static GroundMix.Land LandOf(byte cover) => cover switch
    {
        10 => new(new float4(1f, 0f, 0f, 0f), default),
        50 => new(new float4(0f, 1f, 0f, 0f), default),
        30 => new(new float4(0f, 0f, 1f, 0f), default),
        40 => new(new float4(0f, 0f, 0f, 1f), default),
        20 => new(default, new float4(1f, 0f, 0f, 0f)),
        60 => new(default, new float4(0f, 1f, 0f, 0f)),
        90 or 95 => new(default, new float4(0f, 0f, 1f, 0f)),
        _ => default,
    };

    /// Each other class's ground texture, as dry as given (0 humid to 1 arid): x grass, y bare earth, z water.
    private static float4 MaterialsOf(byte cover, float dryness) => cover switch
    {
        10 or 20 or 30 or 40 or 50 or 60 or 90 or 95 => default,
        70 => new float4(0f, 1f, 0f, 0f),
        80 => new float4(0f, 0f, 1f, 0f),
        _ => new float4(1f, 0f, 0f, 0f),
    };

    /// Linear albedo for each ESA WorldCover class, as dry as given (0 humid to 1 arid); alpha is how much of it is tree canopy.
    private static float4 Palette(byte cover, float dryness) => Humid(cover) + (Arid(cover) - Humid(cover)) * dryness;

    /// Linear albedo for each class where the land's arid: sage scrub, dry gold grass, dark olive chaparral and pale sand. The rest as
    /// where it's humid.
    private static float4 Arid(byte cover) => cover switch
    {
        10 => new float4(0.061f, 0.065f, 0.032f, 1f),   // tree cover
        20 => new float4(0.262f, 0.205f, 0.114f, 0.3f), // shrubland
        30 => new float4(0.305f, 0.242f, 0.114f, 0f),   // grassland
        60 => new float4(0.429f, 0.376f, 0.283f, 0f),   // bare
        _ => Humid(cover),
    };

    /// Linear albedo for each ESA WorldCover class where the land's humid; alpha is how much of it is tree canopy.
    private static float4 Humid(byte cover) => cover switch
    {
        10 => new float4(0.040f, 0.062f, 0.026f, 1f),   // tree cover
        20 => new float4(0.072f, 0.082f, 0.044f, 0.3f), // shrubland
        30 => new float4(0.078f, 0.100f, 0.044f, 0f),   // grassland
        40 => new float4(0.084f, 0.104f, 0.044f, 0f),   // cropland: what's growing in it
        50 => new float4(0.068f, 0.092f, 0.041f, 0.2f), // built-up: its lawns
        60 => new float4(0.110f, 0.100f, 0.082f, 0f),   // bare
        70 => new float4(0.700f, 0.720f, 0.750f, 0f),   // snow and ice
        80 => new float4(0.015f, 0.030f, 0.040f, 0f),   // water
        90 => new float4(0.050f, 0.074f, 0.040f, 0.2f), // wetland
        95 => new float4(0.032f, 0.058f, 0.030f, 0.8f), // mangroves
        100 => new float4(0.090f, 0.095f, 0.060f, 0f),  // moss and lichen
        _ => new float4(0.078f, 0.100f, 0.044f, 0f),
    };
}
