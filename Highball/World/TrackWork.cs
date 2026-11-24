using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using RailWerkz.Core.Logging;

namespace Highball.World;

/// The route's finished track, made in the background and kept up with the route: read from the route's cache if it was saved from
/// this very route, otherwise built whole (TrackBuild, the ground shaped to carry it, the finer ground round the bridge ends, then every
/// chunk's meshes, those nearest Focus first) and saved there. Then each change to the route (Want) is built round where it was made
/// (LocalTrack: the lines, ground and chunks it touches, as a full build would make them), or the whole route again if that would reach
/// too far, and the cache brought up to date. Nothing waits on it: Store is there as soon as the ground is, and what's been built
/// again round an edit is handed over (TakeChange) to be shown.
public sealed class TrackWork
{
    private readonly string _folder;
    private readonly Highball.Track.TerrainTiles _raw;
    private volatile string _status = "";
    private volatile TrackStore? _store;
    private volatile bool _detailsDone;
    private volatile RouteState? _built;
    private volatile RouteState _wanted;
    private long _wantedAt = Stopwatch.GetTimestamp();
    private readonly SemaphoreSlim _wake = new(0);
    private readonly ConcurrentQueue<Change> _changes = new();

    /// The finished track's print, once it's in (read from the cache, or made by the build): what it's rebuilt round an edit from.
    private TrackPrint? _solved;

    /// Each local rebuild checked against a full one (HB_TRACKCHECK=1, TrackCheck).
    private static readonly bool Check = Environment.GetEnvironmentVariable("HB_TRACKCHECK") == "1";

    /// What it's doing now, for the status bar; empty once it's done.
    public string Status => _status;

    /// The track as drawn, once its ground's ready (some of its chunks and finer ground may still be coming); a new one once the route's
    /// been built whole again.
    public TrackStore? Store => _store;

    /// The finer ground round the bridge ends is all in.
    public bool DetailsDone => _detailsDone;

    /// The route the track shown (Store) is built from.
    public RouteState? Built => _built;

    /// The finished track's centre lines (made again after each build).
    public CentreLines? Centres => _centres;

    private volatile CentreLines? _centres;

    /// Where the camera is (world metres, x east, z south): the chunks nearest it are built first.
    public (double X, double Z) Focus { get; set; }

    /// What a rebuild round an edit changed, to be shown: the tiles of shaped ground, the finer ground's regions (gone and made), the
    /// chunks; and when the route changed to what's built (Stopwatch ticks).
    public sealed record Change(IReadOnlyList<CellId> Tiles, IReadOnlyList<NetworkLines.DetailRegion> Details, IReadOnlyList<TrackMeshes.ChunkKey> Chunks, long Since);

    public TrackWork(string routeFolder, RouteState route, (double X, double Z) focus)
    {
        (_folder, _wanted, Focus) = (routeFolder, route, focus);
        _raw = new Highball.Track.TerrainTiles(routeFolder);
        Task.Factory.StartNew(Run, TaskCreationOptions.LongRunning);
    }

    /// The route as it is now (main thread, every frame): built round what's changed, once what's before it is done.
    public void Want(RouteState route)
    {
        if (ReferenceEquals(route, _wanted))
            return;
        _wanted = route;
        Interlocked.Exchange(ref _wantedAt, Stopwatch.GetTimestamp());
        _wake.Release();
    }

    /// The next change built round an edit, to be shown (main thread).
    public Change? TakeChange() => _changes.TryDequeue(out var change) ? change : null;

    private void Run()
    {
        try
        {
            Open();
            while (true)
            {
                var (target, since) = (_wanted, Interlocked.Read(ref _wantedAt));
                if (ReferenceEquals(target, _built))
                    _wake.Wait();
                // (The same route again, as the session's confirmed it.)
                else if (target.Hash() == _built!.Hash())
                    _built = target;
                else
                    try
                    {
                        Rebuild(target, since);
                    }
                    catch (Exception e)
                    {
                        // (A rebuild round the edit that fails is no reason to stop building: the whole route's built instead.)
                        Log.Error($"Track: the rebuild round the edit failed, so the whole route's built: {e}");
                        BuildWhole(target, Stopwatch.StartNew());
                    }
            }
        }
        catch (Exception e)
        {
            Log.Error($"Track: {e}");
            _status = "";
        }
    }

