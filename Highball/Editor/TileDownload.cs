using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json;
using RailWerkz.Core.Logging;
using Highball.World;

namespace Highball.Editor;

/// Downloading a selection of tiles, in the background: each tile's heights from USGS's 3DEP (the route's projection asked for, so its
/// samples fall on the tile's own grid), its land cover from ESA WorldCover (WorldCover), and OpenStreetMap's track and roads in it (from
/// Overpass, cut to the tile), each tile written as it's done; with imagery, each 1 m tile's aerial photo too (USDA NAIP, from Microsoft's Planetary Computer: Naip;
/// a 1 m tile downloaded already gets only its photo, its heights left as they are). Tiles left to Auto are worked out first, from the track in them: 1 m where there's track of a kind ticked, 8 m round those
/// (their eight neighbours, without roads), and the rest dropped.
public sealed class TileDownload
{
    /// A tile asked for, at a detail, or (null) left to Auto.
    public readonly record struct Ask(Tile Tile, TileDetail? Detail);

    private readonly record struct Job(Tile Tile, TileDetail Detail, bool Roads);

    private sealed record Way(long Id, bool Track, byte Kind, double[] Points, OsmRoad? Road, OsmRail? Rail);

    /// A railway signal as OpenStreetMap has it, in the route's projection: the way it's for along the way it's on (forward, backward,
    /// both), what it is (main, distant, combined, minor), its number and where it stands (left, right, bridge...).
    private sealed record Signal(long Id, double X, double Y, string? Direction, string? Function, string? Ref, string? Position);

    internal static readonly string[] Overpass =
    [
        "https://overpass-api.de/api/interpreter",
        "https://maps.mail.ru/osm/tools/overpass/api/interpreter",
        "https://overpass.private.coffee/api/interpreter",
    ];

    private const string Terrain = "https://elevation.nationalmap.gov/arcgis/rest/services/3DEPElevation/ImageServer/exportImage";
    private const int TerrainAtOnce = 2;

    /// How many tiles' photos come at once.
    private const int PhotosAtOnce = 3;

    internal static readonly HttpClient Http = CreateClient();

    private readonly List<Ask> _asked;
    private readonly bool[] _roads, _track;
    private readonly bool _imagery;
    private readonly string[] _roadNames, _trackNames;
    private readonly Regions _regions;
    private readonly int _most;
    private readonly HashSet<Tile> _have, _haveFine;
    private readonly CancellationTokenSource _cancel = new();
    private readonly WorldCover _cover;
    private readonly Naip _naip;

    private int _total, _done, _failed, _photosFailed;
    private long _bytes;
    private volatile bool _finished;
    private volatile string? _error;
    private volatile Dictionary<Tile, TileDetail>? _worked;

    /// Tiles written, for the map to show as downloaded (taken off on the main thread).
    public readonly ConcurrentQueue<(Tile Tile, TileDetail Detail)> Written = new();

    /// Tiles whose photo's been written (taken off on the main thread): the ones downloaded already, and so done, among them.
    public readonly ConcurrentQueue<(Tile Tile, bool Had)> Photographed = new();

    public int Total => Volatile.Read(ref _total);
    public int Done => Volatile.Read(ref _done);
    public int Failed => Volatile.Read(ref _failed);
    public long Bytes => Interlocked.Read(ref _bytes);
    public bool Finished => _finished;
    public bool Cancelled => _cancel.IsCancellationRequested;

    /// Why it stopped short, if it did.
    public string? Error => _error;

    /// What Auto worked the selection out as, once it has (every tile to be downloaded, and its detail).
    public Dictionary<Tile, TileDetail>? Worked => _worked;

    /// (have: the tiles downloaded already and their detail, which Auto's 8 m tiles round the track leave as they are, and whose 1 m
    /// ones, with imagery, get only their photos.)
    public TileDownload(IEnumerable<Ask> asked, bool[] roads, bool[] track, string[] roadNames, string[] trackNames, Regions regions, int most,
        IReadOnlyDictionary<Tile, TileDetail> have, bool imagery)
    {
        (_asked, _roads, _track, _roadNames, _trackNames, _regions, _most, _have, _imagery) =
            ([.. asked], [.. roads], [.. track], roadNames, trackNames, regions, most, [.. have.Keys], imagery);
        _haveFine = [.. have.Where(h => h.Value == TileDetail.Fine).Select(h => h.Key)];
        _cover = new WorldCover(Http, Body);
        _naip = new Naip(Http, Body);
        _ = Task.Run(Run);
    }

