namespace Highball.World;

/// Where OpenStreetMap has a railway in a tunnel (TrackNetwork.OsmTunnelAt): each tile's railways tagged so, read from its downloaded
/// track (Track.bin) once.
public sealed partial class RouteWorld
{
    /// How near OpenStreetMap's railway in a tunnel a place has to be to be in it (metres: its lines are drawn about so true).
    private const double OsmTunnelNear = 6.0;

    /// Each tile's OpenStreetMap railways in tunnels, their lines' points (the route's metres).
    private readonly Dictionary<Tile, List<(double X, double Z)[]>> _osmTunnels = [];

    /// Whether OpenStreetMap has a railway in a tunnel at a place (the route's metres).
    private bool OsmTunnelAt(double x, double z)
    {
        foreach (var line in OsmTunnelsOf(Tiles.Under((x, z))))
            for (var k = 0; k + 1 < line.Length; k++)
            {
                var (a, b) = (line[k], line[k + 1]);
                var (dx, dz) = (b.X - a.X, b.Z - a.Z);
                var t = Math.Clamp(((x - a.X) * dx + (z - a.Z) * dz) / Math.Max(dx * dx + dz * dz, 1e-9), 0.0, 1.0);
                var (ex, ez) = (a.X + dx * t - x, a.Z + dz * t - z);
                if (ex * ex + ez * ez <= OsmTunnelNear * OsmTunnelNear)
                    return true;
            }

        return false;
    }

    private List<(double X, double Z)[]> OsmTunnelsOf(Tile tile)
    {
        if (_osmTunnels.TryGetValue(tile, out var known))
            return known;
        var lines = new List<(double X, double Z)[]>();
        var path = Path.Combine(TileFiles.FolderOf(tile), "Track.bin");
        try
        {
            if (File.Exists(path))
            {
                var (x0, z0) = (tile.I * Tiles.Size, -tile.J * Tiles.Size);
                foreach (var way in TileFiles.ReadWays(path))
                    if (way.Rail is { Tunnel: true })
                        lines.Add([.. Enumerable.Range(0, way.Points.Length / 2).Select(k => (x0 + (double)way.Points[k * 2], z0 - (double)way.Points[k * 2 + 1]))]);
            }
        }
        catch (Exception e) when (e is IOException or InvalidDataException)
        {
            RailWerkz.Core.Logging.Log.Warn($"Track.bin: {TileFiles.NameOf(tile)}: {e.Message}");
        }

        return _osmTunnels[tile] = lines;
    }
}
