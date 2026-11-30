using System.Security.Cryptography;
using System.Text;
using Highball.Sim;
using Highball.World;

namespace Highball.Net;

/// What a route is, as one number: a hash of every file in its folder that the trains run on or what's built along them (its regions'
/// track, junctions, grades, signals, objects and roads, its ids), its terrain tiles apart (what's drawn of the ground is each player's
/// own business), and of the vehicles there are (Vehicle.xml, Coupler.xml). A player joins only a host whose route's the same as theirs
/// to the byte, so the track, its ids and the trains on it are the same for both. Worked out in the background.
public static class RouteFingerprint
{
    public static Task<string> Of(string route) => Task.Run(() =>
    {
        var folder = Path.Combine(RailWerkz.Core.IO.ContentPath.SourceRoot, "Route", route);
        var tiles = Path.Combine(folder, "Tiles") + Path.DirectorySeparatorChar;
        var files = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Where(f => !f.StartsWith(tiles, StringComparison.OrdinalIgnoreCase))
            .Select(f => (Name: "route/" + Path.GetRelativePath(folder, f), Path: f))
            .Concat(Directory.Exists(VehicleLibrary.Folder)
                ? Directory.EnumerateFiles(VehicleLibrary.Folder, "*.xml", SearchOption.AllDirectories).Select(f => (Name: "vehicles/" + Path.GetRelativePath(VehicleLibrary.Folder, f), Path: f))
                : [])
            .Select(f => (Name: f.Name.Replace('\\', '/').ToLowerInvariant(), f.Path))
            .OrderBy(f => f.Name, StringComparer.Ordinal);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var (name, path) in files)
        {
            hash.AppendData(Encoding.UTF8.GetBytes(name + "\n"));
            hash.AppendData(File.ReadAllBytes(path));
        }

        return Convert.ToHexString(hash.GetHashAndReset());
    });

    /// Whether this player has a route of the name (a folder of Content/Route with its Route.xml).
    public static bool Have(string route) => TileFiles.Routes().Contains(route, StringComparer.OrdinalIgnoreCase);
}