    public void Cancel() => _cancel.Cancel();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(200) };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Highball");
        return client;
    }

    private async Task Run()
    {
        var token = _cancel.Token;
        try
        {
            var ways = new Dictionary<long, Way>();
            var signals = new Dictionary<long, Signal>();
            var fetched = new HashSet<Tile>();

            // (With imagery, the 1 m tiles downloaded already get only their photos: only 1 m tiles have photos.)
            var photosOnly = _imagery ? _asked.Select(a => a.Tile).Where(_haveFine.Contains).ToHashSet() : [];
            _asked.RemoveAll(a => photosOnly.Contains(a.Tile));

            // Auto's tiles worked out from the track in them, and in the tiles round them (one query for both): a tile round the
            // track that has track of its own is 1 m too, not 8 m.
            var jobs = new Dictionary<Tile, Job>();
            foreach (var ask in _asked)
                if (ask.Detail is { } detail)
                    jobs[ask.Tile] = new Job(ask.Tile, detail, true);
            var auto = _asked.Where(a => a.Detail is null).Select(a => a.Tile).ToList();
            if (auto.Count > 0)
            {
                var round = auto.SelectMany(t => Round(t)).Where(t => !jobs.ContainsKey(t) && !_have.Contains(t)).Except(auto).ToList();
                var (autoWays, autoSignals) = await Ways([.. auto, .. round], [], token);
                foreach (var way in autoWays)
                    ways[way.Id] = way;
                foreach (var signal in autoSignals)
                    signals[signal.Id] = signal;
                fetched.UnionWith(auto);
                fetched.UnionWith(round);
                bool HasTrack(Tile t) => ways.Values.Any(w => w.Track && _track[w.Kind] && Cut(w, t).Count > 0);
                var fine = auto.Where(HasTrack).ToHashSet();
                foreach (var tile in fine)
                    jobs[tile] = new Job(tile, TileDetail.Fine, true);
                foreach (var near in fine.SelectMany(t => Round(t)).Distinct())
                    if (!jobs.ContainsKey(near) && !_have.Contains(near))
                        jobs[near] = HasTrack(near) ? new Job(near, TileDetail.Fine, true) : new Job(near, TileDetail.Coarse, false);

                if (jobs.Count > _most)
                {
                    _error = $"With the 8 m tiles round the track, {jobs.Count} tiles: more than {_most}";
                    return;
                }

                _worked = jobs.ToDictionary(j => j.Key, j => j.Value.Detail);
            }

            if (jobs.Count == 0 && photosOnly.Count == 0)
            {
                _error = "No track of the kinds ticked in what's selected";
                return;
            }

            Volatile.Write(ref _total, jobs.Count + photosOnly.Count);
            using var photoGate = new SemaphoreSlim(PhotosAtOnce);
            var photos = photosOnly.Select(async tile =>
            {
                if (await PhotoOf(tile, photoGate, token))
                    Photographed.Enqueue((tile, true));
                Interlocked.Increment(ref _done);
            }).ToList();

            // OpenStreetMap's ways for the tiles not looked at yet (track), and roads for those that take them.
            var trackTiles = _track.Any(t => t) ? jobs.Keys.Where(t => !fetched.Contains(t)).ToList() : [];
            var roadTiles = _roads.Any(r => r) ? jobs.Values.Where(j => j.Roads).Select(j => j.Tile).ToList() : [];
            if (trackTiles.Count > 0 || roadTiles.Count > 0)
            {
                var (more, moreSignals) = await Ways(trackTiles, roadTiles, token);
                foreach (var way in more)
                    ways[way.Id] = way;
                foreach (var signal in moreSignals)
                    signals[signal.Id] = signal;
            }

            // Each tile's heights, a few at once, and the tile written as soon as they're in.
            using var gate = new SemaphoreSlim(TerrainAtOnce);
            await Task.WhenAll(jobs.Values.Select(async job =>
            {
                await gate.WaitAsync(token);
                try
                {
                    var heights = await Heights(job.Tile, job.Detail, token);
                    var cover = await _cover.Of(job.Tile, token);
                    var (trackWays, roadWays) = (new List<TileWay>(), new List<TileWay>());
                    foreach (var way in ways.Values)
                    {
                        if (way.Track ? !_track[way.Kind] : !job.Roads || !_roads[way.Kind])
                            continue;
                        foreach (var piece in Cut(way, job.Tile))
                            (way.Track ? trackWays : roadWays).Add(new TileWay(way.Id, way.Kind, piece, way.Road, way.Rail));
                    }

                    var roads = job.Roads ? _roadNames.Where((_, i) => _roads[i]).ToArray() : [];
                    var track = _trackNames.Where((_, i) => _track[i]).ToArray();
                    var tileSignals = SignalsIn(signals.Values, ways.Values, job.Tile);
                    token.ThrowIfCancellationRequested();
                    TileFiles.Write(job.Tile, job.Detail, _regions.OfTile(job.Tile), roads, track, heights, cover, trackWays, roadWays, tileSignals);
                    Written.Enqueue((job.Tile, job.Detail));
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    Log.Warn($"Tile {TileFiles.NameOf(job.Tile)}: {e.Message}");
                    Interlocked.Increment(ref _failed);
                    return;
                }
                finally
                {
                    gate.Release();
                }

                // (Its photo, once its heights are in: the next tile's heights come meanwhile.)
                if (_imagery && job.Detail == TileDetail.Fine && await PhotoOf(job.Tile, photoGate, token))
                    Photographed.Enqueue((job.Tile, false));
                Interlocked.Increment(ref _done);
            }).Concat(photos));

            var errors = new List<string>();
            if (Failed > 0)
                errors.Add(Failed == 1 ? "1 tile couldn't be downloaded" : $"{Failed} tiles couldn't be downloaded");
            if (_photosFailed > 0)
                errors.Add(_photosFailed == 1 ? "1 photo couldn't be downloaded" : $"{_photosFailed} photos couldn't be downloaded");
            if (errors.Count > 0)
                _error = string.Join("; ", errors);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception e)
        {
            Log.Warn($"Tiles: {e.Message}");
            _error = e is OverpassException ? e.Message : "The download failed";
        }
        finally
        {
            _finished = true;
        }
    }

    // --- OpenStreetMap's ways, from Overpass. ---

    private sealed class OverpassException(string message) : Exception(message);

    private const string RailwayFilter = "[\"railway\"~\"^(rail|abandoned|disused)$\"]";
    private const string HighwayFilter =
        "[\"highway\"~\"^(motorway|trunk|primary|secondary|tertiary)(_link)?$|^(residential|unclassified|living_street|service)$\"]";

    /// The ways of track and the railway signals in some tiles, and the ways of roads in others: one query, a box a tile (latitude and
    /// longitude round its corners), tried on each server in turn and again after a wait, longer each time, while they're busy.
    private async Task<(List<Way> Ways, List<Signal> Signals)> Ways(List<Tile> track, List<Tile> roads, CancellationToken token)
    {
        var query = new StringBuilder("[out:json][timeout:180];(");
        foreach (var tile in track)
        {
            query.Append("way").Append(RailwayFilter).Append(Box(tile)).Append(';');
            query.Append("node[\"railway\"=\"signal\"]").Append(Box(tile)).Append(';');
        }
        foreach (var tile in roads)
            query.Append("way").Append(HighwayFilter).Append(Box(tile)).Append(';');
        query.Append(");out tags geom;");

        var wait = TimeSpan.FromSeconds(3);
        for (var round = 0; round < 4; round++)
        {
            foreach (var server in Overpass)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    using var content = new FormUrlEncodedContent([new KeyValuePair<string, string>("data", query.ToString())]);
                    using var response = await Http.PostAsync(server, content, token);
                    if (!response.IsSuccessStatusCode)
                    {
                        Log.Warn($"Overpass {server}: {(int)response.StatusCode}");
                        continue;
                    }

                    var body = await Body(response, token);
                    if (Parse(body) is { } answer)
                        return answer;
                    Log.Warn($"Overpass {server}: an incomplete answer");
                }
                catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException && !token.IsCancellationRequested)
                {
                    Log.Warn($"Overpass {server}: {e.Message}");
                }
            }

            if (round < 3)
                await Task.Delay(wait, token);
            wait *= 2;
        }

        throw new OverpassException("OpenStreetMap's servers are busy: try again in a while");
    }

    /// A tile's box for Overpass: south, west, north, east, round its corners and the middles of its edges.
    internal static string Box(Tile tile)
    {
        var (s, w, n, e) = (double.MaxValue, double.MaxValue, double.MinValue, double.MinValue);
        for (var k = 0; k <= 4; k++)
            foreach (var (x, y) in (ReadOnlySpan<(double, double)>)[(k / 4.0, 0.0), (k / 4.0, 1.0), (0.0, k / 4.0), (1.0, k / 4.0)])
            {
                var (lat, lon) = Tiles.Inverse((tile.I + x) * Tiles.Size, (tile.J + y) * Tiles.Size);
                (s, w, n, e) = (Math.Min(s, lat), Math.Min(w, lon), Math.Max(n, lat), Math.Max(e, lon));
            }

        const double Pad = 0.0005;
        return string.Create(CultureInfo.InvariantCulture, $"({s - Pad:0.0000000},{w - Pad:0.0000000},{n + Pad:0.0000000},{e + Pad:0.0000000})");
    }

    /// Overpass's answer as ways and signals, in the route's projection; null if it stopped short (a remark that it ran out of time or
    /// memory).
    private static (List<Way>, List<Signal>)? Parse(byte[] body)
    {
        using var json = JsonDocument.Parse(body);
        var root = json.RootElement;
        if (root.TryGetProperty("remark", out var remark) && remark.GetString() is { } text && text.Contains("error", StringComparison.OrdinalIgnoreCase))
            return null;
        var (ways, signals) = (new List<Way>(), new List<Signal>());
        foreach (var element in root.GetProperty("elements").EnumerateArray())
        {
            // (A signal: where it is, and its tags.)
            if (element.GetProperty("type").GetString() == "node" && element.TryGetProperty("tags", out var nodeTags) && element.TryGetProperty("lat", out var lat))
            {
                string? NodeTag(string key) => nodeTags.TryGetProperty(key, out var v) ? v.GetString() : null;
                if (NodeTag("railway") != "signal")
                    continue;
                var (sx, sy) = Tiles.Forward(lat.GetDouble(), element.GetProperty("lon").GetDouble());
                var function = ((string[])["main", "combined", "distant", "minor"]).FirstOrDefault(f => NodeTag($"railway:signal:{f}") is not null);
                signals.Add(new Signal(element.GetProperty("id").GetInt64(), sx, sy, NodeTag("railway:signal:direction"), function,
                    NodeTag("railway:signal:ref") ?? NodeTag("ref"), NodeTag("railway:signal:position")));
                continue;
            }

            if (element.GetProperty("type").GetString() != "way" || !element.TryGetProperty("geometry", out var geometry) ||
                !element.TryGetProperty("tags", out var tags))
                continue;
            string? Tag(string key) => tags.TryGetProperty(key, out var v) ? v.GetString() : null;
            var (track, kind) = Tag("railway") is { } railway ? (true, TrackKind(railway, Tag("usage"), Tag("service"))) :
                Tag("highway") is { } highway ? (false, RoadKind(highway)) : (false, -1);
            if (kind < 0)
                continue;
            var points = new List<double>();
            foreach (var point in geometry.EnumerateArray())
            {
                if (point.ValueKind != JsonValueKind.Object)
                    continue;
                var (x, y) = Tiles.Forward(point.GetProperty("lat").GetDouble(), point.GetProperty("lon").GetDouble());
                points.Add(x);
                points.Add(y);
            }

            if (points.Count >= 4)
            {
                // (A road's name, route number, speed limit, lanes and whether it's one way, as tagged.)
                var road = track ? null : new OsmRoad(Tag("name"), Tag("ref"), Tag("maxspeed"),
                    int.TryParse(Tag("lanes"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var lanes) ? lanes : null,
                    Tag("oneway") is "yes" or "true" or "1" or "-1");
                // (A railway's speed limits, name, track number and operator, as tagged, and whether it's in a tunnel.)
                var rail = track ? new OsmRail(Tag("maxspeed"), Tag("maxspeed:forward"), Tag("maxspeed:backward"), Tag("name"),
                    Tag("railway:track_ref"), Tag("operator"), Tag("tunnel") is { } tunnel && tunnel != "no") : null;
                ways.Add(new Way(element.GetProperty("id").GetInt64(), track, (byte)kind, [.. points], road, rail));
            }
        }

        return (ways, signals);
    }

    /// The signals in a tile, each where it is in the tile's metres and the way it's for: along the railway it stands on (the one with a
    /// point within a metre of it), turned round if it's for the way backward; none for a signal on no railway downloaded.
    private static List<OsmSignal> SignalsIn(IEnumerable<Signal> signals, IEnumerable<Way> ways, Tile tile)
    {
        var (x0, y0) = (tile.I * Tiles.Size, tile.J * Tiles.Size);
        var found = new List<OsmSignal>();
        var rails = ways.Where(w => w.Track).ToList();
        foreach (var signal in signals)
        {
            if (signal.X < x0 || signal.X >= x0 + Tiles.Size || signal.Y < y0 || signal.Y >= y0 + Tiles.Size)
                continue;
            (double X, double Y)? along = null;
            var nearest = 1.0;
            foreach (var way in rails)
            {
                var p = way.Points;
                var count = p.Length / 2;
                for (var k = 0; k < count; k++)
                {
                    var d = Math.Abs(p[2 * k] - signal.X) + Math.Abs(p[2 * k + 1] - signal.Y);
                    if (d >= nearest)
                        continue;
                    var (a, b) = (Math.Max(k - 1, 0), Math.Min(k + 1, count - 1));
                    var (dx, dy) = (p[2 * b] - p[2 * a], p[2 * b + 1] - p[2 * a + 1]);
                    var length = Math.Sqrt(dx * dx + dy * dy);
                    if (length < 1e-6)
                        continue;
                    (nearest, along) = (d, (dx / length, dy / length));
                }
            }

            if (along is not { } way2)
                continue;
            var back = signal.Direction == "backward" ? -1.0 : 1.0;
            found.Add(new OsmSignal(signal.Id, (float)(signal.X - x0), (float)(signal.Y - y0), (float)(way2.X * back), (float)(way2.Y * back),
                signal.Direction == "both", signal.Function, signal.Ref, signal.Position));
        }

        return found;
    }

    /// Which of the Tiles window's track kinds a railway is: Main lines, Branch lines, Industrial, Yards, Sidings, Disused.
    private static int TrackKind(string railway, string? usage, string? service) => railway switch
    {
        "abandoned" or "disused" => 5,
        "rail" when usage == "industrial" => 2,
        "rail" when service == "yard" => 3,
        "rail" when service is "siding" or "spur" or "crossover" => 4,
        "rail" when usage is "branch" or "military" or "tourism" => 1,
        "rail" => 0,
        _ => -1,
    };

    /// Which of the Tiles window's road kinds a highway is: Highways, Major roads, Collectors, Local streets, Service roads.
    private static int RoadKind(string highway) => highway switch
    {
        "motorway" or "motorway_link" or "trunk" or "trunk_link" => 0,
        "primary" or "primary_link" => 1,
        "secondary" or "secondary_link" or "tertiary" or "tertiary_link" => 2,
        "residential" or "unclassified" or "living_street" => 3,
        "service" => 4,
        _ => -1,
    };

    /// The eight tiles round a tile.
    private static IEnumerable<Tile> Round(Tile tile)
    {
        for (var di = -1; di <= 1; di++)
            for (var dj = -1; dj <= 1; dj++)
                if (di != 0 || dj != 0)
                    yield return new Tile(tile.I + di, tile.J + dj);
    }

    /// A way cut to a tile: the pieces of it inside the tile's square, each its points in metres from the tile's south-west corner.
    private static List<float[]> Cut(Way way, Tile tile)
    {
        var (x0, y0) = (tile.I * Tiles.Size, tile.J * Tiles.Size);
        var pieces = new List<float[]>();
        List<float>? piece = null;
        var p = way.Points;
        for (var k = 0; k + 3 < p.Length; k += 2)
        {
            var (ax, ay, bx, by) = (p[k] - x0, p[k + 1] - y0, p[k + 2] - x0, p[k + 3] - y0);
            if (!Clip(ref ax, ref ay, ref bx, ref by, out var cutStart, out var cutEnd))
            {
                End();
                continue;
            }

            if (piece is null || cutStart)
            {
                End();
                piece = [(float)ax, (float)ay];
            }

            piece.Add((float)bx);
            piece.Add((float)by);
            if (cutEnd)
                End();
        }

        End();
        return pieces;

        void End()
        {
            if (piece is { Count: >= 4 })
                pieces.Add([.. piece]);
            piece = null;
        }
    }

    /// A segment clipped to the tile's square (Liang–Barsky); whether any of it's inside, and whether its start or end was cut.
    private static bool Clip(ref double ax, ref double ay, ref double bx, ref double by, out bool cutStart, out bool cutEnd)
    {
        var (t0, t1) = (0.0, 1.0);
        var (dx, dy) = (bx - ax, by - ay);
        (cutStart, cutEnd) = (false, false);
        foreach (var (q, r) in (ReadOnlySpan<(double, double)>)[(-dx, ax), (dx, Tiles.Size - ax), (-dy, ay), (dy, Tiles.Size - ay)])
        {
            if (q == 0.0)
            {
                if (r < 0.0)
                    return false;
                continue;
            }

            var t = r / q;
            if (q < 0.0)
            {
                if (t > t1)
                    return false;
                t0 = Math.Max(t0, t);
            }
            else
            {
                if (t < t0)
                    return false;
                t1 = Math.Min(t1, t);
            }
        }

        (cutStart, cutEnd) = (t0 > 0.0, t1 < 1.0);
        (ax, ay, bx, by) = (ax + dx * t0, ay + dy * t0, ax + dx * t1, ay + dy * t1);
        return true;
    }

    // --- Heights, from USGS 3DEP. ---

    /// A tile's heights: its samples a side, rows south to north, each the height (metres) at a whole number of spacings from its
    /// south-west corner. Asked for as an image a half spacing bigger all round, so each pixel's middle falls on a sample.
    private async Task<float[]> Heights(Tile tile, TileDetail detail, CancellationToken token)
    {
        var (samples, half) = (TileFiles.SamplesOf(detail), TileFiles.SpacingOf(detail) * 0.5);
        var (x0, y0) = (tile.I * Tiles.Size, tile.J * Tiles.Size);
        var url = string.Create(CultureInfo.InvariantCulture,
            $"{Terrain}?bbox={x0 - half},{y0 - half},{x0 + Tiles.Size + half},{y0 + Tiles.Size + half}&bboxSR=102004&imageSR=102004&size={samples},{samples}" +
            $"&format=tiff&pixelType=F32&noDataInterpretation=esriNoDataMatchAny&interpolation=RSP_BilinearInterpolation&compression=None&f=image");
        var wait = TimeSpan.FromSeconds(2);
        for (var attempt = 0; ; attempt++)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token);
                response.EnsureSuccessStatusCode();
                var image = Tiff.ReadFloats(await Body(response, token), out var width, out var height);
                if (width != samples || height != samples)
                    throw new InvalidDataException($"{width} x {height}, not {samples} x {samples}");
                var heights = new float[samples * samples];
                for (var row = 0; row < samples; row++)
                    for (var column = 0; column < samples; column++)
                    {
                        var h = image[(samples - 1 - row) * samples + column];
                        heights[row * samples + column] = float.IsFinite(h) && h > -1000f ? h : 0f;
                    }

                return heights;
            }
            catch (Exception e) when (attempt < 3 && !token.IsCancellationRequested &&
                                      e is HttpRequestException or TaskCanceledException or InvalidDataException or IOException)
            {
                Log.Warn($"Terrain {TileFiles.NameOf(tile)}: {e.Message}");
                await Task.Delay(wait, token);
                wait *= 2;
            }
        }
    }

    // --- Aerial photos, from USDA NAIP (Naip). ---

    /// A tile's aerial photo fetched and written (TileFiles.WriteImagery), a few tiles at once; whether it was (a failure's logged
    /// and counted, not thrown).
    private async Task<bool> PhotoOf(Tile tile, SemaphoreSlim gate, CancellationToken token)
    {
        await gate.WaitAsync(token);
        try
        {
            var photo = await _naip.Photo(tile, token);
            var (blocks, levels) = RailWerkz.Vulkan.BlockCompress.Chain(photo, TileFiles.ImageryPixels, TileFiles.ImageryPixels,
                RailWerkz.Vulkan.BlockCompress.Kind.Color);
            token.ThrowIfCancellationRequested();
            TileFiles.WriteImagery(tile, blocks, levels);
            return true;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Log.Warn($"Photo {TileFiles.NameOf(tile)}: {e.Message}");
            Interlocked.Increment(ref _photosFailed);
            return false;
        }
        finally
        {
            gate.Release();
        }
    }

    /// A response's body, counted into what's been downloaded as it comes.
    private async Task<byte[]> Body(HttpResponseMessage response, CancellationToken token)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(token);
        using var memory = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(buffer, token)) > 0)
        {
            memory.Write(buffer, 0, read);
            Interlocked.Add(ref _bytes, read);
        }

        return memory.ToArray();
    }
}

