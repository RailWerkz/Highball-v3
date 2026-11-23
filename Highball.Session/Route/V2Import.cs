using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Highball.Session.Route;

/// Brings a v2 route folder into v3, once: every way and node of the network (the track laid by hand among them, with its
/// switches, junctions and diamonds), switch sizes and curves, the lines shaped by hand, and everything placed (signals,
/// circuits, crossings, poles, bridges, junction markers, trains left on the track, terrain edits) carried exactly as v2
/// wrote it. The terrain tiles are copied as they are. v2's folder is only read.
public static class V2Import
{
    public sealed record Report(int Ways, int Nodes, int SwitchSizes, int SwitchCurves, int Shapes, Dictionary<string, int> Items, int TerrainTiles,
        int TerrainEdits, int Cells, List<string> Notes);

    /// The kinds carried as v2 wrote them, by the file each comes from.
    public const string Object = "object", Junction = "junction", Stock = "stock", Joint = "signalling.joint", Circuit = "signalling.circuit",
        Signalling = "signalling", Bridge = "bridge";

    public static (RouteState Route, Report Report) Read(string v2Folder)
    {
        var notes = new List<string>();
        var info = ReadInfo(v2Folder);
        var route = new RouteState(info, []);
        var builders = new SortedDictionary<CellKey, CellBuilder>();
        CellBuilder In(CellKey key) => builders.TryGetValue(key, out var b) ? b : builders[key] = new CellBuilder(key);

        // The network, as v2's loader reads it: per cell (the first read of anything found twice kept), or the whole-route files of before.
        var (ways, nodes) = ReadNetwork(v2Folder, notes);
        foreach (var way in ways.Values)
            In(way.Lat.Length > 0 && way.Lon.Length > 0 ? route.CellOf(way.Lat[0], way.Lon[0]) : CellKey.Loose).Ways.Add(way);
        foreach (var node in nodes.Values)
            In(route.CellOf(node.Lat, node.Lon)).Nodes.Add(node);

        // Where every node is, for the switch settings kept by node.
        var at = new Dictionary<long, (double Lat, double Lon)>();
        foreach (var way in ways.Values)
            for (var i = 0; i < way.Nodes.Length && i < way.Lat.Length && i < way.Lon.Length; i++)
                at.TryAdd(way.Nodes[i], (way.Lat[i], way.Lon[i]));
        CellKey NodeCell(long node) => at.TryGetValue(node, out var p) ? route.CellOf(p.Lat, p.Lon) : CellKey.Loose;

        var sizes = ReadJson<Dictionary<long, int>>(v2Folder, "Switches.json") ?? [];
        foreach (var (node, size) in sizes)
            In(NodeCell(node)).SwitchSizes.Add(new(node, size));
        var curves = ReadJson<Dictionary<long, float>>(v2Folder, "SwitchCurves.json") ?? [];
        foreach (var (node, reach) in curves)
            In(NodeCell(node)).SwitchCurves.Add(new(node, reach));

        // Ids: the next one handed out, below anything already used (as v2 works it out).
        var lowest = Math.Min(0L, Math.Min(ways.Keys.DefaultIfEmpty(0).Min(), nodes.Keys.DefaultIfEmpty(0).Min()));
        lowest = Math.Min(lowest, sizes.Keys.Concat(curves.Keys).DefaultIfEmpty(0).Min());
        var saved = ReadJson<JsonObject>(v2Folder, "Ids.json")?["Next"]?.GetValue<long>();
        info.NextId = Math.Min(saved ?? -1L, lowest - 1);

        var shapes = ReadShapes(v2Folder, notes);
        foreach (var shape in shapes)
            In(shape.Pieces.Length > 0 ? route.CellOf(new RoutePoint(shape.Pieces[0].X, -shape.Pieces[0].Z)) : CellKey.Loose).Shapes.Add(shape);

        // Everything placed, as v2 wrote it.
        var items = new Dictionary<string, int>();
        void Carry(string kind, JsonElement array)
        {
            var order = 0;
            foreach (var element in array.EnumerateArray())
            {
                var key = element.ValueKind == JsonValueKind.Object && element.TryGetProperty("Lat", out var lat) && element.TryGetProperty("Lon", out var lon) &&
                          lat.ValueKind == JsonValueKind.Number && lon.ValueKind == JsonValueKind.Number
                    ? route.CellOf(lat.GetDouble(), lon.GetDouble())
                    : CellKey.Loose;
                In(key).Items.Add(new CarriedItem(kind, order++, element.GetRawText()));
                items[kind] = items.GetValueOrDefault(kind) + 1;
            }
        }

        if (ReadDocument(v2Folder, "Objects.json") is { } objects)
            Carry(Object, objects.RootElement);
        if (ReadDocument(v2Folder, "Junctions.json") is { } junctions)
            Carry(Junction, junctions.RootElement);
        if (ReadDocument(v2Folder, "Stock.json") is { } stock)
            Carry(Stock, stock.RootElement);
        if (ReadDocument(v2Folder, "Bridges.json") is { } bridges)
            Carry(Bridge, bridges.RootElement);
        if (ReadDocument(v2Folder, "Signalling.json") is { } signalling)
        {
            var root = signalling.RootElement;
            if (root.TryGetProperty("Joints", out var joints))
                Carry(Joint, joints);
            if (root.TryGetProperty("Circuits", out var circuits))
                Carry(Circuit, circuits);
            // The rest of the file (block length, next circuit number, laid out or not) as one item.
            var rest = JsonNode.Parse(root.GetRawText())!.AsObject();
            rest.Remove("Joints");
            rest.Remove("Circuits");
            In(CellKey.Loose).Items.Add(new CarriedItem(Signalling, 0, rest.ToJsonString()));
            items[Signalling] = 1;
        }

        if (File.Exists(Path.Combine(v2Folder, "Objects.before-signals.json")))
            notes.Add("Objects.before-signals.json is v2's backup from before signals were laid out; not brought across.");

        // Terrain edits, by tile.
        var tilesFolder = Path.Combine(v2Folder, "Tiles");
        var terrainTiles = 0;
        var terrainEdits = 0;
        if (Directory.Exists(tilesFolder))
        {
            foreach (var folder in Directory.GetDirectories(tilesFolder))
            {
                if (!CellId.TryParse(Path.GetFileName(folder), out var tile))
                    continue;
                terrainTiles++;
                var edits = Path.Combine(folder, "Edits.bin.gz");
                if (File.Exists(edits))
                {
                    In(CellKey.Of(tile)).TerrainEdits.Add(new TerrainEdit(tile, File.ReadAllBytes(edits)));
                    terrainEdits++;
                }
            }
        }

        foreach (var builder in builders.Values)
            route.SetCell(builder.Build());

        var report = new Report(ways.Count, nodes.Count, sizes.Count, curves.Count, shapes.Count, items, terrainTiles, terrainEdits, route.Cells.Count, notes);
        return (route, report);
    }

