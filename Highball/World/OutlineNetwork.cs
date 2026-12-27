using System.Globalization;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Xml.Linq;

namespace Highball.World;

/// A concrete bridge laid by its slab's outline (DeckLook); filed in the tile its first corner's in.
public sealed class BridgeOutline : Laid<DeckLook>;

/// How a bridge's outline's laid: its corners in order round it (the route's metres, x east, z south); of its edges (each from a corner to
/// the next), which are ends (on the ground or a retaining wall: the rest are sides, open, with a parapet); and its deck's height at each
/// corner where no track's on it.
public sealed record DeckLook((double X, double Z)[] Corners, bool[] Ends, double[] Heights)
{
    /// What it's built as: steel girders under a concrete slab, or a steel deck between through plate girders or trusses along its sides.
    public BridgeType Type { get; init; }

    /// Its piers as set by hand (shares of the way from one end to the other); null: evenly, clear of what's beneath.
    public double[]? Piers { get; init; }

    /// What it's made of (material library names; null: as the bridges').
    public string? DeckMaterial { get; init; }
    public string? PierMaterial { get; init; }
    public string? SteelMaterial { get; init; }

    /// What's painted on its deck (none: ballast all over).
    public DeckPaint? Paint { get; init; }
}

/// A deck's paint: a place every metre (the route's whole metres) from X0, Z0, Wide by Deep of them, rows north to south. What isn't
/// painted is ballast.
public sealed record DeckPaint(int X0, int Z0, int Wide, int Deep, GroundPaint[] Cells)
{
    public GroundPaint At(int x, int z) => x < X0 || z < Z0 || x >= X0 + Wide || z >= Z0 + Deep ? default : Cells[(z - Z0) * Wide + x - X0];

    /// A paint over a stretch of ground, with what another had there.
    public static DeckPaint Over(int x0, int z0, int x1, int z1, DeckPaint? had)
    {
        var (wide, deep) = (x1 - x0 + 1, z1 - z0 + 1);
        var cells = new GroundPaint[wide * deep];
        if (had is not null)
            for (var z = 0; z < deep; z++)
                for (var x = 0; x < wide; x++)
                    cells[z * wide + x] = had.At(x0 + x, z0 + z);
        return new DeckPaint(x0, z0, wide, deep, cells);
    }

    public bool Any => MemoryMarshal.AsBytes(Cells.AsSpan()).IndexOfAnyExcept((byte)0) >= 0;

    /// As it's saved, and read back (with no 2 on its end: as it was first saved, an amount for each of seven materials).
    public string Text()
    {
        using var packed = new MemoryStream();
        using (var deflate = new DeflateStream(packed, CompressionLevel.Optimal, true))
            deflate.Write(MemoryMarshal.AsBytes(Cells.AsSpan()));
        return string.Create(CultureInfo.InvariantCulture, $"{X0} {Z0} {Wide} {Deep} {Convert.ToBase64String(packed.ToArray())} 2");
    }

    public static DeckPaint Of(string text)
    {
        var c = CultureInfo.InvariantCulture;
        var parts = text.Split(' ');
        var (wide, deep) = (int.Parse(parts[2], c), int.Parse(parts[3], c));
        if (wide <= 0 || deep <= 0 || (long)wide * deep > 1 << 22)
            throw new FormatException("a deck's paint");
        var cells = new GroundPaint[wide * deep];
        using var deflate = new DeflateStream(new MemoryStream(Convert.FromBase64String(parts[4])), CompressionMode.Decompress);
        if (parts.Length > 5)
            deflate.ReadExactly(MemoryMarshal.AsBytes(cells.AsSpan()));
        else
        {
            var old = new GroundPaintSecond[cells.Length];
            deflate.ReadExactly(MemoryMarshal.AsBytes(old.AsSpan()));
            cells = Array.ConvertAll(old, c => GroundPaint.Of(c));
        }

        return new DeckPaint(int.Parse(parts[0], c), int.Parse(parts[1], c), wide, deep, cells);
    }
}

/// The route's bridges laid by outline, saved a file a tile (in each region's Outlines folder, beside its Roads folder):
///
///   <OutlineDatabase Tile="Tile_+0500_+0217">
///     <Outline Id="2" Corners="1834512.204 512334.870 …" Ends="1010" Heights="182.310 …" />   (east, north: the projection's metres)
///   </OutlineDatabase>
///
/// (Ends: a 1 for each edge that's an end, from its first corner's on) with, where they're set: Type, Piers, Deck, Pier, Steel, Paint; the next id
/// in Outlines/NextIds.xml under the route (LaidNetwork).
public sealed class OutlineNetwork(string routeFolder, Regions regions) : LaidNetwork<BridgeOutline, DeckLook>(routeFolder, regions, "Outlines", "Outline")
{
    protected override (double X, double Z) PlaceOf(DeckLook look) => look.Corners[0];

    protected override DeckLook Saved(DeckLook look) => look with { Corners = [.. look.Corners.Select(p => (Math.Round(p.X, 3), Math.Round(p.Z, 3)))] };

    protected override DeckLook? Read(XElement e)
    {
        var c = CultureInfo.InvariantCulture;
        double[] Numbers(string name) => [.. ((string?)e.Attribute(name) ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(x => double.Parse(x, c))];
        var (v, heights, ends) = (Numbers("Corners"), Numbers("Heights"), (string?)e.Attribute("Ends") ?? "");
        var n = v.Length / 2;
        return n < 3 || heights.Length != n ? null : new DeckLook([.. Enumerable.Range(0, n).Select(k => (v[k * 2], -v[k * 2 + 1]))],
            [.. Enumerable.Range(0, n).Select(k => k < ends.Length && ends[k] == '1')], heights)
        {
            Type = Enum.TryParse<BridgeType>((string?)e.Attribute("Type"), out var type) ? type : BridgeType.Girder,
            Piers = e.Attribute("Piers") is null ? null : Numbers("Piers"),
            DeckMaterial = (string?)e.Attribute("Deck"), PierMaterial = (string?)e.Attribute("Pier"), SteelMaterial = (string?)e.Attribute("Steel"),
            Paint = (string?)e.Attribute("Paint") is { } paint ? DeckPaint.Of(paint) : null,
        };
    }

    protected override string Written(DeckLook look)
    {
        var c = CultureInfo.InvariantCulture;
        var text = new StringBuilder();
        text.Append(c, $"Corners=\"{Places(look.Corners)}\" Ends=\"{string.Concat(look.Ends.Select(e => e ? '1' : '0'))}\"");
        text.Append(c, $" Heights=\"{string.Join(' ', look.Heights.Select(h => h.ToString("0.000", c)))}\"");
        if (look.Type != BridgeType.Girder)
            text.Append(c, $" Type=\"{look.Type}\"");
        if (look.Piers is { } piers)
            text.Append(c, $" Piers=\"{string.Join(' ', piers.Select(p => p.ToString("0.####", c)))}\"");
        foreach (var (name, set) in new[] { ("Deck", look.DeckMaterial), ("Pier", look.PierMaterial), ("Steel", look.SteelMaterial) })
            if (set is not null)
                text.Append(c, $" {name}=\"{System.Security.SecurityElement.Escape(set)}\"");
        if (look.Paint is { Any: true } paint)
            text.Append(c, $" Paint=\"{paint.Text()}\"");
        return text.ToString();
    }
}
