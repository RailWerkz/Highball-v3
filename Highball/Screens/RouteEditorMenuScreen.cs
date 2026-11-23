using Highball.App;
using Highball.Editor;
using Highball.Session;
using RailWerkz.Core.Logging;
using RailWerkz.Core.Settings;
using RailWerkz.UI;

namespace Highball.Screens;

/// How to edit: alone (the server on a thread here), hosting so others can edit with you, or joining someone else's
/// session. All three open the same editor on a session.
public sealed class RouteEditorMenuScreen : MenuScreen
{
    /// What to do as soon as it opens (--open hosteditor / joineditor).
    public enum Start { Nothing, Host, Join }

    private Start _start;

    public RouteEditorMenuScreen(Start start = Start.Nothing) : base("ROUTE EDITOR")
    {
        _start = start;
        Menu.Add(new MenuItem { Label = "EDIT ALONE", Detail = Routes.World, OnSelect = EditAlone })
            .Add(new MenuItem { Label = "HOST EDITING", OnSelect = Host })
            .Add(new MenuItem { Label = "JOIN EDITING", OnSelect = Join, SeparatorAfter = true })
            .Add(new MenuItem { Label = "BACK", OnSelect = Back });
    }

    public override void Update(float dt)
    {
        if (_start != Start.Nothing)
        {
            var start = _start;
            _start = Start.Nothing;
            if (start == Start.Host)
                Host();
            else
                Join();
        }

        base.Update(dt);
    }

    private static string PlayerName => DevArgs.Name ?? Settings.Current.DriverName;

    private static SessionState WorldState()
    {
        var route = Routes.LoadWorld();
        return new SessionState { RouteTitle = route.Info.Name.Length > 0 ? route.Info.Name : "Untitled", Route = route };
    }

    public static void EditAlone()
    {
        var local = LocalSession.Start(PlayerName, WorldState());
        Game.Instance.UseSession(local.Client, local);
        Game.Instance.Push(new EditorScreen("Editing alone", ownsSession: true));
    }

    private void Host()
    {
        var port = DevArgs.Port ?? Settings.Current.Port;
        var hosted = HostedSession.Start(PlayerName, port, WorldState(), out var error);
        if (hosted is null)
        {
            Log.Warn($"Host editing: {error}");
            Notify($"Couldn't host: {error}");
            return;
        }

        Game.Instance.UseSession(hosted.Client, hosted);
        Game.Instance.Push(new EditorScreen($"Hosting on UDP {port}", ownsSession: true));
    }

    private void Join()
    {
        var (address, port) = (DevArgs.Server ?? Settings.Current.LastHost, DevArgs.Port ?? Settings.Current.Port);
        var joined = JoinedSession.Start(PlayerName, address, port, out var error);
        if (joined is null)
        {
            Notify($"Couldn't join: {error}");
            return;
        }

        Game.Instance.UseSession(joined.Client, joined);
        Game.Instance.Push(new EditorScreen($"{address}:{port}", ownsSession: true));
    }
}