    /// The track for the route as it was when the editor opened: from the cache, or built.
    private void Open()
    {
        _status = "Loading track";
        var clock = Stopwatch.StartNew();
        var route = _wanted;
        var path = TrackStore.PathFor(_folder);
        // (A cache of another route, which the editor doesn't save yet, is built round what differs, from the route it holds.)
        if (TrackStore.Open(path) is not { } cached || (cached.Hash == route.Hash() ? route : cached.Route()) is not { } from)
        {
            BuildWhole(route, clock);
            return;
        }

        // (Built when there were other materials: its chunks would be drawn in the wrong ones.)
        if (cached.Materials != SurfaceTextures.ListHash)
        {
            cached.Dispose();
            Log.Info("Track: the materials have changed since the track was built, so it's built again");
            BuildWhole(route, clock);
            return;
        }

        foreach (var (owner, number) in cached.Surfaces)
            SurfaceTextures.Use(owner, number);
        _detailsDone = true;
        (_store, _built) = (cached, from);
        var opened = clock.ElapsedMilliseconds;
        _status = "Reading the track's lines";
        _solved = cached.Print();
        _centres = CentreLines.Of(_solved, from);
        _status = "";
        Log.Info($"Track: read from {path} in {opened} ms ({cached.ChunkKeys.Count} chunks, {cached.Details.Count} detail regions), its lines in " +
                 $"{clock.ElapsedMilliseconds - opened} ms ({_solved.Lines.Count} lines, {_solved.Lines.Values.Sum(l => l.Count)} points)" +
                 (ReferenceEquals(from, route) ? "" : "; built from another route, rebuilt round what differs"));
    }

    /// Built round what's changed since the track was last built; whole again if that reaches too far.
    private void Rebuild(RouteState target, long since)
    {
        var clock = Stopwatch.StartNew();
        _status = "Rebuilding track";
        var local = LocalTrack.Rebuild(_solved!, _built!, target, _raw, TrackMeshes.ChunkSize, Log.Info);
        if (local is null)
        {
            BuildWhole(target, clock);
            return;
        }

        var solve = clock.ElapsedMilliseconds;
        var store = _store!;
        var samples = _raw.Samples;

        // The ground: each tile any of it's taken from the window's build in, its samples there as the window's lines shape them, the
        // rest as they were; and the finer ground round the bridge ends, region by region.
        local.ShapeGround(store.Shaped, (id, raw, change) =>
        {
            for (var k = 0; k < raw.Length; k++)
                raw[k] += change[k];
            store.PutShaped(id, change);
            store.PutCoarse(id, GroundSource.Coarsen(raw, samples));
        });
        var ground = clock.ElapsedMilliseconds;
        var regions = local.Build.Lines.DetailRegions.Where(local.Takes).ToList();
        var gone = store.Details.Where(local.Takes).Except(regions).ToList();
        local.Build.ShapeDetails((region, heights, _) => store.PutDetail(region, heights), local.Takes);
        foreach (var region in gone)
            store.RemoveDetail(region);
        store.Details = [.. store.Details.Where(r => !local.Takes(r)), .. regions];
        var details = clock.ElapsedMilliseconds;

        // The chunks, as the window's lines make them, on the ground as it is now.
        // (Only the crossings near what's built again: each one's deck takes a while to lay out, and it reaches no further than that.)
        var crossings = Crossings(target).Where(c =>
        {
            var p = target.Projection.Forward(new GeoPoint(c.Lat, c.Lon));
            var (x, z) = (p.East, -p.North);
            return local.Chunks.Any(k => x > k.X * TrackMeshes.ChunkSize - CrossingReach && x < (k.X + 1) * TrackMeshes.ChunkSize + CrossingReach &&
                                         z > k.Z * TrackMeshes.ChunkSize - CrossingReach && z < (k.Z + 1) * TrackMeshes.ChunkSize + CrossingReach);
        });
        var meshes = new TrackMeshes(local.Build.Lines, new ShapedGround(_raw, store), crossings, target.Projection);
        var laidOut = clock.ElapsedMilliseconds;
        var made = meshes.Chunks.Where(k => local.Chunks.Contains((k.X, k.Z))).ToHashSet();
        var chunks = local.Chunks.Select(c => new TrackMeshes.ChunkKey(c.X, c.Z)).ToList();
        Parallel.ForEach(chunks, key =>
        {
            if (!made.Contains(key))
            {
                store.RemoveChunk(key);
                return;
            }

            store.PutChunk(key, false, meshes.BuildFar(key));
            store.PutChunk(key, true, meshes.BuildNear(key));
        });
        store.ChunkKeys = [.. store.ChunkKeys.Where(k => !local.Chunks.Contains((k.X, k.Z))), .. made];
        store.Surfaces = SurfaceTextures.InUse();
        store.Materials = SurfaceTextures.ListHash;
        var meshed = clock.ElapsedMilliseconds;

        // The print, and the lines' shapes for drawing them picked.
        local.Apply(_solved!);
        foreach (var name in local.Gone)
            store.RemoveLine(name);
        foreach (var name in local.Changed)
            store.PutLine(_solved!.Lines[name]);
        store.PutThings(_solved!);
        store.PutWayLines(_solved!.WayLines(target.AllWays));

        store.PutRoute(target, _built);
        _built = target;
        _centres = CentreLines.Of(_solved!, target);
        _changes.Enqueue(new Change([.. local.Tiles], [.. gone, .. regions], chunks, since));
        var saving = clock.ElapsedMilliseconds;
        _status = "Saving track";
        store.SaveChanges(TrackStore.PathFor(_folder), target.Hash());
        Log.Info($"Track: rebuilt round the edit in {saving} ms (lines {solve}, ground {ground - solve} over {local.Tiles.Count} tiles, {regions.Count} detail regions " +
                 $"{details - ground}, {chunks.Count} chunks {meshed - details} (laid out {laidOut - details}), print {saving - meshed}), saved in {clock.ElapsedMilliseconds - saving} ms; {local.Summary}");
        _status = "";

        if (Check)
        {
            _status = "Checking the track against a full build";
            TrackCheck.Against(target, _raw, _solved!, store, local);
            _status = "";
        }
    }

