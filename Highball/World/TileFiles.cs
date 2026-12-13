using System.Globalization;
using System.Runtime.InteropServices;
using RailWerkz.Core.IO;
using System.Xml.Linq;

namespace Highball.World;

/// A tile's terrain detail: 1 m (2049 samples a side) or 8 m (257).
public enum TileDetail { Fine, Coarse }

/// One way of OpenStreetMap's cut to a tile: its OSM id, its kind (an index into the Tiles window's road or track kinds), and its points
/// in metres from the tile's south-west corner.
public sealed record TileWay(long Id, byte Kind, float[] Points, OsmRoad? Road = null, OsmRail? Rail = null);

/// What OpenStreetMap says of a road beyond its kind, each as it's tagged (null where it isn't): its name, its route number, its speed
/// limit ("55 mph"; a bare number is km/h), how many lanes it has (both ways), and whether it's one way.
public sealed record OsmRoad(string? Name, string? Ref, string? MaxSpeed, int? Lanes, bool OneWay);

/// An OpenStreetMap railway signal in a tile: its node's id; where it is (metres from the tile's south-west corner, north up); the way a
/// train it's for runs (along the railway it stands on, north up); whether it's for both ways; what it is (main, combined, distant,
/// minor), its number and where it stands (left, right, bridge...), as tagged.
public sealed record OsmSignal(long Id, float X, float Y, float DX, float DY, bool Both, string? Function, string? Ref, string? Position);

/// What OpenStreetMap says of a railway beyond its kind, each as it's tagged (null where it isn't): its speed limit ("40 mph"; a bare
/// number is km/h), and each way's along it (forward: the way its points run), its name, its track's number (railway:track_ref), and
/// who runs it.
public sealed record OsmRail(string? MaxSpeed, string? Forward, string? Backward, string? Name, string? TrackRef, string? Operator, bool Tunnel = false);

/// The route's tiles on disk: Content/Route/{route}/Tiles/Tile_{column}_{row}, each with its Tile.xml (its detail, region, the
/// filters it came with, when), Heights.bin (its heights, 32-bit floats, rows south to north, deflated), Cover.bin (its land cover, a
/// WorldCover class a byte for each 8 m cell, rows south to north, deflated), Track.bin and Roads.bin (its ways), and what's worked out
/// once as it's written so streaming it in is only reading: Coarse.bin (its heights every 8 m, with its lowest and highest ground) and
/// Guides.bin (its track guides, draped). A tile's written whole or not at all: into a folder of its own beside, then moved into place.
/// Tiles/Index.bin lists every tile written (its detail and height range), so opening the route reads one small file.
public static class TileFiles
{
    /// Cells a side of a tile's land cover (8 m each).
    public const int CoverCells = 256;

    /// A tile from its name (Tile_{column}_{row}, as NameOf makes it); null if it isn't one.
    public static Tile? TileOfName(string name)
    {
        var parts = name.Split('_');
        return parts.Length == 3 && parts[0] == "Tile" &&
               int.TryParse(parts[1], System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out var i) &&
               int.TryParse(parts[2], System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out var j)
            ? new Tile(i, j) : null;
    }

    /// The route being edited or played: a folder of Content/Route (Routes), NorthAmerica until another's chosen (Use).
    public static string Route { get; private set; } = "NorthAmerica";

    public static string RouteFolder => Path.Combine(RailWerkz.Core.IO.ContentPath.SourceRoot, "Route", Route);

    /// The routes there are: each folder of Content/Route with its Route.xml, in their names' order.
    public static string[] Routes()
    {
        var folder = Path.Combine(RailWerkz.Core.IO.ContentPath.SourceRoot, "Route");
        return Directory.Exists(folder)
            ? [.. Directory.EnumerateDirectories(folder).Where(d => File.Exists(Path.Combine(d, "Route.xml"))).Select(Path.GetFileName).OfType<string>()
                .Order(StringComparer.OrdinalIgnoreCase)]
            : [];
    }

