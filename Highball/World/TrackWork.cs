using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using RailWerkz.Core.Logging;

namespace Highball.World;

/// The route's finished track, made in the background: read from the route's cache if it was saved from this very route, otherwise
/// built (TrackBuild, the ground shaped to carry it, the finer ground round the bridge ends, then every chunk's meshes, those nearest
/// Focus first) and saved there for next time. Nothing waits on it: Store is there as soon as the ground is (at once from the cache),
/// and the chunks fill in as they're built.
public sealed class TrackWork
{
    private readonly string _folder;
    private readonly RouteState _route;
    private volatile string _status = "";
    private volatile TrackStore? _store;
    private volatile bool _detailsDone;

    /// What it's doing now, for the status bar; empty once it's done.
    public string Status => _status;

    /// The track as drawn, once its ground's ready (some of its chunks and finer ground may still be coming).
    public TrackStore? Store => _store;

    /// The finer ground round the bridge ends is all in.
    public bool DetailsDone => _detailsDone;

    /// Every chunk's built, and it's saved (or was read from the cache).
    public bool Finished { get; private set; }

    /// Where the camera is (world metres, x east, z south): the chunks nearest it are built first.
    public (double X, double Z) Focus { get; set; }

    public TrackWork(string routeFolder, RouteState route, (double X, double Z) focus)
    {
        (_folder, _route, Focus) = (routeFolder, route, focus);
        Task.Run(Run);
    }

    /// Which finished lines each way became: those through two or more of its nodes (or both, for a way of two), so the
    /// lines it only touches at a junction aren't counted.
    private Dictionary<long, int[]> WayLines(NetworkLines lines)
    {
        var byNode = new Dictionary<long, List<int>>();
        foreach (var line in lines.Lines)
            foreach (var (node, _) in line.Nodes)
                (byNode.TryGetValue(node, out var list) ? list : byNode[node] = []).Add(line.Index);

        var map = new Dictionary<long, int[]>();
        foreach (var way in _route.AllWays)
        {
            var counts = new Dictionary<int, int>();
            foreach (var node in way.Nodes.Distinct())
                if (byNode.TryGetValue(node, out var on))
                    foreach (var line in on)
                        counts[line] = counts.GetValueOrDefault(line) + 1;
            var found = counts.Where(c => c.Value >= Math.Min(2, way.Nodes.Length)).Select(c => c.Key).ToArray();
            if (found.Length > 0)
                map[way.Id] = found;
        }

        return map;
    }

    private void Run()
    {
        try
        {
            _status = "Loading track";
            var clock = Stopwatch.StartNew();
            var hash = _route.Hash();
            var path = TrackStore.PathFor(_folder);
            if (TrackStore.Open(path, hash) is { } cached)
            {
                foreach (var (owner, number) in cached.Surfaces)
                    SurfaceTextures.Use(owner, number);
                _detailsDone = true;
                _status = "";
                _store = cached;
                Finished = true;
                Log.Info($"Track: read from {path} in {clock.ElapsedMilliseconds} ms ({cached.ChunkKeys.Count} chunks, {cached.Details.Count} detail regions)");
                return;
            }

            Build(path, hash, clock);
        }
        catch (Exception e)
        {
            Log.Error($"Track: {e}");
            _status = "";
        }
    }