/// Just enough of TIFF to read an uncompressed image of 32-bit floats, one sample a pixel, in strips or tiles, either byte order.
internal static class Tiff
{
    public static float[] ReadFloats(byte[] data, out int width, out int height)
    {
        if (data.Length < 8 || !(data[0] == 'I' && data[1] == 'I' || data[0] == 'M' && data[1] == 'M'))
            throw new InvalidDataException("not a TIFF");
        var little = data[0] == 'I';
        uint U16(long at) => little ? (uint)(data[at] | data[at + 1] << 8) : (uint)(data[at] << 8 | data[at + 1]);
        uint U32(long at) => little ? (uint)(data[at] | data[at + 1] << 8 | data[at + 2] << 16 | data[at + 3] << 24) :
            (uint)(data[at] << 24 | data[at + 1] << 16 | data[at + 2] << 8 | data[at + 3]);
        if (U16(2) != 42)
            throw new InvalidDataException("not a TIFF");

        var tags = new Dictionary<uint, uint[]>();
        long ifd = U32(4);
        var count = U16(ifd);
        for (var k = 0; k < count; k++)
        {
            var at = ifd + 2 + k * 12;
            var (tag, type, n) = (U16(at), U16(at + 2), U32(at + 4));
            var size = type switch { 3 => 2u, 4 => 4u, _ => 0u };
            if (size == 0)
                continue;
            var values = new uint[n];
            var from = n * size <= 4 ? at + 8 : U32(at + 8);
            for (var v = 0; v < n; v++)
                values[v] = size == 2 ? U16(from + v * 2) : U32(from + v * 4);
            tags[tag] = values;
        }

        uint One(uint tag, uint fallback) => tags.TryGetValue(tag, out var v) && v.Length > 0 ? v[0] : fallback;
        (width, height) = ((int)One(256, 0), (int)One(257, 0));
        if (One(259, 1) != 1 || One(258, 32) != 32 || One(339, 1) != 3 || One(277, 1) != 1)
            throw new InvalidDataException("not uncompressed 32-bit floats");

        var pixels = new float[width * height];
        float F32(long at) => BitConverter.Int32BitsToSingle((int)U32(at));
        if (tags.TryGetValue(324, out var tileOffsets))
        {
            var (tw, th) = ((int)One(322, 0), (int)One(323, 0));
            var across = (width + tw - 1) / tw;
            for (var t = 0; t < tileOffsets.Length; t++)
            {
                var (left, top) = (t % across * tw, t / across * th);
                for (var y = 0; y < th && top + y < height; y++)
                    for (var x = 0; x < tw && left + x < width; x++)
                        pixels[(top + y) * width + left + x] = F32(tileOffsets[t] + ((long)y * tw + x) * 4);
            }
        }
        else
        {
            var offsets = tags[273];
            var rows = (int)One(278, (uint)height);
            for (var s = 0; s < offsets.Length; s++)
                for (var y = 0; y < rows && s * rows + y < height; y++)
                    for (var x = 0; x < width; x++)
                        pixels[(s * rows + y) * width + x] = F32(offsets[s] + ((long)y * width + x) * 4);
        }

        return pixels;
    }
}
