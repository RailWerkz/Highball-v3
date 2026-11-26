using System.Globalization;
using System.IO.Compression;
using System.Xml.Linq;

namespace Highball.World;

/// A tile's terrain detail: 1 m (2049 samples a side) or 8 m (257).
public enum TileDetail { Fine, Coarse }

/// One way of OpenStreetMap's cut to a tile: its OSM id, its kind (an index into the Tiles window's road or track kinds), and its points
/// in metres from the tile's south-west corner.
public sealed record TileWay(long Id, byte Kind, float[] Points);

/// The route's tiles on disk: Content/Route/NorthAmerica/Tiles/Tile_{column}_{row}, each with its Tile.xml (its detail, region, the
/// filters it came with, when), Heights.bin (its heights, 32-bit floats, rows south to north, deflated), Cover.bin (its land cover, a
/// WorldCover class a byte for each 8 m cell, rows south to north, deflated), and Track.bin and Roads.bin (its ways). A tile's written
/// whole or not at all: into a folder of its own beside, then moved into place.
public static class TileFiles
{
    /// Cells a side of a tile's land cover (8 m each).
    public const int CoverCells = 256;

    public static string RouteFolder => Path.Combine(RailWerkz.Core.IO.ContentPath.SourceRoot, "Route", "NorthAmerica");
    public static string TilesFolder => Path.Combine(RouteFolder, "Tiles");

    public static int SamplesOf(TileDetail detail) => detail == TileDetail.Fine ? 2049 : 257;
    public static double SpacingOf(TileDetail detail) => detail == TileDetail.Fine ? 1.0 : 8.0;

    /// A tile's folder's name: its column and row, signed, four digits each.
    public static string NameOf(Tile tile) =>
        string.Create(CultureInfo.InvariantCulture, $"Tile_{tile.I:+0000;-0000}_{tile.J:+0000;-0000}");

    public static string FolderOf(Tile tile) => Path.Combine(TilesFolder, NameOf(tile));

    /// The tiles downloaded, and each one's detail (from their Tile.xml).
    public static Dictionary<Tile, TileDetail> Downloaded()
    {
        var tiles = new Dictionary<Tile, TileDetail>();
        if (!Directory.Exists(TilesFolder))
            return tiles;
        foreach (var folder in Directory.EnumerateDirectories(TilesFolder, "Tile_*"))
        {
            if (folder.EndsWith(".part", StringComparison.Ordinal))
                continue;
            var file = Path.Combine(folder, "Tile.xml");
            if (!File.Exists(file))
                continue;
            try
            {
                var root = XDocument.Load(file).Root!;
                var tile = new Tile((int)root.Attribute("Column")!, (int)root.Attribute("Row")!);
                tiles[tile] = (string?)root.Element("Detail") == "Coarse" ? TileDetail.Coarse : TileDetail.Fine;
            }
            catch (Exception e) when (e is IOException or System.Xml.XmlException or FormatException or NullReferenceException or ArgumentNullException)
            {
                RailWerkz.Core.Logging.Log.Warn($"Tiles: {file}: {e.Message}");
            }
        }

        return tiles;
    }

    /// A tile written whole: its files into a folder beside its own, then moved into place (the one it replaces, if it was downloaded
    /// before, sent to the Recycle Bin first).
    public static void Write(Tile tile, TileDetail detail, string region, string[] roads, string[] track, float[] heights, byte[] cover,
        List<TileWay> trackWays, List<TileWay> roadWays)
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

        using (var file = File.Create(Path.Combine(part, "Heights.bin")))
        using (var deflate = new ZLibStream(file, CompressionLevel.Optimal))
        using (var w = new BinaryWriter(deflate))
        {
            w.Write("HBH1"u8);
            w.Write(samples);
            w.Write((float)SpacingOf(detail));
            foreach (var h in heights)
                w.Write(h);
        }

        WriteWays(Path.Combine(part, "Track.bin"), trackWays);
        WriteWays(Path.Combine(part, "Roads.bin"), roadWays);

        using (var file = File.Create(Path.Combine(part, "Cover.bin")))
        using (var deflate = new ZLibStream(file, CompressionLevel.Optimal))
        using (var w = new BinaryWriter(deflate))
        {
            w.Write("HBC1"u8);
            w.Write(CoverCells);
            w.Write(cover);
        }

        Delete(tile);
        Directory.Move(part, final);
    }

    private static void WriteWays(string path, List<TileWay> ways)
    {
        using var w = new BinaryWriter(File.Create(path));
        w.Write("HBW1"u8);
        w.Write(ways.Count);
        foreach (var way in ways)
        {
            w.Write(way.Id);
            w.Write(way.Kind);
            w.Write(way.Points.Length / 2);
            foreach (var v in way.Points)
                w.Write(v);
        }
    }

    /// A downloaded tile's folder sent to the Recycle Bin.
    public static void Delete(Tile tile)
    {
        var folder = FolderOf(tile);
        if (Directory.Exists(folder))
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(folder, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
    }
}
