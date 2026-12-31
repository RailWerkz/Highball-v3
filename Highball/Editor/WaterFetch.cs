using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json;
using RailWerkz.Core.IO;
using RailWerkz.Core.Logging;
using Highball.World;

namespace Highball.Editor;

/// Fetching the downloaded tiles' water from OpenStreetMap (Overpass), in the background, and baking its levels from the tiles' heights:
/// many tiles to a query, near ones together, each tile's Water.bin written as its batch comes in (WaterTile), so stopped part way it
/// carries on with those still without one.
///
/// Lakes, ponds and reservoirs (natural=water, landuse=reservoir) are areas at one level: the middle of the ground inside them near the
/// tile (USGS 3DEP is hydro-flattened: a lake's ground is its surface). Riverbanks and natural=water of rivers are river areas, taking
/// their levels from the waterways through them. Rivers, canals, streams and ditches (not in tunnels or culverts, not intermittent) are
/// lines, sampled every 8 m along: the lowest ground across each sample's width, a little over (just over where a wide river's flattened,
/// a stream's depth over its bed where it isn't), smoothed, then fitted so it only ever falls the way OSM draws it (downstream; turned
/// round where the ground says plainly it runs the other way). Each way's ends are pinned to a level worked out from the ground round
/// that point alone, so ways meeting end to end meet at the same level whichever batch, or tile, worked them out.
public sealed class WaterFetch
{
    /// How many tiles go in one query.
    private const int TilesPerQuery = 9;

    /// How far apart a line's samples are (metres).
    private const double Step = 8.0;

    private readonly List<Tile> _tiles;
    private readonly CancellationTokenSource _cancel = new();
    private int _done, _failed;
    private long _bytes;
    private volatile bool _finished;
    private volatile string? _error;

    /// Tiles whose Water.bin's been written (taken off on the main thread).
    public readonly ConcurrentQueue<Tile> Written = new();

    public int Total => _tiles.Count;
    public int Done => Volatile.Read(ref _done);
    public int Failed => Volatile.Read(ref _failed);
    public long Bytes => Interlocked.Read(ref _bytes);
    public bool Finished => _finished;
    public bool Cancelled => _cancel.IsCancellationRequested;

    /// Why it stopped short, if it did.
    public string? Error => _error;

    public WaterFetch(IEnumerable<Tile> tiles)
    {
        _tiles = [.. tiles.Distinct().OrderBy(t => t.J).ThenBy(t => t.I)];
        _ = Task.Run(Run);
    }

    public void Cancel() => _cancel.Cancel();

    /// The downloaded tiles without their water fetched yet.
    public static List<Tile> Missing(IReadOnlyDictionary<Tile, TileDetail> downloaded) =>
        [.. downloaded.Keys.Where(t => !File.Exists(Path.Combine(TileFiles.FolderOf(t), WaterTile.FileName)))];

    /// Tiles just downloaded and, round them, those with their water fetched already (whose levels near the new ones may change with
    /// the new ground).
    public static List<Tile> After(IEnumerable<Tile> written, IReadOnlyDictionary<Tile, TileDetail> downloaded)
    {
        var tiles = new HashSet<Tile>(written);
        foreach (var tile in tiles.ToList())
            for (var dj = -1; dj <= 1; dj++)
                for (var di = -1; di <= 1; di++)
                {
                    var near = new Tile(tile.I + di, tile.J + dj);
                    if (downloaded.ContainsKey(near) && File.Exists(Path.Combine(TileFiles.FolderOf(near), WaterTile.FileName)))
                        tiles.Add(near);
                }
        return [.. tiles];
    }

    private async Task Run()
    {
        var token = _cancel.Token;
        var ground = new Ground();
        try
        {
            for (var at = 0; at < _tiles.Count; at += TilesPerQuery)
            {
                var batch = _tiles.GetRange(at, Math.Min(TilesPerQuery, _tiles.Count - at));
                var answer = await Query(batch, token);
                var lines = answer.Lines.Select(l => Bake(l, ground)).OfType<Baked>().ToList();
                foreach (var tile in batch)
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        var path = Path.Combine(TileFiles.FolderOf(tile), WaterTile.FileName);
                        WaterTile.Write(path + ".part", In(answer, lines, tile, ground));
                        File.Move(path + ".part", path, true);
                        Interlocked.Increment(ref _done);
                        Written.Enqueue(tile);
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                        Log.Warn($"Water {TileFiles.NameOf(tile)}: {e.Message}");
                        Interlocked.Increment(ref _failed);
                    }
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception e)
        {
            Log.Warn($"Water: {e}");
            _error = e is OverpassBusy ? e.Message : "Fetching water failed";
        }
        finally
        {
            _finished = true;
        }
    }

