using Highball.Session.Route;
using RailWerkz.Core.IO;

namespace Highball.App;

/// Where the game's routes are: Content/Routes in the repository (routes are working data, never copied into a build).
public static class Routes
{
    public static string Folder => Path.Combine(ContentPath.SourceRoot, "Routes");

    /// The one world the editor edits.
    public static string World => Path.Combine(Folder, "World");

    public static IReadOnlyList<string> All() =>
        Directory.Exists(Folder) ? [.. Directory.GetDirectories(Folder).Where(RouteFiles.Exists).Order(StringComparer.OrdinalIgnoreCase)] : [];

    /// The world, or an empty route if there isn't one yet.
    public static RouteState LoadWorld() => RouteFiles.Exists(World) ? RouteFiles.Load(World) : RouteState.Empty();
}
