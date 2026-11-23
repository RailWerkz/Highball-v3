using Highball.App;
using Highball.Session;
using RailWerkz.Core.Settings;

namespace Highball.Editor;

/// Opens the route editor on the world: just this player, the route kept in the same shared form the server and the
/// players run on, so whatever's built here is exactly what multiplayer gets.
public static class EditorLauncher
{
    public static void Open()
    {
        var route = Routes.LoadWorld();
        var state = new SessionState { RouteTitle = route.Info.Name.Length > 0 ? route.Info.Name : "Untitled", Route = route };
        var local = LocalSession.Start(DevArgs.Name ?? Settings.Current.DriverName, state);
        Game.Instance.UseSession(local.Client, local);
        Game.Instance.Push(new EditorScreen());
    }
}