    private sealed class OverpassBusy(string message) : Exception(message);

    /// An area of water as OpenStreetMap has it: lake or river area, its rings in the route's metres (x east, z south).
    private sealed record Area(WaterKind Kind, List<(double X, double Z)[]> Rings);

    /// A waterway as OpenStreetMap has it: its kind, width and points in the route's metres, in the order drawn.
    private sealed record Line(WaterKind Kind, float Width, (double X, double Z)[] Points);

    private sealed record Answer(List<Area> Areas, List<Line> Lines);

    /// A waterway with its levels: points every Step along it, falling.
    private sealed record Baked(WaterKind Kind, float Width, (double X, double Z)[] Points, float[] Levels);

    /// The water in and round some tiles: one query, a box a tile, and the areas each tile's middle is inside (a big lake's middle has
    /// none of its edges in the box), tried on each server in turn and again after a wait, longer each time, while they're busy.
    private async Task<Answer> Query(List<Tile> tiles, CancellationToken token)
    {
        var query = new StringBuilder("[out:json][timeout:180];(");
        foreach (var box in tiles.Select(TileDownload.Box))
            query.Append("way[\"natural\"=\"water\"]").Append(box).Append(';')
                .Append("relation[\"natural\"=\"water\"]").Append(box).Append(';')
                .Append("way[\"waterway\"=\"riverbank\"]").Append(box).Append(';')
                .Append("relation[\"waterway\"=\"riverbank\"]").Append(box).Append(';')
                .Append("way[\"landuse\"=\"reservoir\"]").Append(box).Append(';')
                .Append("relation[\"landuse\"=\"reservoir\"]").Append(box).Append(';')
                .Append("way[\"waterway\"~\"^(river|stream|canal|ditch|drain)$\"]").Append(box).Append(';');
        foreach (var tile in tiles)
        {
            var (lat, lon) = Tiles.Inverse((tile.I + 0.5) * Tiles.Size, (tile.J + 0.5) * Tiles.Size);
            var at = string.Create(CultureInfo.InvariantCulture, $"({lat:0.0000000},{lon:0.0000000})");
            query.Append("is_in").Append(at).Append("->.a;")
                .Append("way(pivot.a)[\"natural\"=\"water\"];relation(pivot.a)[\"natural\"=\"water\"];")
                .Append("way(pivot.a)[\"waterway\"=\"riverbank\"];relation(pivot.a)[\"waterway\"=\"riverbank\"];")
                .Append("way(pivot.a)[\"landuse\"=\"reservoir\"];relation(pivot.a)[\"landuse\"=\"reservoir\"];");
        }
        query.Append(");out geom;");

        var wait = TimeSpan.FromSeconds(3);
        for (var round = 0; round < 4; round++)
        {
            foreach (var server in TileDownload.Overpass)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    using var content = new FormUrlEncodedContent([new KeyValuePair<string, string>("data", query.ToString())]);
                    using var response = await TileDownload.Http.PostAsync(server, content, token);
                    if (!response.IsSuccessStatusCode)
                    {
                        Log.Warn($"Overpass {server}: {(int)response.StatusCode}");
                        continue;
                    }

                    var body = await response.Content.ReadAsByteArrayAsync(token);
                    Interlocked.Add(ref _bytes, body.Length);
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

        throw new OverpassBusy("OpenStreetMap's servers are busy: try again in a while");
    }

    /// Overpass's answer as areas and lines in the route's projection; null if it stopped short.
    private static Answer? Parse(byte[] body)
    {
        using var json = JsonDocument.Parse(body);
        var root = json.RootElement;
        if (root.TryGetProperty("remark", out var remark) && remark.GetString() is { } text && text.Contains("error", StringComparison.OrdinalIgnoreCase))
            return null;
        // (A key twice over keeps its last: Overpass passes some on as they're in the data.)
        static Dictionary<string, string> TagsOf(JsonElement element)
        {
            var tags = new Dictionary<string, string>();
            if (element.TryGetProperty("tags", out var all))
                foreach (var tag in all.EnumerateObject())
                    tags[tag.Name] = tag.Value.ValueKind == JsonValueKind.String ? tag.Value.GetString() ?? "" : tag.Value.ToString();
            return tags;
        }
        static (double Lat, double Lon)[] Geometry(JsonElement element) =>
            element.TryGetProperty("geometry", out var geometry) && geometry.ValueKind == JsonValueKind.Array
                ? [.. geometry.EnumerateArray().Where(p => p.ValueKind == JsonValueKind.Object).Select(p => (p.GetProperty("lat").GetDouble(), p.GetProperty("lon").GetDouble()))]
                : [];
        static (double X, double Z) Place((double Lat, double Lon) at)
        {
            var (x, north) = Tiles.Forward(at.Lat, at.Lon);
            return (x, -north);
        }

        var (areas, lines) = (new List<Area>(), new List<Line>());
        var seen = new HashSet<(string, long)>();
        foreach (var element in root.GetProperty("elements").EnumerateArray())
        {
            var type = element.GetProperty("type").GetString() ?? "";
            if (!seen.Add((type, element.GetProperty("id").GetInt64())))
                continue;
            var tags = TagsOf(element);
            if (tags.GetValueOrDefault("intermittent") == "yes" || tags.GetValueOrDefault("seasonal") == "yes")
                continue;

            if (type == "way" && tags.GetValueOrDefault("waterway") is "river" or "stream" or "canal" or "ditch" or "drain" && !tags.ContainsKey("area"))
            {
                if (tags.ContainsKey("tunnel") || tags.GetValueOrDefault("covered") == "yes" || tags.GetValueOrDefault("location") == "underground")
                    continue;
                var kind = tags["waterway"] switch
                {
                    "river" => WaterKind.River,
                    "canal" => WaterKind.Canal,
                    "stream" => WaterKind.Stream,
                    _ => WaterKind.Ditch,
                };
                var points = Geometry(element).Select(Place).ToArray();
                if (points.Length >= 2)
                    lines.Add(new Line(kind, WidthOf(tags.GetValueOrDefault("width"), kind), points));
                continue;
            }

            if (tags.GetValueOrDefault("natural") != "water" && tags.GetValueOrDefault("waterway") != "riverbank" && tags.GetValueOrDefault("landuse") != "reservoir")
                continue;
            if (tags.GetValueOrDefault("covered") == "yes")
                continue;
            var river = tags.GetValueOrDefault("waterway") == "riverbank" ||
                        tags.GetValueOrDefault("water") is "river" or "stream" or "canal" or "ditch" or "drain" or "rapids" or "stream_pool";
            List<(double Lat, double Lon)[]> parts;
            if (type == "way")
                parts = Geometry(element) is { Length: >= 2 } ring ? [ring] : [];
            else if (type == "relation" && element.TryGetProperty("members", out var members))
                parts = [.. members.EnumerateArray().Where(m => m.GetProperty("type").GetString() == "way").Select(Geometry).Where(g => g.Length >= 2)];
            else
                continue;
            var rings = Rings(parts).Select(r => r.Select(Place).ToArray()).Where(r => r.Length >= 3).ToList();
            if (rings.Count > 0)
                areas.Add(new Area(river ? WaterKind.RiverArea : WaterKind.Lake, rings));
        }

        return new Answer(areas, lines);
    }

    /// A waterway's width: its width tag in metres where it has one that reads, else its kind's.
    private static float WidthOf(string? tag, WaterKind kind)
    {
        if (tag is { Length: > 0 } &&
            float.TryParse(tag.Replace("m", "", StringComparison.OrdinalIgnoreCase).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var width) &&
            width is > 0.3f and < 2000f)
            return width;
        return kind switch { WaterKind.River => 20f, WaterKind.Canal => 10f, WaterKind.Stream => 3f, _ => 2f };
    }

    /// A relation's ways joined end to end into closed rings. One that won't close is left out: closed straight across, it would take in
    /// whatever land lies between its ends.
    private static List<(double Lat, double Lon)[]> Rings(List<(double Lat, double Lon)[]> parts)
    {
        var rings = new List<(double, double)[]>();
        var open = new List<List<(double Lat, double Lon)>>();
        foreach (var part in parts)
        {
            if (part[0] == part[^1])
                rings.Add(part);
            else
                open.Add([.. part]);
        }

        while (open.Count > 0)
        {
            var ring = open[0];
            open.RemoveAt(0);
            var joined = true;
            while (ring[0] != ring[^1] && joined)
            {
                joined = false;
                for (var k = 0; k < open.Count; k++)
                {
                    var other = open[k];
                    if (other[0] == ring[^1])
                        ring.AddRange(other.Skip(1));
                    else if (other[^1] == ring[^1])
                        ring.AddRange(Enumerable.Reverse(other).Skip(1));
                    else if (other[^1] == ring[0])
                        ring.InsertRange(0, other.Take(other.Count - 1));
                    else if (other[0] == ring[0])
                        ring.InsertRange(0, Enumerable.Reverse(other).Take(other.Count - 1));
                    else
                        continue;
                    open.RemoveAt(k);
                    joined = true;
                    break;
                }
            }
            if (ring[0] == ring[^1])
                rings.Add([.. ring]);
        }

        return rings;
    }

    /// A waterway's levels: its points every Step, each the lowest ground across its width a little over, smoothed and fitted to fall
    /// along it between its ends' pins. Null where there's no ground under it at all.
    private static Baked? Bake(Line line, Ground ground)
    {
        var points = Resample(line.Points);
        var n = points.Count;
        var half = Math.Max(line.Width * 0.5, 1.5);
        var depth = line.Width >= 15f ? 0.1f : Math.Clamp(0.25f + 0.04f * line.Width, 0.3f, 0.8f);
        var target = new float[n];
        for (var k = 0; k < n; k++)
        {
            var (ax, az) = points[Math.Max(k - 1, 0)];
            var (bx, bz) = points[Math.Min(k + 1, n - 1)];
            var (dx, dz) = (bx - ax, bz - az);
            var length = Math.Sqrt(dx * dx + dz * dz);
            var (nx, nz) = length > 0 ? (-dz / length, dx / length) : (1.0, 0.0);
            var low = float.NaN;
            foreach (var t in (ReadOnlySpan<double>)[-1.0, -0.5, 0.0, 0.5, 1.0])
                if (ground.At(points[k].X + nx * half * t, points[k].Z + nz * half * t) is var h && !float.IsNaN(h) && (float.IsNaN(low) || h < low))
                    low = h;
            target[k] = low + depth;
        }

        if (target.All(float.IsNaN))
            return null;
        var (start, end) = (Pin(points[0], ground), Pin(points[^1], ground));
        // (Drawn plainly uphill: OSM's drawn it the wrong way round.)
        if (!float.IsNaN(start) && !float.IsNaN(end) && start < end - 3f)
        {
            points.Reverse();
            Array.Reverse(target);
            (start, end) = (end, start);
        }

        Fill(target);
        target = Median(target, 4);
        // (The pins weigh in with the samples, as many as Pinned of them each, so a pin a little off the line's own ground pulls only its
        // end, not the whole line, under it.)
        var weights = new float[n];
        Array.Fill(weights, 1f);
        // (A pin well off the line's own level is no use: the end's up on a culvert's bank, say, and would hold the whole line up there.)
        var own = (float[])target.Clone();
        Fall(own, weights);
        if (Math.Abs(start - own[0]) > PinOff)
            start = float.NaN;
        if (Math.Abs(end - own[^1]) > PinOff)
            end = float.NaN;
        if (!float.IsNaN(start))
            (target[0], weights[0]) = (start, Pinned);
        if (!float.IsNaN(end))
            (target[^1], weights[^1]) = (end, Pinned);
        Fall(target, weights);
        for (var pass = 0; pass < 2; pass++)
            target = Mean(target, 2);
        if (float.IsNaN(start))
            start = target[0];
        if (float.IsNaN(end))
            end = target[^1];
        if (start < end)
            (start, end) = ((start + end) * 0.5f, (start + end) * 0.5f);
        for (var k = 0; k < n; k++)
            target[k] = Math.Clamp(target[k], end, start);
        (target[0], target[^1]) = (start, end);
        return new Baked(line.Kind, line.Width, [.. points], target);
    }

    /// A level for a waterway's end worked out from the ground round that point alone (a tenth of the way up the ground within 10 m), so
    /// every way meeting there gets the same: just over it where the lower half of it is dead flat (hydro-flattened water, flatter than
    /// any field), a stream's depth over it where it isn't.
    private static float Pin((double X, double Z) at, Ground ground)
    {
        var heights = new List<float>();
        for (var dz = -10; dz <= 10; dz += 2)
            for (var dx = -10; dx <= 10; dx += 2)
                if (dx * dx + dz * dz <= 100 && ground.At(at.X + dx, at.Z + dz) is var h && !float.IsNaN(h))
                    heights.Add(h);
        if (heights.Count < 8)
            return float.NaN;
        heights.Sort();
        var low = heights[heights.Count / 10];
        return low + (heights[heights.Count / 2] - low < 0.05f ? 0.1f : 0.35f);
    }

    /// A line's points every Step along it (its ends kept).
    private static List<(double X, double Z)> Resample((double X, double Z)[] line)
    {
        var points = new List<(double, double)> { line[0] };
        var carried = 0.0;
        for (var k = 0; k + 1 < line.Length; k++)
        {
            var (a, b) = (line[k], line[k + 1]);
            var length = Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Z - a.Z) * (b.Z - a.Z));
            var along = Step - carried;
            while (along < length)
            {
                var t = along / length;
                points.Add((a.X + (b.X - a.X) * t, a.Z + (b.Z - a.Z) * t));
                along += Step;
            }
            carried = length - (along - Step);
        }
        if (points[^1] != line[^1])
            points.Add(line[^1]);
        return points;
    }

    /// Gaps (NaN) filled from the samples either side.
    private static void Fill(float[] values)
    {
        var last = -1;
        for (var k = 0; k < values.Length; k++)
        {
            if (float.IsNaN(values[k]))
                continue;
            if (last < 0)
                Array.Fill(values, values[k], 0, k);
            else
                for (var m = last + 1; m < k; m++)
                    values[m] = values[last] + (values[k] - values[last]) * (m - last) / (k - last);
            last = k;
        }
        if (last >= 0)
            Array.Fill(values, values[last], last + 1, values.Length - last - 1);
    }

    private static float[] Median(float[] values, int reach)
    {
        var result = new float[values.Length];
        var window = new List<float>();
        for (var k = 0; k < values.Length; k++)
        {
            window.Clear();
            for (var m = Math.Max(k - reach, 0); m <= Math.Min(k + reach, values.Length - 1); m++)
                window.Add(values[m]);
            window.Sort();
            result[k] = window[window.Count / 2];
        }
        return result;
    }

    private static float[] Mean(float[] values, int reach)
    {
        var result = new float[values.Length];
        for (var k = 0; k < values.Length; k++)
        {
            var (sum, count) = (0f, 0);
            for (var m = Math.Max(k - reach, 0); m <= Math.Min(k + reach, values.Length - 1); m++)
                (sum, count) = (sum + values[m], count + 1);
            result[k] = sum / count;
        }
        return result;
    }

    /// How many samples a pinned end weighs as.
    private const float Pinned = 12f;

    /// How far (metres) a pin may be from the line's own level at that end and still hold it.
    private const float PinOff = 1f;

    /// The nearest fit (least absolute error) that never rises along it: runs that rise pooled to their middle value, so a hump (the bank
    /// over a culvert no one's tagged) or a pit doesn't pull the water either side of it up or down, as their mean would.
    private static void Fall(float[] values, float[] weights)
    {
        var pools = new List<(List<float> Sorted, int Count)>();
        static float Middle(List<float> sorted) => (sorted[(sorted.Count - 1) / 2] + sorted[sorted.Count / 2]) * 0.5f;
        for (var k = 0; k < values.Length; k++)
        {
            pools.Add(([.. Enumerable.Repeat(values[k], (int)weights[k])], 1));
            while (pools.Count > 1 && Middle(pools[^1].Sorted) > Middle(pools[^2].Sorted))
            {
                var ((a, countA), (b, countB)) = (pools[^2], pools[^1]);
                var merged = new List<float>(a.Count + b.Count);
                var (m, n) = (0, 0);
                while (m < a.Count || n < b.Count)
                    merged.Add(n >= b.Count || m < a.Count && a[m] <= b[n] ? a[m++] : b[n++]);
                pools.RemoveAt(pools.Count - 1);
                pools[^1] = (merged, countA + countB);
            }
        }
        var at = 0;
        foreach (var (sorted, count) in pools)
        {
            Array.Fill(values, Middle(sorted), at, count);
            at += count;
        }
    }

    /// One tile's share: the areas cut to it and its margin (a lake given its level from the ground inside it near the tile), and each
    /// stretch of a line in it and its margin, with one point past each end, in metres from its north-west corner.
    private static WaterTile In(Answer answer, List<Baked> lines, Tile tile, Ground ground)
    {
        var (x0, z0) = (tile.I * Tiles.Size, -(tile.J + 1) * Tiles.Size);
        (float X, float Z) Local((double X, double Z) p) => ((float)(p.X - x0), (float)(p.Z - z0));
        const double margin = WaterTile.Margin;
        bool Inside((double X, double Z) p) =>
            p.X >= x0 - margin && p.X <= x0 + Tiles.Size + margin && p.Z >= z0 - margin && p.Z <= z0 + Tiles.Size + margin;

        var areas = new List<WaterArea>();
        foreach (var area in answer.Areas)
        {
            var rings = area.Rings.Select(r => Clip(r.Select(Local).ToArray(), (float)-margin, (float)(Tiles.Size + margin))).Where(r => r.Length >= 3).ToArray();
            if (rings.Length == 0)
                continue;
            var level = float.NaN;
            if (area.Kind == WaterKind.Lake)
            {
                level = LakeLevel(area, x0, z0, ground);
                if (float.IsNaN(level))
                    continue;
            }
            areas.Add(new WaterArea(area.Kind, level, rings));
        }

        var cut = new List<WaterLine>();
        foreach (var line in lines)
            for (var k = 0; k < line.Points.Length; k++)
            {
                if (!Inside(line.Points[k]))
                    continue;
                var end = k;
                while (end + 1 < line.Points.Length && Inside(line.Points[end + 1]))
                    end++;
                var (from, to) = (Math.Max(k - 1, 0), Math.Min(end + 1, line.Points.Length - 1));
                var points = new (float, float, float)[to - from + 1];
                for (var m = from; m <= to; m++)
                {
                    var (x, z) = Local(line.Points[m]);
                    points[m - from] = (x, z, line.Levels[m]);
                }
                if (points.Length >= 2)
                    cut.Add(new WaterLine(line.Kind, line.Width, points));
                k = end;
            }

        return new WaterTile(areas, cut);
    }

    /// A lake's level: the middle of the ground on a lattice inside it within 512 m of the tile (a lake's ground is flat at its surface in
    /// 3DEP, so wherever it's read it's the same), a little over. NaN where there's no ground known inside it there.
    private static float LakeLevel(Area area, double x0, double z0, Ground ground)
    {
        const double near = 512.0;
        var (minX, maxX) = (Math.Max(area.Rings.Min(r => r.Min(p => p.X)), x0 - near), Math.Min(area.Rings.Max(r => r.Max(p => p.X)), x0 + Tiles.Size + near));
        var (minZ, maxZ) = (Math.Max(area.Rings.Min(r => r.Min(p => p.Z)), z0 - near), Math.Min(area.Rings.Max(r => r.Max(p => p.Z)), z0 + Tiles.Size + near));
        if (minX >= maxX || minZ >= maxZ)
            return float.NaN;
        var step = Math.Max(8.0, Math.Sqrt((maxX - minX) * (maxZ - minZ) / 3000.0));
        var heights = new List<float>();
        var crossings = new List<double>();
        for (var z = minZ + step * 0.5; z < maxZ; z += step)
        {
            crossings.Clear();
            foreach (var ring in area.Rings)
                for (var k = 0; k < ring.Length; k++)
                {
                    var (a, b) = (ring[k], ring[(k + 1) % ring.Length]);
                    if ((a.Z <= z) != (b.Z <= z))
                        crossings.Add(a.X + (z - a.Z) / (b.Z - a.Z) * (b.X - a.X));
                }
            crossings.Sort();
            for (var c = 0; c + 1 < crossings.Count; c += 2)
                for (var x = minX + step * 0.5; x < maxX; x += step)
                    if (x >= crossings[c] && x <= crossings[c + 1] && ground.At(x, z) is var h && !float.IsNaN(h))
                        heights.Add(h);
        }
        if (heights.Count == 0)
            return float.NaN;
        heights.Sort();
        return heights[heights.Count / 2] + 0.05f;
    }

    /// A ring cut to a square (Sutherland-Hodgman): what's of it inside, edges along the square where it's cut.
    private static (float X, float Z)[] Clip((float X, float Z)[] ring, float low, float high)
    {
        var points = new List<(float X, float Z)>(ring);
        foreach (var (axis, bound, keepBelow) in (ReadOnlySpan<(int, float, bool)>)[(0, low, false), (0, high, true), (1, low, false), (1, high, true)])
        {
            if (points.Count == 0)
                break;
            var input = points;
            points = new List<(float X, float Z)>(input.Count);
            for (var k = 0; k < input.Count; k++)
            {
                var (a, b) = (input[k], input[(k + 1) % input.Count]);
                var (va, vb) = (axis == 0 ? a.X : a.Z, axis == 0 ? b.X : b.Z);
                var (ina, inb) = (keepBelow ? va <= bound : va >= bound, keepBelow ? vb <= bound : vb >= bound);
                if (ina)
                    points.Add(a);
                if (ina != inb)
                {
                    var t = (bound - va) / (vb - va);
                    points.Add((a.X + (b.X - a.X) * t, a.Z + (b.Z - a.Z) * t));
                }
            }
        }
        return [.. points];
    }

    /// The downloaded tiles' ground, read as it's asked for (each tile's Heights.bin, the last few kept): NaN where no tile's downloaded.
    private sealed class Ground
    {
        private const int Kept = 16;
        private readonly Dictionary<Tile, (float[] Heights, int Samples, float Spacing)?> _tiles = [];
        private readonly LinkedList<Tile> _order = new();
        private readonly Dictionary<Tile, TileFiles.TileEntry> _known = TileFiles.Known();

        /// The ground at a point in the route's metres (x east, z south).
        public float At(double x, double z)
        {
            var north = -z;
            var tile = new Tile((int)Math.Floor(x / Tiles.Size), (int)Math.Floor(north / Tiles.Size));
            if (Heights(tile) is not var (heights, samples, spacing))
                return float.NaN;
            var (fx, fy) = ((x - tile.I * Tiles.Size) / spacing, (north - tile.J * Tiles.Size) / spacing);
            var (ix, iy) = (Math.Clamp((int)fx, 0, samples - 2), Math.Clamp((int)fy, 0, samples - 2));
            var (tx, ty) = ((float)Math.Clamp(fx - ix, 0, 1), (float)Math.Clamp(fy - iy, 0, 1));
            var at = iy * samples + ix;
            var bottom = heights[at] + (heights[at + 1] - heights[at]) * tx;
            var top = heights[at + samples] + (heights[at + samples + 1] - heights[at + samples]) * tx;
            return bottom + (top - bottom) * ty;
        }

        private (float[] Heights, int Samples, float Spacing)? Heights(Tile tile)
        {
            if (_tiles.TryGetValue(tile, out var held))
            {
                _order.Remove(tile);
                _order.AddFirst(tile);
                return held;
            }

            held = null;
            if (_known.ContainsKey(tile))
                try
                {
                    using var r = Files.OpenDeflated(Path.Combine(TileFiles.FolderOf(tile), "Heights.bin"), "HBH1"u8);
                    var (samples, spacing) = (r.ReadInt32(), r.ReadSingle());
                    var heights = new float[samples * samples];
                    r.ReadExactly(heights.AsSpan());
                    held = (heights, samples, spacing);
                }
                catch (Exception e) when (e is IOException or InvalidDataException or EndOfStreamException or UnauthorizedAccessException)
                {
                    Log.Warn($"Water: {TileFiles.NameOf(tile)}'s heights unreadable ({e.Message})");
                }

            _tiles[tile] = held;
            _order.AddFirst(tile);
            while (_order.Count > Kept)
            {
                _tiles.Remove(_order.Last!.Value);
                _order.RemoveLast();
            }
            return held;
        }
    }
}
