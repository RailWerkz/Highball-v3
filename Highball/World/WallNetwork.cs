using System.Globalization;
using System.Text;
using System.Xml.Linq;

namespace Highball.World;

/// A retaining wall: how it's laid (WallLook); filed in the tile its first point's in.
public sealed class RetainingWall : Laid<WallLook>;

/// How a retaining wall's laid: the points along its face at its foot, in order (the route's metres, x east, z south), and whether the
/// ground it holds up is on its left as they run (else on its right).
public sealed record WallLook((double X, double Z)[] Points, bool HighLeft)
{
    /// The height its top's set to at each of its points (metres above the sea); null: it follows the ground behind it.
    public double[]? Tops { get; init; }

    /// How thick it is, and how far either side of it the ground's shaped (metres).
    public double Thick { get; init; } = WallLine.Thick;
    public double Reach { get; init; } = WallLine.Reach;

    /// What it's made of (a material library name; null: as the bridges' decks), and what stands along its top.
    public string? Material { get; init; }
    public WallEdge Edge { get; init; }

    /// Whether it's a bridge's own abutment or wing wall (OutlineDeck), not one laid by hand: there's none of it where there's no drop.
    public bool Abutment { get; init; }

    /// Its ends as it runs with its high side on its left.
    public (double X, double Z) Start => HighLeft ? Points[0] : Points[^1];
    public (double X, double Z) End => HighLeft ? Points[^1] : Points[0];

    public double Length => Enumerable.Range(0, Math.Max(Points.Length - 1, 0)).Sum(k =>
        Math.Sqrt(Math.Pow(Points[k + 1].X - Points[k].X, 2) + Math.Pow(Points[k + 1].Z - Points[k].Z, 2)));
}

/// What stands along a retaining wall's top.
public enum WallEdge { None, Parapet, Railing }

/// The route's retaining walls, saved a file a tile (in each region's Walls folder, beside its Roads folder):
///
///   <WallDatabase Tile="Tile_+0500_+0217">
///     <Wall Id="3" High="Left" Points="1834512.204 512334.870 1834530.110 512351.020 …" />   (east, north: the projection's metres)
///   </WallDatabase>
///
/// with, where they're set: Tops (the height of its top at each point), Thick, Reach, Material, Along ("Parapet" or "Railing");
/// the next id in Walls/NextIds.xml under the route (LaidNetwork).
public sealed class WallNetwork(string routeFolder, Regions regions) : LaidNetwork<RetainingWall, WallLook>(routeFolder, regions, "Walls", "Wall")
{
    public IReadOnlyDictionary<int, RetainingWall> Walls => Items;

    protected override (double X, double Z) PlaceOf(WallLook look) => look.Points[0];

    /// Its points to the millimetre, as they're saved: two walls joined are as joined read back.
    protected override WallLook Saved(WallLook look) => look with { Points = [.. look.Points.Select(p => (Math.Round(p.X, 3), Math.Round(p.Z, 3)))] };

    protected override WallLook? Read(XElement e)
    {
        var c = CultureInfo.InvariantCulture;
        var v = ((string)e.Attribute("Points")!).Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(x => double.Parse(x, c)).ToArray();
        var tops = ((string?)e.Attribute("Tops"))?.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(x => double.Parse(x, c)).ToArray();
        return v.Length < 4 ? null : new WallLook([.. Enumerable.Range(0, v.Length / 2).Select(k => (v[k * 2], -v[k * 2 + 1]))], (string?)e.Attribute("High") != "Right")
        {
            Tops = tops is not null && tops.Length == v.Length / 2 ? tops : null,
            Thick = Math.Clamp((double?)e.Attribute("Thick") ?? WallLine.Thick, WallLine.ThickLeast, WallLine.ThickMost),
            Reach = Math.Clamp((double?)e.Attribute("Reach") ?? WallLine.Reach, WallLine.ReachLeast, WallLine.ReachFurthest),
            Material = (string?)e.Attribute("Material"),
            Edge = Enum.TryParse<WallEdge>((string?)e.Attribute("Along"), out var edge) ? edge : WallEdge.None,
        };
    }

    protected override string Written(WallLook look) =>
        string.Create(CultureInfo.InvariantCulture, $"High=\"{(look.HighLeft ? "Left" : "Right")}\" Points=\"{Places(look.Points)}\"{Settings(look)}");

    /// Walls joined end to end, their high sides the same way, as runs (one that isn't joined, alone): each in order as it runs with its
    /// high side on its left. The ground's cut along a run as one line, so nothing opens where its walls meet. Where more than two meet,
    /// the first two (by number) are joined.
    public static List<List<RetainingWall>> Runs(IEnumerable<RetainingWall> walls)
    {
        static (double, double) Key((double X, double Z) p) => (Math.Round(p.X, 3), Math.Round(p.Z, 3));
        var ordered = walls.Where(w => w.Look.Points.Length >= 2).OrderBy(w => w.Id).ToList();
        var starting = ordered.GroupBy(w => Key(w.Look.Start)).ToDictionary(g => g.Key, g => g.ToList());
        var (next, joined) = (new Dictionary<RetainingWall, RetainingWall>(), new HashSet<RetainingWall>());
        foreach (var wall in ordered)
            if (starting.TryGetValue(Key(wall.Look.End), out var from) && from.Find(w => w != wall && !joined.Contains(w)) is { } on)
            {
                next[wall] = on;
                joined.Add(on);
            }

        var runs = new List<List<RetainingWall>>();
        var taken = new HashSet<RetainingWall>();
        // (Those nothing leads to first; what's left goes round in rings, each opened at its first.)
        foreach (var first in ordered.Where(w => !joined.Contains(w)).Concat(ordered))
        {
            if (!taken.Add(first))
                continue;
            var run = new List<RetainingWall> { first };
            while (next.TryGetValue(run[^1], out var on) && taken.Add(on))
                run.Add(on);
            runs.Add(run);
        }

        return runs;
    }

    /// What's set on a wall, as its attributes (nothing for what isn't).
    private static string Settings(WallLook look)
    {
        var c = CultureInfo.InvariantCulture;
        var text = new StringBuilder();
        if (look.Tops is { } tops)
            text.Append(c, $" Tops=\"{string.Join(' ', tops.Select(t => t.ToString("0.000", c)))}\"");
        if (look.Thick != WallLine.Thick)
            text.Append(c, $" Thick=\"{look.Thick:0.###}\"");
        if (look.Reach != WallLine.Reach)
            text.Append(c, $" Reach=\"{look.Reach:0.###}\"");
        if (look.Material is { } material)
            text.Append(c, $" Material=\"{System.Security.SecurityElement.Escape(material)}\"");
        if (look.Edge != WallEdge.None)
            text.Append(c, $" Along=\"{look.Edge}\"");
        return text.ToString();
    }
}