    /// Copies every built terrain tile's files (not the edits, which are in the cells) into the v3 route's Terrain folder.
    public static int CopyTerrain(string v2Folder, string v3Folder)
    {
        var tilesFolder = Path.Combine(v2Folder, "Tiles");
        if (!Directory.Exists(tilesFolder))
            return 0;
        var copied = 0;
        foreach (var folder in Directory.GetDirectories(tilesFolder))
        {
            if (!CellId.TryParse(Path.GetFileName(folder), out var tile))
                continue;
            var into = Path.Combine(v3Folder, RouteFiles.TerrainFolder, tile.ToString());
            Directory.CreateDirectory(into);
            foreach (var file in Directory.GetFiles(folder))
                if (Path.GetFileName(file) != "Edits.bin.gz")
                {
                    File.Copy(file, Path.Combine(into, Path.GetFileName(file)), overwrite: true);
                    copied++;
                }
        }

        return copied;
    }

    private sealed class CellBuilder(CellKey key)
    {
        public readonly List<Way> Ways = [];
        public readonly List<TaggedNode> Nodes = [];
        public readonly List<KeyValuePair<long, int>> SwitchSizes = [];
        public readonly List<KeyValuePair<long, float>> SwitchCurves = [];
        public readonly List<LineShape> Shapes = [];
        public readonly List<CarriedItem> Items = [];
        public readonly List<TerrainEdit> TerrainEdits = [];

        public RouteCell Build() => new(key, Ways, Nodes, SwitchSizes, SwitchCurves, Shapes, Items, TerrainEdits);
    }

    private static RouteInfo ReadInfo(string folder)
    {
        var json = ReadJson<JsonObject>(folder, "Route.json") ?? throw new InvalidDataException($"{folder}: no Route.json, so not a v2 route.");
        var zone = json["zone"]?.GetValue<int>();
        if (zone is null)
            throw new InvalidDataException($"{folder}: a route from before zones, laid out around its own origin; v3 only takes zoned routes.");
        return new RouteInfo
        {
            Name = json["name"]?.GetValue<string>() ?? "",
            Description = json["description"]?.GetValue<string>() ?? "",
            Author = json["author"]?.GetValue<string>() ?? "",
            Version = json["version"]?.GetValue<string>() ?? "0.0.1",
            Zone = zone.Value,
            OriginLat = json["origin"]?["latitude"]?.GetValue<double>() ?? 0,
            OriginLon = json["origin"]?["longitude"]?.GetValue<double>() ?? 0,
            CellSize = json["grid"]?["tileSize"]?.GetValue<double>() ?? 2000.0,
        };
    }

