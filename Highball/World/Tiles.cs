namespace Highball.World;

/// A tile of the route: a 2048 m square of the route's projection, by its column and row (x and y divided by the tile's size).
public readonly record struct Tile(int I, int J);

/// The route's tiles and the projection they're squares in: one Lambert conformal conic for all of North America (ESRI:102004, the
/// contiguous United States' own: WGS84, standard parallels 33° and 45° north, centred on 39° north, 96° west; Snyder's ellipsoidal
/// formulas). Conformal, so shapes and angles are true everywhere; its scale drifts slowly away from the standard parallels (about a
/// percent across most of the country), and one grid covers it all, with no seams.
public static class Tiles
{
    public const double Size = 2048.0;

    private const double A = 6378137.0, F = 1.0 / 298.257223563;
    private const double Lat0 = 39.0, Lon0 = -96.0, Lat1 = 33.0, Lat2 = 45.0;
    private static readonly double E = Math.Sqrt(F * (2.0 - F));
    private static readonly double N, Scale, Rho0;

    static Tiles()
    {
        var (phi1, phi2) = (Lat1 * Math.PI / 180.0, Lat2 * Math.PI / 180.0);
        var (m1, m2) = (M(phi1), M(phi2));
        var (t1, t2) = (T(phi1), T(phi2));
        N = (Math.Log(m1) - Math.Log(m2)) / (Math.Log(t1) - Math.Log(t2));
        Scale = A * m1 / (N * Math.Pow(t1, N));
        Rho0 = Scale * Math.Pow(T(Lat0 * Math.PI / 180.0), N);
    }

    private static double M(double phi)
    {
        var sin = Math.Sin(phi);
        return Math.Cos(phi) / Math.Sqrt(1.0 - E * E * sin * sin);
    }

    private static double T(double phi)
    {
        var sin = Math.Sin(phi);
        return Math.Tan(Math.PI / 4.0 - phi / 2.0) / Math.Pow((1.0 - E * sin) / (1.0 + E * sin), E / 2.0);
    }

    /// A place's x (east) and y (north) in the projection, metres.
    public static (double X, double Y) Forward(double lat, double lon)
    {
        var rho = Scale * Math.Pow(T(lat * Math.PI / 180.0), N);
        var theta = N * (lon - Lon0) * Math.PI / 180.0;
        return (rho * Math.Sin(theta), Rho0 - rho * Math.Cos(theta));
    }

    /// The projection's x and y as latitude and longitude, degrees.
    public static (double Lat, double Lon) Inverse(double x, double y)
    {
        var dy = Rho0 - y;
        var rho = Math.Sqrt(x * x + dy * dy);
        var theta = Math.Atan2(x, dy);
        var t = Math.Pow(rho / Scale, 1.0 / N);
        var phi = Math.PI / 2.0 - 2.0 * Math.Atan(t);
        for (var k = 0; k < 8; k++)
        {
            var sin = Math.Sin(phi);
            phi = Math.PI / 2.0 - 2.0 * Math.Atan(t * Math.Pow((1.0 - E * sin) / (1.0 + E * sin), E / 2.0));
        }

        return (phi * 180.0 / Math.PI, Lon0 + theta / N * 180.0 / Math.PI);
    }

    /// How far true north is turned from the grid's north (+y) at a longitude, degrees clockwise: the meridians lean in towards the
    /// cone's apex, so east of the central meridian true north is to the left of grid north, west of it to the right.
    public static double Convergence(double lon) => -N * (lon - Lon0);

    /// The tile a place is in.
    public static Tile At(double lat, double lon)
    {
        var (x, y) = Forward(lat, lon);
        return new Tile((int)Math.Floor(x / Size), (int)Math.Floor(y / Size));
    }

    /// The tile a point's in, from metres east (x) and south (z, so minus north) of a tile's corner: the route's metres give the
    /// route's tiles, the world's (from the terrain's origin tile) the world's.
    public static Tile Under(double x, double z) => new((int)Math.Floor(x / Size), (int)Math.Floor(-z / Size));

    public static Tile Under((double X, double Z) p) => Under(p.X, p.Z);

    /// A tile's corners as latitude and longitude: south-west, south-east, north-east, north-west.
    public static (double Lat, double Lon)[] CornersOf(Tile tile)
    {
        var (x0, y0) = (tile.I * Size, tile.J * Size);
        return [Inverse(x0, y0), Inverse(x0 + Size, y0), Inverse(x0 + Size, y0 + Size), Inverse(x0, y0 + Size)];
    }
}
