using Brutal.ImGuiApi;
using Highball.App;
using Highball.Session;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// The session as it stands: whether we're in, who's here, and the proof every game agrees with the server. The route
/// title can be changed here by anyone, and everyone sees it change: a real shared edit, the same path placing track
/// will take. Leaving closes the session (and the server, if we're hosting it).
public sealed class LobbyScreen : MenuScreen
{
    private readonly string _where;
    private bool _editing;
    private string _buffer = string.Empty;

    public LobbyScreen(string where) : base("SESSION")
    {
        _where = where;
        Menu.Look = MenuLook.Rows;
        Menu.RowWidth = 720f;
        Menu.Add(new MenuItem { Label = "Status", Value = Status })
            .Add(new MenuItem { Label = "Server", Value = () => _where.ToUpperInvariant() })
            .Add(new MenuItem { Label = "Route title", Value = () => _editing ? _buffer + "_" : Client?.View.RouteTitle.ToUpperInvariant() ?? "", OnSelect = BeginEdit, Enabled = () => Client?.Joined == true })
            .Add(new MenuItem { Label = "Track", Value = Track })
            .Add(new MenuItem { Label = "In agreement", Value = Agreement, SeparatorAfter = true })
            .Add(new MenuItem { Label = "Open the editor", OnSelect = () => Game.Instance.Push(new Highball.Editor.EditorScreen(_where, ownsSession: false)), Enabled = () => Client?.Joined == true })
            .Add(new MenuItem { Label = "Leave", OnSelect = Back });
        Menu.Selected = 2;
    }

    private static SessionClient? Client => Game.Instance.Session;

    private static string Status()
    {
        var client = Client;
        if (client is null)
            return "CLOSED";
        return client.State switch
        {
            SessionClient.Phase.Connecting => "CONNECTING...",
            SessionClient.Phase.Joining => "JOINING...",
            SessionClient.Phase.Joined => $"IN, AS PLAYER {client.PlayerId}",
            _ => (client.Reason ?? "CLOSED").ToUpperInvariant(),
        };
    }

    /// How many of the server's checksums ours matched, and any that didn't.
    private static string Agreement()
    {
        var client = Client;
        if (client is null || !client.Joined)
            return "-";
        return client.Desyncs == 0 ? $"YES, {client.ChecksumsMatched} CHECKS" : $"{client.Desyncs} DESYNCS (RESYNCED)";
    }

    private Highball.Session.Route.RouteState? _counted;
    private string _track = "-";

    /// What the shared route holds (counted again only when it's a different route).
    private string Track()
    {
        var route = Client is { Joined: true } client ? client.Confirmed.Route : null;
        if (route is null)
            return "-";
        if (!ReferenceEquals(route, _counted))
        {
            _counted = route;
            var rails = route.AllWays.Where(w => w.Rail).ToList();
            _track = route.IsEmpty ? "NO ROUTE" : $"{rails.Count(w => w.Id < 0):N0} LAID OF {rails.Count:N0} LINES";
        }

        return _track;
    }

    private void BeginEdit()
    {
        if (Client is not { Joined: true } client)
            return;
        _editing = true;
        _buffer = client.View.RouteTitle;
    }

    protected override void Back()
    {
        Game.Instance.LeaveSession();
        base.Back();
    }

    public override void Update(float dt)
    {
        if (!_editing)
        {
            Menu.Update();
            return;
        }

        if (Keyboard.Edit(ref _buffer, SetRouteTitle.MaxLength))
        {
            _editing = false;
            if (Client?.Submit(new SetRouteTitle(_buffer.Trim()), out var why) == false)
                Notify(why ?? "Refused");
            else
                Sfx.Select();
        }
        else if (ImGui.IsKeyPressed(ImGuiKey.Escape))
        {
            _editing = false;
            Sfx.Back();
        }
    }

    protected override (string Key, string Action)[] HintKeys() => _editing
        ? [("ENTER", "Save"), ("ESC", "Cancel")]
        : [("ENTER", "Select"), ("ESC", "Leave")];

    /// Who's here, beside the menu.
    protected override void DrawRight(ImDrawListPtr draw, float2 size)
    {
        var client = Client;
        var left = S(110f) + S(Menu.RowWidth) + S(60f);
        var top = MenuTop(size);
        Canvas.Spaced(draw, Bold, S(13f), new float2(left, top), Accent, "PLAYERS", 0.24f);
        if (client is not { Joined: true })
            return;

        var y = top + S(34f);
        foreach (var player in client.Confirmed.Players.Values)
        {
            var you = player.Id == client.PlayerId;
            Canvas.Lamp(draw, new float2(left + S(6f), y + S(10f)), S(4f), you ? Accent : Clear);
            Canvas.Text(draw, Medium, S(18f), new float2(left + S(24f), y), Text, player.Name + (you ? "  (YOU)" : ""));
            y += S(32f);
        }
    }
}
