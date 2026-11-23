using RailWerkz.Network;

namespace Highball.Session.Route;

/// Where something is kept: a 2 km cell, or Loose for what has no place of its own (a way taken out by hand, a
/// setting for the whole route).
public readonly record struct CellKey(int I, int J) : IComparable<CellKey>
{
    public static readonly CellKey Loose = new(int.MinValue, int.MinValue);

    public bool IsLoose => this == Loose;

    public static CellKey Of(CellId cell) => new(cell.I, cell.J);

    public int CompareTo(CellKey other) => I != other.I ? I.CompareTo(other.I) : J.CompareTo(other.J);

    public override string ToString() => IsLoose ? "Loose" : $"{I}_{J}";

    public static bool TryParse(string text, out CellKey key)
    {
        if (text == "Loose")
        {
            key = Loose;
            return true;
        }

        key = default;
        if (!CellId.TryParse(text, out var cell))
            return false;
        key = Of(cell);
        return true;
    }
}

/// Everything kept in one cell: what was laid there, by what it's known by. A cell is never changed once made: an edit
/// makes a new cell with the change in it, so a copy of the route (a player's predicted view, a save in the background)
/// shares every cell the edit didn't touch, and a cell's bytes and hash are worked out once.
///
/// What goes in which cell: a way by its first point, a node, a switch's size and curve by where its node is, a shape
/// by where its first piece starts, a carried item by where it stands; anything with no place in Loose.
public sealed class RouteCell
{
    public const int Format = 1;

    public CellKey Key { get; }
    public IReadOnlyDictionary<long, Way> Ways { get; }
    public IReadOnlyDictionary<long, TaggedNode> Nodes { get; }

    /// A switch's size, No. N, by its node (0: as mapped).
    public IReadOnlyDictionary<long, int> SwitchSizes { get; }

    /// How far a switch's diverging curve reaches, by its node, where set by hand.
    public IReadOnlyDictionary<long, float> SwitchCurves { get; }

    public IReadOnlyDictionary<long, LineShape> Shapes { get; }

    /// By kind, then by their place in v2's file.
    public IReadOnlyList<CarriedItem> Items { get; }

    public IReadOnlyList<TerrainEdit> TerrainEdits { get; }

    private byte[]? _bytes;
    private ulong? _hash;

    public RouteCell(CellKey key, IEnumerable<Way> ways, IEnumerable<TaggedNode> nodes, IEnumerable<KeyValuePair<long, int>> switchSizes,
        IEnumerable<KeyValuePair<long, float>> switchCurves, IEnumerable<LineShape> shapes, IEnumerable<CarriedItem> items, IEnumerable<TerrainEdit> terrainEdits)
    {
        Key = key;
        Ways = new SortedDictionary<long, Way>(ways.ToDictionary(w => w.Id));
        Nodes = new SortedDictionary<long, TaggedNode>(nodes.ToDictionary(n => n.Id));
        SwitchSizes = new SortedDictionary<long, int>(switchSizes.ToDictionary());
        SwitchCurves = new SortedDictionary<long, float>(switchCurves.ToDictionary());
        Shapes = new SortedDictionary<long, LineShape>(shapes.ToDictionary(s => s.Key));
        Items = [.. items.OrderBy(i => i.Kind, StringComparer.Ordinal).ThenBy(i => i.Order)];
        TerrainEdits = [.. terrainEdits.OrderBy(t => t.Tile.I).ThenBy(t => t.Tile.J)];
    }

    public bool IsEmpty => Ways.Count == 0 && Nodes.Count == 0 && SwitchSizes.Count == 0 && SwitchCurves.Count == 0 && Shapes.Count == 0 &&
                           Items.Count == 0 && TerrainEdits.Count == 0;

    /// The cell as bytes: what's saved in its file (compressed) and what's sent to a player joining. Always the same
    /// for the same contents, on every machine.
    public byte[] Bytes => _bytes ??= Encode();

    public ulong Hash => _hash ??= SessionState.Fnv(Bytes);

    private byte[] Encode()
    {
        var w = new NetWriter().Reset();
        w.I32(Format).I32(Key.I).I32(Key.J);
        w.I32(Ways.Count);
        foreach (var way in Ways.Values)
            way.Write(w);
        w.I32(Nodes.Count);
        foreach (var node in Nodes.Values)
            node.Write(w);
        w.I32(SwitchSizes.Count);
        foreach (var (node, size) in SwitchSizes)
            w.I64(node).I32(size);
        w.I32(SwitchCurves.Count);
        foreach (var (node, reach) in SwitchCurves)
            w.I64(node).F32(reach);
        w.I32(Shapes.Count);
        foreach (var shape in Shapes.Values)
            shape.Write(w);
        w.I32(Items.Count);
        foreach (var item in Items)
            item.Write(w);
        w.I32(TerrainEdits.Count);
        foreach (var edit in TerrainEdits)
            edit.Write(w);
        return w.ToArray();
    }

    public static RouteCell Decode(ReadOnlySpan<byte> bytes)
    {
        var r = NetReader.Raw(bytes);
        var format = r.I32();
        if (format != Format)
            throw new InvalidDataException($"Route cell format {format}; this game reads {Format}.");
        var key = new CellKey(r.I32(), r.I32());

        var ways = new List<Way>();
        for (var n = RouteCodec.Count(ref r, 9); n > 0; n--)
            ways.Add(Way.Read(ref r));
        var nodes = new List<TaggedNode>();
        for (var n = RouteCodec.Count(ref r, 24); n > 0; n--)
            nodes.Add(TaggedNode.Read(ref r));
        var sizes = new List<KeyValuePair<long, int>>();
        for (var n = RouteCodec.Count(ref r, 12); n > 0; n--)
            sizes.Add(new(r.I64(), r.I32()));
        var curves = new List<KeyValuePair<long, float>>();
        for (var n = RouteCodec.Count(ref r, 12); n > 0; n--)
            curves.Add(new(r.I64(), r.F32()));
        var shapes = new List<LineShape>();
        for (var n = RouteCodec.Count(ref r, 12); n > 0; n--)
            shapes.Add(LineShape.Read(ref r));
        var items = new List<CarriedItem>();
        for (var n = RouteCodec.Count(ref r, 12); n > 0; n--)
            items.Add(CarriedItem.Read(ref r));
        var edits = new List<TerrainEdit>();
        for (var n = RouteCodec.Count(ref r, 12); n > 0; n--)
            edits.Add(TerrainEdit.Read(ref r));

        if (!r.Complete)
            throw new InvalidDataException($"Route cell {key}: the bytes don't hold exactly one cell.");
        var cell = new RouteCell(key, ways, nodes, sizes, curves, shapes, items, edits);
        cell._bytes = bytes.ToArray();
        return cell;
    }
}