    /// A route's name as it's shown (its Route.xml's Name; its folder's, where that has none or won't read).
    public static string RouteName(string route)
    {
        try
        {
            return (string?)XDocument.Load(Path.Combine(ContentPath.SourceRoot, "Route", route, "Route.xml")).Root?.Attribute("Name") is { Length: > 0 } name ? name : route;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Xml.XmlException)
        {
            return route;
        }
    }

    /// A route chosen to edit or play: what's known of the last one's tiles (their index, their edits) let go of.
    public static void Use(string route)
    {
        if (route == Route)
            return;
        TerrainSource.Edits.Clear();
        lock (IndexLock)
            (Route, _index) = (route, null);
    }
    public static string TilesFolder => Path.Combine(RouteFolder, "Tiles");

    /// The files of a tile's edits (TileEdits), made in the editor, which downloading it again carries over.
    public static readonly string[] EditFiles = ["Ground.bin", "Vegetation.bin", "HeightEdits.bin", "Trackbed.bin"];

    public static int SamplesOf(TileDetail detail) => detail == TileDetail.Fine ? 2049 : 257;
    public static double SpacingOf(TileDetail detail) => detail == TileDetail.Fine ? 1.0 : 8.0;

    /// A tile's folder's name: its column and row, signed, four digits each.
    public static string NameOf(Tile tile) =>
        string.Create(CultureInfo.InvariantCulture, $"Tile_{tile.I:+0000;-0000}_{tile.J:+0000;-0000}");

    public static string FolderOf(Tile tile) => Path.Combine(TilesFolder, NameOf(tile));

    /// What's known of a downloaded tile without reading it: its detail, and its lowest and highest ground.
    public readonly record struct TileEntry(TileDetail Detail, float MinHeight, float MaxHeight);

    private static string IndexFile => Path.Combine(TilesFolder, "Index.bin");
    private static readonly object IndexLock = new();
    private static Dictionary<Tile, TileEntry>? _index;

    /// Every downloaded tile, from the index (Tiles/Index.bin, kept as tiles are written and deleted): read once, a few bytes a tile,
    /// so opening a route doesn't touch the tiles themselves.
    public static Dictionary<Tile, TileEntry> Known()
    {
        lock (IndexLock)
            return new Dictionary<Tile, TileEntry>(Index());
    }

    /// The tiles downloaded, and each one's detail.
    public static Dictionary<Tile, TileDetail> Downloaded()
    {
        lock (IndexLock)
            return Index().ToDictionary(e => e.Key, e => e.Value.Detail);
    }

    private static Dictionary<Tile, TileEntry> Index()
    {
        if (_index is not null)
            return _index;
        _index = [];
        if (!File.Exists(IndexFile))
            return _index;
        using var r = new BinaryReader(File.OpenRead(IndexFile));
        if (!r.ReadBytes(4).AsSpan().SequenceEqual("HBI1"u8))
            throw new InvalidDataException("not a tile index");
        var count = r.ReadInt32();
        for (var k = 0; k < count; k++)
        {
            var tile = new Tile(r.ReadInt32(), r.ReadInt32());
            _index[tile] = new TileEntry((TileDetail)r.ReadByte(), r.ReadSingle(), r.ReadSingle());
        }

        return _index;
    }

