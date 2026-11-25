using System.Globalization;
using System.Xml.Linq;

namespace Highball.Editor;

/// The route's regions (Regions.xml), each with its outline (its folder's Region.xml: rings of x,y in the route's projection's metres,
/// one or more a state), and which a tile is in: the region whose outline its middle falls inside.
public sealed class Regions
{
    private readonly List<(string Name, List<(double X, double Y)[]> Rings)> _regions = [];

    /// Each region's outline as latitude and longitude, for drawing on the map (each ring without its closing point).
    public List<(string Name, List<(double Lat, double Lon)[]> Rings)> Outlines { get; } = [];

    public static Regions Load(string routeFolder)
    {
        var regions = new Regions();
        var index = Path.Combine(routeFolder, "Regions.xml");
        if (!File.Exists(index))
            return regions;
        foreach (var region in XDocument.Load(index).Root!.Elements("Region"))
        {
            var (name, folder) = ((string?)region.Attribute("Name") ?? "", (string?)region.Attribute("Folder") ?? "");
            var file = Path.Combine(routeFolder, folder, "Region.xml");
            if (name.Length == 0 || !File.Exists(file))
                continue;
            var rings = new List<(double X, double Y)[]>();
            foreach (var ring in XDocument.Load(file).Root!.Element("Outline")?.Elements("Ring") ?? [])
                rings.Add([.. ring.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(p =>
                {
                    var xy = p.Split(',');
                    return (double.Parse(xy[0], CultureInfo.InvariantCulture), double.Parse(xy[1], CultureInfo.InvariantCulture));
                })]);
            regions._regions.Add((name, rings));
            regions.Outlines.Add((name, [.. rings.Select(r => r.Take(r.Length > 1 && r[0] == r[^1] ? r.Length - 1 : r.Length).Select(p => Tiles.Inverse(p.X, p.Y)).ToArray())]));
        }

        return regions;
    }

    /// The region a tile's in (by its middle), or "" if it's in none (the sea, Canada, Mexico).
    public string Of(Tile tile)
    {
        var (x, y) = ((tile.I + 0.5) * Tiles.Size, (tile.J + 0.5) * Tiles.Size);
        foreach (var (name, rings) in _regions)
            foreach (var ring in rings)
                if (Inside(ring, x, y))
                    return name;
        return "";
    }

    /// Whether a point's inside a ring (even-odd).
    private static bool Inside((double X, double Y)[] ring, double x, double y)
    {
        var inside = false;
        for (int i = 0, j = ring.Length - 1; i < ring.Length; j = i++)
        {
            var (a, b) = (ring[i], ring[j]);
            if ((a.Y > y) != (b.Y > y) && x < (b.X - a.X) * (y - a.Y) / (b.Y - a.Y) + a.X)
                inside = !inside;
        }

        return inside;
    }
}
