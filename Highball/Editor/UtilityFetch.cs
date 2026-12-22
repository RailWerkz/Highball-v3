using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using RailWerkz.Core.Logging;
using Highball.World;

namespace Highball.Editor;

/// Fetching the 1 m tiles' power and telephone lines, poles and street lamps from OpenStreetMap (Overpass), in the background: many tiles
/// to a query, near ones together, each tile's Utilities.bin written as its batch comes in (UtilityTile), so stopped part way it carries
/// on with those still without one. Substations' bays and busbars and underground cables are left out.
public sealed class UtilityFetch
{
    /// How many tiles go in one query.
    private const int TilesPerQuery = 16;

    private readonly List<Tile> _tiles;
    private readonly CancellationTokenSource _cancel = new();
    private int _done, _failed;
    private long _bytes;
    private volatile bool _finished;
    private volatile string? _error;

    /// Tiles whose Utilities.bin's been written (taken off on the main thread).
    public readonly ConcurrentQueue<Tile> Written = new();

    public int Total => _tiles.Count;
    public int Done => Volatile.Read(ref _done);
    public int Failed => Volatile.Read(ref _failed);
    public long Bytes => Interlocked.Read(ref _bytes);
    public bool Finished => _finished;
    public bool Cancelled => _cancel.IsCancellationRequested;

    /// Why it stopped short, if it did.
    public string? Error => _error;

    public UtilityFetch(IEnumerable<Tile> tiles)
    {
        _tiles = [.. tiles.OrderBy(t => t.J).ThenBy(t => t.I)];
        _ = Task.Run(Run);
    }

    public void Cancel() => _cancel.Cancel();

    /// The 1 m tiles downloaded without their utility lines fetched yet.
    public static List<Tile> Missing(IReadOnlyDictionary<Tile, TileDetail> downloaded) =>
        [.. downloaded.Where(d => d.Value == TileDetail.Fine && !File.Exists(Path.Combine(TileFiles.FolderOf(d.Key), UtilityTile.FileName))).Select(d => d.Key)];