    /// The whole route built (the first open, or a change that reaches too far to build round it), into a new store, and saved. Until
    /// it's done, a store already shown stays.
    private void BuildWhole(RouteState route, Stopwatch clock)
    {
        _status = "Building track: lines";
        var stages = new List<string>();
        var build = TrackBuild.Run(route, _raw, stage =>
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
        var first = _store is null;
        _status = "Building track: shaping the ground";
        var samples = _raw.Samples;
        build.ShapeGround((id, before, _, ground) =>
        {
            var change = new float[ground.Length];
            for (var k = 0; k < change.Length; k++)
                change[k] = ground[k] - before[k];
            store.PutShaped(id, change);
            store.PutCoarse(id, GroundSource.Coarsen(ground, samples));
        });
        var rest = _raw.Tiles.Where(t => store.Coarse(t) is null).ToArray();
        Parallel.ForEach(rest, t => store.PutCoarse(t, GroundSource.Coarsen(_raw.Load(t), samples)));
        store.Details = build.Lines.DetailRegions;
        var solved = TrackPrint.Of(build.Lines);
        foreach (var line in solved.Lines.Values)
            store.PutLine(line);
        store.PutThings(solved);
        store.PutWayLines(solved.WayLines(route.AllWays));
        store.PutRoute(route, null);
        var shaped = clock.Elapsed.TotalSeconds;
        if (first)
            (_store, _built) = (store, route);

        // The finer ground round the bridge ends, beside the chunks.
        var details = Task.Run(() =>
        {
            build.ShapeDetails((region, heights, _) => store.PutDetail(region, heights));
            if (first)
                _detailsDone = true;
        });

        _status = "Building track: meshes";
        var meshes = new TrackMeshes(build.Lines, new ShapedGround(_raw, store), Crossings(route), route.Projection);
        store.Surfaces = SurfaceTextures.InUse();
        store.Materials = SurfaceTextures.ListHash;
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
        var path = TrackStore.PathFor(_folder);
        store.Save(path, route.Hash());
        _centres = CentreLines.Of(solved, route);
        (_solved, _built, _store, _detailsDone) = (solved, route, store, true);
        Log.Info($"Track: built in {clock.Elapsed.TotalSeconds:0.0} s ({string.Join(", ", stages)}; ground shaped {shaped:0.0} s; " +
                 $"{keys.Count} chunks {chunked:0.0} s; {store.Details.Count} detail regions {detailed:0.0} s), saved to {path}, {store.Bytes / 1048576} MB");
        _status = "";
    }

    private static double Distance(TrackMeshes.ChunkKey k, double x, double z)
    {
        var (x0, z0) = (k.X * (double)TrackMeshes.ChunkSize, k.Z * (double)TrackMeshes.ChunkSize);
        var dx = Math.Max(0.0, Math.Max(x0 - x, x - (x0 + TrackMeshes.ChunkSize)));
        var dz = Math.Max(0.0, Math.Max(z0 - z, z - (z0 + TrackMeshes.ChunkSize)));
        return dx * dx + dz * dz;
    }

    /// How far from a chunk a crossing's deck can reach into it, metres (well past any deck's road gap and track cover).
    private const double CrossingReach = 200.0;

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
    public sealed class ShapedGround(Highball.Track.TerrainTiles raw, TrackStore store) : IGroundHeights
    {
        private readonly ConcurrentDictionary<CellId, Lazy<float[]>> _tiles = new();

        public float Spacing => raw.Spacing;
        public int Quads => raw.Samples - 1;

        public float[] Tile(CellId id) => _tiles.GetOrAdd(id, t => new Lazy<float[]>(() =>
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
