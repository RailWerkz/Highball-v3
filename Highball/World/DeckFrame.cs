namespace Highball.World;

/// A bridge laid by outline as its steelwork's laid out (BridgeMeshes.PlateGirder, Truss): so far along it (s, from its one end to the
/// other), so far to its left (l) and so high over its deck (y), its sides standing Half either side of its middle whatever way each
/// really runs: slanted, drawing apart or bent. In the route's metres.
public sealed class DeckFrame
{
    /// Within so far of a side a place is as far from the side as it's laid out; between, it's the same share of the way (metres).
    private const double BySide = 1.0;

    private readonly ((double X, double Z)[] Places, double[] Along) _right, _left;
    private readonly Func<double, double, double> _height;
    private readonly Dictionary<double, Row> _rows = [];

    /// Across it, so far along: each side's place, the way it runs and its deck's height; the way from the right one to the left, and how
    /// much further along that a place is than it is from each side.
    private readonly record struct Row((double X, double Z) Right, (double X, double Z) RightWay, double RightHeight, (double X, double Z) Left, (double X, double Z) LeftWay,
        double LeftHeight, (double X, double Z) Across, double RightMore, double LeftMore);

    public double Length { get; }
    public double Half { get; }

    /// Its sides, each from its one end to the other, and how high its deck is at a place.
    public DeckFrame((double X, double Z)[] right, (double X, double Z)[] left, double length, Func<double, double, double> height)
    {
        (_right, _left, Length, _height) = (Measured(right), Measured(left), length, height);
        Half = Enumerable.Range(0, 9).Average(k => Between(On(_right, k / 8.0).At, On(_left, k / 8.0).At)) * 0.5;
    }

    public static double Between((double X, double Z) a, (double X, double Z) b) => Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Z - a.Z) * (b.Z - a.Z));

    private static ((double X, double Z)[], double[]) Measured((double X, double Z)[] places)
    {
        var along = new double[places.Length];
        for (var k = 1; k < places.Length; k++)
            along[k] = along[k - 1] + Between(places[k - 1], places[k]);
        return (places, along);
    }

    private static ((double X, double Z) At, (double X, double Z) Way) On(((double X, double Z)[] Places, double[] Along) side, double share)
    {
        var s = side.Along[^1] * share;
        var k = 0;
        while (k + 2 < side.Places.Length && s > side.Along[k + 1])
            k++;
        var (a, b, length) = (side.Places[k], side.Places[k + 1], Math.Max(side.Along[k + 1] - side.Along[k], 1e-9));
        var way = (X: (b.X - a.X) / length, Z: (b.Z - a.Z) / length);
        return ((a.X + way.X * (s - side.Along[k]), a.Z + way.Z * (s - side.Along[k])), way);
    }

    private Row At(double s)
    {
        if (_rows.TryGetValue(s, out var known))
            return known;
        var ((r, rw), (l, lw)) = (On(_right, s / Length), On(_left, s / Length));
        var wide = Math.Max(Between(r, l), 1e-9);
        var across = (X: (l.X - r.X) / wide, Z: (l.Z - r.Z) / wide);
        double More((double X, double Z) way) => JunctionGeometry.LeftOf(way) is var side ? 1.0 / Math.Clamp(across.X * side.X + across.Z * side.Z, 0.5, 1.0) : 1.0;
        return _rows[s] = new Row(r, rw, _height(r.X, r.Z), l, lw, _height(l.X, l.Z), across, More(rw), More(lw));
    }

    public double3 At(double s, double l, double y)
    {
        var row = At(s);
        (double X, double Z) FromRight(double d) => (row.Right.X + row.Across.X * d * row.RightMore, row.Right.Z + row.Across.Z * d * row.RightMore);
        (double X, double Z) FromLeft(double d) => (row.Left.X - row.Across.X * d * row.LeftMore, row.Left.Z - row.Across.Z * d * row.LeftMore);
        var (right, left) = (l + Half, Half - l);
        if (right <= BySide && right <= left)
            return FromRight(right) is var p ? new double3(p.X, row.RightHeight + y, p.Z) : default;
        if (left <= BySide)
            return FromLeft(left) is var p ? new double3(p.X, row.LeftHeight + y, p.Z) : default;
        var (a, b, t) = (FromRight(BySide), FromLeft(BySide), (right - BySide) / (2.0 * Half - 2.0 * BySide));
        var (x, z) = (a.X + (b.X - a.X) * t, a.Z + (b.Z - a.Z) * t);
        return new double3(x, _height(x, z) + y, z);
    }

    /// The way its side nearer a place runs there.
    public (double X, double Z) Way(double s, double l) => At(s) is var row && l < 0.0 ? row.RightWay : row.LeftWay;

    /// The lower of its sides' decks there.
    public double Low(double s) => At(s) is var row ? Math.Min(row.RightHeight, row.LeftHeight) : 0.0;

    /// A place a share of the way across and along it.
    public (double X, double Z) Place(double across, double share)
    {
        var (r, l) = (On(_right, share).At, On(_left, share).At);
        return (r.X + (l.X - r.X) * across, r.Z + (l.Z - r.Z) * across);
    }

    /// The narrowest it is.
    public double Narrowest => Enumerable.Range(0, 17).Min(k => Between(On(_right, k / 16.0).At, On(_left, k / 16.0).At));
}