    private async Task Run()
    {
        var token = _cancel.Token;
        try
        {
            // (Rows of tiles taken in runs, so a query's tiles lie together.)
            for (var at = 0; at < _tiles.Count; at += TilesPerQuery)
            {
                var batch = _tiles.GetRange(at, Math.Min(TilesPerQuery, _tiles.Count - at));
                var answer = await Query(batch, token);
                foreach (var tile in batch)
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        var path = Path.Combine(TileFiles.FolderOf(tile), UtilityTile.FileName);
                        UtilityTile.Write(path + ".part", In(answer, tile));
                        File.Move(path + ".part", path, true);
                        Interlocked.Increment(ref _done);
                        Written.Enqueue(tile);
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                        Log.Warn($"Utilities {TileFiles.NameOf(tile)}: {e.Message}");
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
            Log.Warn($"Utilities: {e}");
            _error = e is OverpassBusy ? e.Message : "Fetching utility lines failed";
        }
        finally
        {
            _finished = true;
        }
    }

    private sealed class OverpassBusy(string message) : Exception(message);

    /// A node as Overpass gave it: where it is in the route (x east, z south) and its tags.
    private sealed record Node(double X, double Z, Dictionary<string, string> Tags);

    /// A way as Overpass gave it: its tags, its nodes' ids and where each is.
    private sealed record Way(long Id, Dictionary<string, string> Tags, long[] Nodes, (double X, double Z)[] Points);

    private sealed record Answer(Dictionary<long, Node> Nodes, List<Way> Ways);

    /// The lines crossing some tiles (all their points), the tagged nodes on them, and the poles and lamps in the tiles: one query, a box a
    /// tile, tried on each server in turn and again after a wait, longer each time, while they're busy.
    private async Task<Answer> Query(List<Tile> tiles, CancellationToken token)
    {
        var query = new StringBuilder("[out:json][timeout:180];(");
        foreach (var box in tiles.Select(TileDownload.Box))
            query.Append("way[\"power\"~\"^(line|minor_line)$\"][\"line\"!~\"^(bay|busbar)$\"]").Append(box).Append(';')
                .Append("way[\"telecom\"=\"line\"]").Append(box).Append(';');
        query.Append(")->.l;.l out body geom;(node(w.l)[\"power\"];node(w.l)[\"man_made\"];");
        foreach (var box in tiles.Select(TileDownload.Box))
            query.Append("node[\"power\"~\"^(pole|tower|portal)$\"]").Append(box).Append(';')
                .Append("node[\"man_made\"=\"utility_pole\"]").Append(box).Append(';')
                .Append("node[\"highway\"=\"street_lamp\"]").Append(box).Append(';');
        query.Append(");out body;");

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

    /// Overpass's answer in the route's projection; null if it stopped short (a remark that it ran out of time or memory).
    private static Answer? Parse(byte[] body)
    {
        using var json = JsonDocument.Parse(body);
        var root = json.RootElement;
        if (root.TryGetProperty("remark", out var remark) && remark.GetString() is { } text && text.Contains("error", StringComparison.OrdinalIgnoreCase))
            return null;
        static Dictionary<string, string> TagsOf(JsonElement element) =>
            element.TryGetProperty("tags", out var tags) ? tags.EnumerateObject().ToDictionary(t => t.Name, t => t.Value.GetString() ?? "") : [];
        static (double X, double Z) Place(JsonElement at)
        {
            var (x, north) = Tiles.Forward(at.GetProperty("lat").GetDouble(), at.GetProperty("lon").GetDouble());
            return (x, -north);
        }

        var (nodes, ways) = (new Dictionary<long, Node>(), new List<Way>());
        foreach (var element in root.GetProperty("elements").EnumerateArray())
        {
            var type = element.GetProperty("type").GetString();
            if (type == "node" && element.TryGetProperty("lat", out _))
            {
                var (x, z) = Place(element);
                nodes[element.GetProperty("id").GetInt64()] = new Node(x, z, TagsOf(element));
            }
            else if (type == "way" && element.TryGetProperty("geometry", out var geometry) && element.TryGetProperty("nodes", out var ids))
            {
                var points = geometry.EnumerateArray().Select(Place).ToArray();
                var refs = ids.EnumerateArray().Select(n => n.GetInt64()).ToArray();
                if (points.Length == refs.Length && points.Length >= 2)
                    ways.Add(new Way(element.GetProperty("id").GetInt64(), TagsOf(element), refs, points));
            }
        }

        return new Answer(nodes, ways);
    }

    /// One tile's share of an answer: each stretch of a line with points in the tile (and one point past each end), and the poles and
    /// lamps in it on none of the lines.
    private static UtilityTile In(Answer answer, Tile tile)
    {
        bool Inside((double X, double Z) p) => Tiles.Under(p) == tile;
        var lines = new List<UtilityLine>();
        var onLines = new HashSet<long>();
        foreach (var way in answer.Ways)
        {
            foreach (var id in way.Nodes)
                onLines.Add(id);
            var kind = way.Tags.GetValueOrDefault("power") switch
            {
                "line" => UtilityLineKind.Line,
                "minor_line" => UtilityLineKind.MinorLine,
                _ => UtilityLineKind.Telecom,
            };
            var voltage = UtilityTile.VoltageOf(way.Tags.GetValueOrDefault("voltage"));
            var (name, owner) = (way.Tags.GetValueOrDefault("name"), way.Tags.GetValueOrDefault("operator"));
            for (var k = 0; k < way.Points.Length; k++)
            {
                if (!Inside(way.Points[k]))
                    continue;
                var end = k;
                while (end + 1 < way.Points.Length && Inside(way.Points[end + 1]))
                    end++;
                var (from, to) = (Math.Max(k - 1, 0), Math.Min(end + 1, way.Points.Length - 1));
                var poles = new UtilityPole[to - from + 1];
                for (var n = from; n <= to; n++)
                    poles[n - from] = PoleOf(answer, way.Nodes[n], way.Points[n], n, kind);
                lines.Add(new UtilityLine(way.Id, kind, voltage, name, owner, poles));
                k = end;
            }
        }

        var loose = new List<UtilityPole>();
        foreach (var (id, node) in answer.Nodes)
        {
            if (onLines.Contains(id) || !Inside((node.X, node.Z)))
                continue;
            var tags = node.Tags;
            var kind = tags.GetValueOrDefault("power") switch
            {
                "tower" => UtilityPoleKind.Tower,
                "portal" => UtilityPoleKind.Portal,
                "pole" => UtilityPoleKind.Pole,
                _ when tags.GetValueOrDefault("highway") == "street_lamp" => UtilityPoleKind.Lamp,
                _ when tags.GetValueOrDefault("man_made") == "utility_pole" =>
                    tags.GetValueOrDefault("utility", "").Contains("telecom") ? UtilityPoleKind.TelecomPole : UtilityPoleKind.Pole,
                _ => UtilityPoleKind.Bend,
            };
            if (kind != UtilityPoleKind.Bend)
                loose.Add(Pole(id, (node.X, node.Z), kind, -1, tags));
        }

        return new UtilityTile(lines, loose);
    }

    /// A line's point as a pole (or a bend, a node with nothing on it), by its node's tags.
    private static UtilityPole PoleOf(Answer answer, long id, (double X, double Z) at, int ordinal, UtilityLineKind line)
    {
        var tags = answer.Nodes.TryGetValue(id, out var node) ? node.Tags : [];
        var kind = tags.GetValueOrDefault("power") switch
        {
            "tower" => UtilityPoleKind.Tower,
            "portal" => UtilityPoleKind.Portal,
            "pole" => line == UtilityLineKind.Telecom ? UtilityPoleKind.TelecomPole : UtilityPoleKind.Pole,
            _ when tags.GetValueOrDefault("man_made") == "utility_pole" =>
                line == UtilityLineKind.Telecom ? UtilityPoleKind.TelecomPole : UtilityPoleKind.Pole,
            _ => UtilityPoleKind.Bend,
        };
        return Pole(id, at, kind, kind == UtilityPoleKind.Bend ? -1 : ordinal, tags);
    }

    private static UtilityPole Pole(long id, (double X, double Z) at, UtilityPoleKind kind, int ordinal, Dictionary<string, string> tags) =>
        new(id, at.X, at.Z, kind, ordinal, tags.GetValueOrDefault("material"), tags.GetValueOrDefault("structure"), tags.GetValueOrDefault("design"),
            tags.GetValueOrDefault("lamp_mount"));
}