    private void Build(string path, ulong hash, Stopwatch clock)
    {
        _status = "Building track: lines";
        var raw = new Highball.Track.TerrainTiles(_folder);
        var stages = new List<string>();
        var build = TrackBuild.Run(_route, raw, stage =>
        {
            stages.Add($"{stage} {clock.Elapsed.TotalSeconds:0.0} s");
            _status = stage switch
            {
                "input" => "Building track: lines",
                "lines" => "Building track: sampling the ground",
                "ground sampled" => "Building track: profiles",
                "profiles" => "Building track: switches and bridges",
                _ => "Building track: shaping the ground",
            };
        });

        var store = new TrackStore();
        _status = "Building track: shaping the ground";
        var samples = raw.Samples;
        build.ShapeGround((id, before, _, ground) =>
        {
            var change = new float[ground.Length];
            for (var k = 0; k < change.Length; k++)
                change[k] = ground[k] - before[k];
            store.PutShaped(id, change);
            store.PutCoarse(id, GroundSource.Coarsen(ground, samples));
        });
        var rest = raw.Tiles.Where(t => store.Coarse(t) is null).ToArray();
        Parallel.ForEach(rest, t => store.PutCoarse(t, GroundSource.Coarsen(raw.Load(t), samples)));
        store.Details = build.Lines.DetailRegions;
        foreach (var line in build.Lines.Lines)
            store.PutLine(line);
        store.PutWayLines(WayLines(build.Lines));
        var shaped = clock.Elapsed.TotalSeconds;
        _store = store;

        // The finer ground round the bridge ends, beside the chunks.
        var details = Task.Run(() =>
        {
            build.ShapeDetails((region, heights, _) => store.PutDetail(region, heights));
            _detailsDone = true;
        });

        _status = "Building track: meshes";
        var meshes = new TrackMeshes(build.Lines, new ShapedGround(raw, store), Crossings(_route), _route.Projection);
        store.Surfaces = SurfaceTextures.InUse();
        var keys = meshes.Chunks.ToList();
        store.ChunkKeys = keys;
        var left = new HashSet<TrackMeshes.ChunkKey>(keys);
        var built = 0;
        bool Next(out TrackMeshes.ChunkKey key)
        {
            lock (left)
            {
                key = default;
                if (left.Count == 0)
                    return false;
                var (x, z) = Focus;
                key = left.MinBy(k => Distance(k, x, z));
                left.Remove(key);
                _status = $"Building track: meshes {built * 100 / Math.Max(keys.Count, 1)}%";
                built++;
                return true;
            }
        }

        Parallel.For(0, Math.Max(1, Environment.ProcessorCount - 1), _ =>
        {
            while (Next(out var key))
            {
                store.PutChunk(key, false, meshes.BuildFar(key));
                store.PutChunk(key, true, meshes.BuildNear(key));
            }
        });
        var chunked = clock.Elapsed.TotalSeconds;

        _status = "Building track: shaping the ground round the bridges";
        details.Wait();
        var detailed = clock.Elapsed.TotalSeconds;
        _status = "Building track: saving";
        store.Save(path, hash);
        Log.Info($"Track: built in {clock.Elapsed.TotalSeconds:0.0} s ({string.Join(", ", stages)}; ground shaped {shaped:0.0} s; " +
                 $"{keys.Count} chunks {chunked:0.0} s; {store.Details.Count} detail regions {detailed:0.0} s), saved to {path}, {store.Bytes / 1048576} MB");
        _status = "";
        Finished = true;
    }

    private static double Distance(TrackMeshes.ChunkKey k, double x, double z)
    {
        var (x0, z0) = (k.X * (double)TrackMeshes.ChunkSize, k.Z * (double)TrackMeshes.ChunkSize);
        var dx = Math.Max(0.0, Math.Max(x0 - x, x - (x0 + TrackMeshes.ChunkSize)));
        var dz = Math.Max(0.0, Math.Max(z0 - z, z - (z0 + TrackMeshes.ChunkSize)));
        return dx * dx + dz * dz;
    }

    /// v2's PlacedKind.GradeCrossing, as its objects carry it.
    private const int GradeCrossingKind = 2;

    /// The route's grade crossings, as v2 wrote them (its objects, carried).
    private static List<CrossingObject> Crossings(RouteState route)
    {
        var crossings = new List<CrossingObject>();
        foreach (var item in route.AllItems.Where(i => i.Kind == "object").OrderBy(i => i.Order))
        {
            using var doc = JsonDocument.Parse(item.Json);
            var o = doc.RootElement;
            if (!o.TryGetProperty("Kind"u8, out var kind) || kind.GetInt32() != GradeCrossingKind)
                continue;
            string? Text(string name) => o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            float Number(string name) => o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetSingle() : 0f;
            crossings.Add(new CrossingObject(o.GetProperty("Id"u8).GetInt64(), o.GetProperty("Lat"u8).GetDouble(), o.GetProperty("Lon"u8).GetDouble(),
                o.GetProperty("Heading"u8).GetDouble(), Number("Width"), (int)Number("Style"), Text("Surface"), Text("Fill")));
        }

        return crossings;
    }

    /// The ground as the track shapes it, exactly, for what's built on it (crossings' decks, bridges' piers): each tile as built and its
    /// change, read when first wanted and kept while the meshes are built.
    private sealed class ShapedGround(Highball.Track.TerrainTiles raw, TrackStore store) : IGroundHeights
    {
        private readonly ConcurrentDictionary<CellId, Lazy<float[]>> _tiles = new();

        public float Spacing => raw.Spacing;
        public int Quads => raw.Samples - 1;

        private float[] Tile(CellId id) => _tiles.GetOrAdd(id, t => new Lazy<float[]>(() =>
        {
            var heights = raw.Load(t);
            if (store.Shaped(t) is { } change)
                for (var k = 0; k < heights.Length; k++)
                    heights[k] += change[k];
            return heights;
        })).Value;

        public bool TryHeight(int gx, int gz, out float height)
        {
            if (!GroundSource.Locate(raw.Tiles, Quads, gx, gz, out var id, out var sx, out var sz))
            {
                height = 0f;
                return false;
            }

            height = Tile(id)[sz * raw.Samples + sx];
            return true;
        }

        public float HeightAt(double x, double z) => GroundSource.Bilinear(this, x, z);
    }
}