    // --- v2's network files (Highball_v2: Routes/NetworkCells.cs and RouteNetwork.Load). ---

    private sealed class V2Index
    {
        public int Format { get; set; }
        public SortedDictionary<string, JsonElement> Cells { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed class V2Way
    {
        public long Id { get; set; }
        public bool Rail { get; set; }
        public int Class { get; set; }
        public long[] Nodes { get; set; } = [];
        public double[] Lat { get; set; } = [];
        public double[] Lon { get; set; } = [];
        public Dictionary<string, string> Tags { get; set; } = [];
    }

    private sealed class V2Node
    {
        public long Id { get; set; }
        public double Lat { get; set; }
        public double Lon { get; set; }
        public Dictionary<string, string> Tags { get; set; } = [];
    }

    private static SortedDictionary<string, string> Sorted(Dictionary<string, string> tags) => new(tags, StringComparer.Ordinal);

    private static (SortedDictionary<long, Way> Ways, SortedDictionary<long, TaggedNode> Nodes) ReadNetwork(string folder, List<string> notes)
    {
        var ways = new SortedDictionary<long, Way>();
        var nodes = new SortedDictionary<long, TaggedNode>();
        var indexPath = Path.Combine(folder, "Network", "Index.json");
        if (File.Exists(indexPath))
        {
            var index = JsonSerializer.Deserialize<V2Index>(File.ReadAllBytes(indexPath)) ?? throw new InvalidDataException($"{indexPath}: empty");
            if (index.Format != 1)
                throw new InvalidDataException($"{indexPath}: network format {index.Format}; the importer reads 1.");

            var names = index.Cells.Keys.ToArray();
            var read = new (List<Way>, List<TaggedNode>)?[names.Length];
            Parallel.For(0, names.Length, k =>
            {
                var path = Path.Combine(folder, "Network", names[k] + ".bin");
                if (File.Exists(path))
                    read[k] = DecodeCell(File.ReadAllBytes(path), path);
            });

            var duplicates = 0;
            for (var k = 0; k < names.Length; k++)
            {
                if (read[k] is not var (cellWays, cellNodes))
                {
                    notes.Add($"Network cell {names[k]} is in v2's index but has no file.");
                    continue;
                }

                foreach (var way in cellWays)
                    if (!ways.TryAdd(way.Id, way))
                        duplicates++;
                foreach (var node in cellNodes)
                    if (!nodes.TryAdd(node.Id, node))
                        duplicates++;
            }

            if (duplicates > 0)
                notes.Add($"{duplicates} ways and nodes were in two of v2's network cells (a save cut short); the first read was kept, as v2 does.");
            return (ways, nodes);
        }

        var whole = Path.Combine(folder, "Network.json.gz");
        if (File.Exists(whole))
        {
            using (var gzip = new GZipStream(File.OpenRead(whole), CompressionMode.Decompress))
                foreach (var w in JsonSerializer.Deserialize<List<V2Way>>(gzip) ?? [])
                    ways[w.Id] = new Way(w.Id, w.Rail, w.Class, w.Nodes, w.Lat, w.Lon, Sorted(w.Tags));
            var nodesPath = Path.Combine(folder, "Nodes.json.gz");
            if (File.Exists(nodesPath))
            {
                using var gzip = new GZipStream(File.OpenRead(nodesPath), CompressionMode.Decompress);
                foreach (var n in JsonSerializer.Deserialize<List<V2Node>>(gzip) ?? [])
                    nodes[n.Id] = new TaggedNode(n.Id, n.Lat, n.Lon, Sorted(n.Tags));
            }
        }
        else
            notes.Add("No network in the v2 route.");

        return (ways, nodes);
    }

    private const uint CellMagic = 0x434E4248; // "HBNC"

    private static (List<Way>, List<TaggedNode>) DecodeCell(byte[] data, string name)
    {
        using var raw = new MemoryStream();
        using (var brotli = new BrotliStream(new MemoryStream(data), CompressionMode.Decompress))
            brotli.CopyTo(raw);
        raw.Position = 0;
        using var r = new BinaryReader(raw, System.Text.Encoding.UTF8);
        if (r.ReadUInt32() != CellMagic)
            throw new InvalidDataException($"{name}: not a v2 network cell");
        if (r.ReadInt32() is var format && format != 1)
            throw new InvalidDataException($"{name}: v2 network cell format {format}; the importer reads 1");

        var wayCount = r.Read7BitEncodedInt();
        var ways = new List<Way>(wayCount);
        var id = 0L;
        for (var c = 0; c < wayCount; c++)
        {
            id += ReadSigned(r);
            var rail = (r.ReadByte() & 1) != 0;
            var cls = (int)ReadSigned(r);
            var wayNodes = new long[r.Read7BitEncodedInt()];
            var node = 0L;
            for (var i = 0; i < wayNodes.Length; i++)
                wayNodes[i] = node += ReadSigned(r);
            var lat = new double[r.Read7BitEncodedInt()];
            var lon = new double[r.Read7BitEncodedInt()];
            ReadDegrees(r, lat);
            ReadDegrees(r, lon);
            ways.Add(new Way(id, rail, cls, wayNodes, lat, lon, ReadTags(r)));
        }

        var nodeCount = r.Read7BitEncodedInt();
        var nodes = new List<TaggedNode>(nodeCount);
        id = 0L;
        for (var c = 0; c < nodeCount; c++)
        {
            id += ReadSigned(r);
            var position = new double[2];
            ReadDegrees(r, position);
            nodes.Add(new TaggedNode(id, position[0], position[1], ReadTags(r)));
        }

        if (raw.Position != raw.Length)
            throw new InvalidDataException($"{name}: bytes left over after the cell");
        return (ways, nodes);
    }

    private static void ReadDegrees(BinaryReader r, double[] into)
    {
        var last = 0L;
        for (var i = 0; i < into.Length; i++)
        {
            var u = r.Read7BitEncodedInt64();
            var how = (int)(u & 3);
            if (how == 0)
            {
                into[i] = r.ReadDouble();
                continue;
            }

            var z = (long)((ulong)u >> 2);
            last += (long)((ulong)z >> 1) ^ -(z & 1);
            into[i] = how == 1 ? last / 1e7 : 1e-9 * (last * 100L);
        }
    }

    private static SortedDictionary<string, string> ReadTags(BinaryReader r)
    {
        var tags = new SortedDictionary<string, string>(StringComparer.Ordinal);
        for (var i = r.Read7BitEncodedInt(); i > 0; i--)
            tags[r.ReadString()] = r.ReadString();
        return tags;
    }

    private static long ReadSigned(BinaryReader r)
    {
        var u = r.Read7BitEncodedInt64();
        return (long)((ulong)u >> 1) ^ -(u & 1);
    }

    // --- v2's hand shapes (Highball_v2: World/TrackShaping.cs, TrackEdits). TrackPiece there is five doubles and a bool,
    // laid out as the runtime lays out a struct: 48 bytes, the bool at byte 40. ---

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct V2Piece(double X, double Z, double Heading, double Length, double Curvature, bool Fitted);

    private static List<LineShape> ReadShapes(string folder, List<string> notes)
    {
        var shapes = new List<LineShape>();
        var path = Path.Combine(folder, "TrackEdits.bin.gz");
        if (!File.Exists(path))
            return shapes;
        if (System.Runtime.CompilerServices.Unsafe.SizeOf<V2Piece>() != 48)
            throw new InvalidOperationException("v2's track pieces are 48 bytes; this runtime lays them out otherwise.");

        using var file = File.OpenRead(path);
        using var zip = new GZipStream(file, CompressionMode.Decompress);
        using var r = new BinaryReader(new BufferedStream(zip, 1 << 16));
        if (r.ReadInt32() != 1)
            throw new InvalidDataException($"{path}: a format the importer doesn't read");
        for (var n = r.ReadInt32(); n > 0; n--)
        {
            var key = r.ReadInt64();
            var pieces = new V2Piece[r.ReadInt32()];
            r.BaseStream.ReadExactly(MemoryMarshal.AsBytes(pieces.AsSpan()));
            var u = new double[r.ReadInt32()];
            r.BaseStream.ReadExactly(MemoryMarshal.AsBytes(u.AsSpan()));
            shapes.Add(new LineShape(key, [.. pieces.Select(p => new TrackPiece(p.X, p.Z, p.Heading, p.Length, p.Curvature, p.Fitted))], u));
        }

        if (r.BaseStream.ReadByte() != -1)
            notes.Add("TrackEdits.bin.gz has bytes after its last shape; they were left.");
        return shapes;
    }

    private static T? ReadJson<T>(string folder, string name)
    {
        var path = Path.Combine(folder, name);
        return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path)) : default;
    }

    private static JsonDocument? ReadDocument(string folder, string name)
    {
        var path = Path.Combine(folder, name);
        return File.Exists(path) ? JsonDocument.Parse(File.ReadAllBytes(path)) : null;
    }
}