    /// The index changed (a tile written, or deleted) and saved: to a file beside it, then put in its place.
    private static void SetIndex(Tile tile, TileEntry? entry)
    {
        lock (IndexLock)
        {
            var index = Index();
            if (entry is { } e)
                index[tile] = e;
            else if (!index.Remove(tile))
                return;
            Files.Replace(IndexFile, stream =>
            {
                using var w = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true);
                w.Write("HBI1"u8);
                w.Write(index.Count);
                foreach (var (t, x) in index)
                {
                    w.Write(t.I);
                    w.Write(t.J);
                    w.Write((byte)x.Detail);
                    w.Write(x.MinHeight);
                    w.Write(x.MaxHeight);
                }
            });
        }
    }

    /// A tile written whole: its files into a folder beside its own, then moved into place (the one it replaces, if it was downloaded
    /// before, sent to the Recycle Bin first, its edits carried over).
    public static void Write(Tile tile, TileDetail detail, string region, string[] roads, string[] track, float[] heights, byte[] cover,
        List<TileWay> trackWays, List<TileWay> roadWays, List<OsmSignal>? signals = null)
    {
        Directory.CreateDirectory(TilesFolder);
        var (final, part) = (FolderOf(tile), FolderOf(tile) + ".part");
        if (Directory.Exists(part))
            Directory.Delete(part, true);
        Directory.CreateDirectory(part);

        var samples = SamplesOf(detail);
        new XDocument(new XDeclaration("1.0", "utf-8", null),
            new XElement("Tile", new XAttribute("Name", NameOf(tile)), new XAttribute("Column", tile.I), new XAttribute("Row", tile.J),
                new XElement("Detail", detail.ToString()),
                new XElement("Region", region),
                new XElement("Heights", new XAttribute("Source", "USGS 3DEP"), new XAttribute("Spacing", SpacingOf(detail)), new XAttribute("Samples", samples)),
                new XElement("Cover", new XAttribute("Source", "ESA WorldCover 2021 v200"), new XAttribute("Cells", CoverCells)),
                new XElement("Roads", string.Join(", ", roads)),
                new XElement("Track", string.Join(", ", track)),
                new XElement("Downloaded", DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture))))
            .Save(Path.Combine(part, "Tile.xml"));

        using (var w = Files.CreateDeflated(Path.Combine(part, "Heights.bin"), "HBH1"u8))
        {
            w.Write(samples);
            w.Write((float)SpacingOf(detail));
            w.Write(MemoryMarshal.AsBytes(heights.AsSpan()));
        }

        // (What the terrain and the guides read as tiles stream in, worked out once here: the coarse heights, and the guides draped.)
        var (min, max) = WriteCoarse(Path.Combine(part, "Coarse.bin"), heights, detail);
        TrackGuides.Write(Path.Combine(part, "Guides.bin"), TrackGuides.Bake(trackWays, (x, z) => HeightIn(heights, detail, x, z)));
        TrackGuides.Write(Path.Combine(part, "RoadGuides.bin"), TrackGuides.Bake(roadWays, (x, z) => HeightIn(heights, detail, x, z), true));

        WriteWays(Path.Combine(part, "Track.bin"), trackWays);
        WriteWays(Path.Combine(part, "Roads.bin"), roadWays);
        if (signals is not null)
            WriteSignals(Path.Combine(part, SignalsFile), signals);

        using (var w = Files.CreateDeflated(Path.Combine(part, "Cover.bin"), "HBC1"u8))
        {
            w.Write(CoverCells);
            w.Write(cover);
        }

        // (The edits made over it in the editor kept, and its aerial photo: carried into the new folder before the old one goes.)
        foreach (var file in (string[])[.. EditFiles, ImageryFile])
            if (File.Exists(Path.Combine(final, file)))
                File.Copy(Path.Combine(final, file), Path.Combine(part, file), true);

        Delete(tile);
        Directory.Move(part, final);
        SetIndex(tile, new TileEntry(detail, min, max));
    }

    /// The tile's heights every 8 m (an 8 m tile's own), rows south to north as its other files keep them, with its lowest and highest
    /// ground (over all of its heights): Coarse.bin, deflated ("HBK1", samples a side, lowest, highest, the heights).
    private static (float Min, float Max) WriteCoarse(string path, float[] heights, TileDetail detail)
    {
        var samples = SamplesOf(detail);
        var step = detail == TileDetail.Fine ? TerrainSource.CoarseStride : 1;
        var cs = (samples - 1) / step + 1;
        var (min, max) = (float.MaxValue, float.MinValue);
        foreach (var h in heights)
            (min, max) = (MathF.Min(min, h), MathF.Max(max, h));
        var coarse = new float[cs * cs];
        for (var row = 0; row < cs; row++)
            for (var x = 0; x < cs; x++)
                coarse[row * cs + x] = heights[row * step * samples + x * step];
        using var w = Files.CreateDeflated(path, "HBK1"u8);
        w.Write(cs);
        w.Write(min);
        w.Write(max);
        w.Write(MemoryMarshal.AsBytes(coarse.AsSpan()));
        return (min, max);
    }

    /// The height in a tile's own heights (rows south to north) at metres from its south-west corner (x east, z south, so minus
    /// north), interpolated, held to the tile.
    private static float HeightIn(float[] heights, TileDetail detail, float x, float z)
    {
        var samples = SamplesOf(detail);
        var spacing = (float)SpacingOf(detail);
        var fx = Math.Clamp(x / spacing, 0f, samples - 1.001f);
        var fy = Math.Clamp(-z / spacing, 0f, samples - 1.001f);
        var (x0, y0) = ((int)fx, (int)fy);
        var (tx, ty) = (fx - x0, fy - y0);
        float At(int column, int row) => heights[row * samples + column];
        var bottom = At(x0, y0) + (At(x0 + 1, y0) - At(x0, y0)) * tx;
        var top = At(x0, y0 + 1) + (At(x0 + 1, y0 + 1) - At(x0, y0 + 1)) * tx;
        return bottom + (top - bottom) * ty;
    }

    /// A tile's ways written: "HBW2", how many, then each its id, its kind, its points, and whether it has a road's tags (and, if so,
    /// each of them: whether it's tagged, then what it is), and whether it's one way.
    private static void WriteWays(string path, List<TileWay> ways)
    {
        using var w = new BinaryWriter(File.Create(path));
        w.Write("HBW4"u8);
        w.Write(ways.Count);
        foreach (var way in ways)
        {
            w.Write(way.Id);
            w.Write(way.Kind);
            w.Write(way.Points.Length / 2);
            foreach (var v in way.Points)
                w.Write(v);
            void Texts(ReadOnlySpan<string?> texts)
            {
                foreach (var text in texts)
                {
                    w.Write(text is not null);
                    if (text is not null)
                        w.Write(text);
                }
            }

            w.Write(way.Road is not null);
            if (way.Road is { } road)
            {
                Texts([road.Name, road.Ref, road.MaxSpeed]);
                w.Write(road.Lanes ?? -1);
                w.Write(road.OneWay);
            }

            w.Write(way.Rail is not null);
            if (way.Rail is { } rail)
            {
                Texts([rail.MaxSpeed, rail.Forward, rail.Backward, rail.Name, rail.TrackRef, rail.Operator]);
                w.Write(rail.Tunnel);
            }
        }
    }

    /// A tile's OpenStreetMap signals' file (Signals.bin: "HBS1", how many, then each its id, place, way, whether both ways, and its
    /// tags, each whether it's tagged, then what it is).
    public const string SignalsFile = "Signals.bin";

    private static void WriteSignals(string path, List<OsmSignal> signals)
    {
        using var w = new BinaryWriter(File.Create(path));
        w.Write("HBS1"u8);
        w.Write(signals.Count);
        foreach (var s in signals)
        {
            w.Write(s.Id);
            w.Write(s.X);
            w.Write(s.Y);
            w.Write(s.DX);
            w.Write(s.DY);
            w.Write(s.Both);
            foreach (var text in (ReadOnlySpan<string?>)[s.Function, s.Ref, s.Position])
            {
                w.Write(text is not null);
                if (text is not null)
                    w.Write(text);
            }
        }
    }

    /// A tile's OpenStreetMap signals, as WriteSignals wrote them; none if it has no Signals.bin (downloaded before they were kept).
    public static List<OsmSignal> ReadSignals(Tile tile)
    {
        var path = Path.Combine(FolderOf(tile), SignalsFile);
        if (!File.Exists(path))
            return [];
        using var r = new BinaryReader(File.OpenRead(path));
        if (!r.ReadBytes(4).AsSpan().SequenceEqual("HBS1"u8))
            throw new InvalidDataException($"{SignalsFile}: not a signals file");
        var signals = new List<OsmSignal>(r.ReadInt32());
        for (var k = signals.Capacity; k > 0; k--)
        {
            var id = r.ReadInt64();
            var (x, y, dx, dy) = (r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            var both = r.ReadBoolean();
            string? Text() => r.ReadBoolean() ? r.ReadString() : null;
            var (function, number, position) = (Text(), Text(), Text());
            signals.Add(new OsmSignal(id, x, y, dx, dy, both, function, number, position));
        }

        return signals;
    }

    /// A tile's ways read back from Track.bin or Roads.bin, as WriteWays wrote them (or as it did before whether a railway's in a tunnel was
    /// kept, "HBW3"; before railways' tags were, "HBW2": roads' alone; or before roads' were, "HBW1": none).
    public static List<TileWay> ReadWays(string path)
    {
        using var r = new BinaryReader(File.OpenRead(path));
        var magic = r.ReadBytes(4);
        var tunnelled = magic.AsSpan().SequenceEqual("HBW4"u8);
        var railed = tunnelled || magic.AsSpan().SequenceEqual("HBW3"u8);
        var tagged = railed || magic.AsSpan().SequenceEqual("HBW2"u8);
        if (!tagged && !magic.AsSpan().SequenceEqual("HBW1"u8))
            throw new InvalidDataException($"{Path.GetFileName(path)}: not a ways file");
        var ways = new List<TileWay>(r.ReadInt32());
        for (var k = ways.Capacity; k > 0; k--)
        {
            var (id, kind) = (r.ReadInt64(), r.ReadByte());
            var points = new float[r.ReadInt32() * 2];
            r.ReadExactly(points.AsSpan());
            string? Text() => r.ReadBoolean() ? r.ReadString() : null;
            OsmRoad? road = null;
            if (tagged && r.ReadBoolean())
            {
                var (name, number, speed) = (Text(), Text(), Text());
                var lanes = r.ReadInt32();
                road = new OsmRoad(name, number, speed, lanes >= 0 ? lanes : null, r.ReadBoolean());
            }

            OsmRail? rail = null;
            if (railed && r.ReadBoolean())
            {
                var (speed, forward, backward) = (Text(), Text(), Text());
                var (name, track, runBy) = (Text(), Text(), Text());
                rail = new OsmRail(speed, forward, backward, name, track, runBy, tunnelled && r.ReadBoolean());
            }

            ways.Add(new TileWay(id, kind, points, road, rail));
        }

        return ways;
    }

    /// A downloaded tile's folder sent to the Recycle Bin, and the tile taken out of the index.
    /// A tile's aerial photo (the editor's reference: USDA NAIP, from USGS), in its folder.
    public const string ImageryFile = "Imagery.bin";

    /// How many pixels a tile's photo is a side (a metre each).
    public const int ImageryPixels = 2048;

    public static string ImageryOf(Tile tile) => Path.Combine(FolderOf(tile), ImageryFile);

    /// A tile's aerial photo written (beside it, then put in place): its mip chain as BC1 blocks, rows north to south, ImageryPixels
    /// a side at the top, each level's place in them first.
    public static void WriteImagery(Tile tile, byte[] blocks, (int Offset, int Width, int Height)[] levels)
    {
        var (final, part) = (ImageryOf(tile), ImageryOf(tile) + ".part");
        using (var w = new BinaryWriter(File.Create(part)))
        {
            w.Write("HBI1"u8);
            w.Write(levels.Length);
            foreach (var (offset, width, height) in levels)
            {
                w.Write(offset);
                w.Write(width);
                w.Write(height);
            }

            w.Write(blocks.Length);
            w.Write(blocks);
        }

        File.Move(part, final, true);
    }

    /// A tile's aerial photo read back, as WriteImagery wrote it; null where it hasn't one.
    public static (byte[] Blocks, (int Offset, int Width, int Height)[] Levels)? ReadImagery(Tile tile)
    {
        var path = ImageryOf(tile);
        if (!File.Exists(path))
            return null;
        using var r = new BinaryReader(File.OpenRead(path));
        if (!r.ReadBytes(4).AsSpan().SequenceEqual("HBI1"u8))
            throw new InvalidDataException($"{NameOf(tile)}: not an imagery file");
        var levels = new (int, int, int)[r.ReadInt32()];
        for (var k = 0; k < levels.Length; k++)
            levels[k] = (r.ReadInt32(), r.ReadInt32(), r.ReadInt32());
        var blocks = new byte[r.ReadInt32()];
        r.ReadExactly(blocks);
        return (blocks, levels);
    }

    public static void Delete(Tile tile)
    {
        SetIndex(tile, null);
        var folder = FolderOf(tile);
        if (Directory.Exists(folder))
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(folder, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
    }
}
