using Brutal.ImGuiApi;
using Highball.App;
using Highball.Session;
using RailWerkz.Core.Logging;
using RailWerkz.Core.Settings;
using RailWerkz.UI;

namespace Highball.Screens;

/// Host a session or join one: typed fields for the name and address, left and right for the port.
public sealed class MultiplayerScreen : MenuScreen
{
    private enum Field { None, Name, Address }

    /// What to do as soon as it opens (--open host / join).
    public enum Start { Nothing, Host, Join }

    private Start _start;

    private Field _editing;
    private string _buffer = string.Empty;

    public MultiplayerScreen(Start start = Start.Nothing) : base("MULTIPLAYER")
    {
        _start = start;
        Menu.Look = MenuLook.Rows;
        Menu.RowWidth = 640f;
        var s = Settings.Current;

        Menu.Add(new MenuItem { Label = "Your name", Value = () => Shown(Field.Name, s.DriverName), OnSelect = () => BeginEdit(Field.Name, s.DriverName) })
            .Add(new MenuItem { Label = "Server address", Value = () => Shown(Field.Address, s.LastHost), OnSelect = () => BeginEdit(Field.Address, s.LastHost) })
            .Add(new MenuItem { Label = "Port", Value = () => s.Port.ToString(), OnChange = d => s.Port = Math.Clamp(s.Port + d, 1024, 65535), SeparatorAfter = true })
            .Add(new MenuItem { Label = "Host a session", OnSelect = Host })
            .Add(new MenuItem { Label = "Join a session", OnSelect = Join, SeparatorAfter = true })
            .Add(new MenuItem { Label = "Back", OnSelect = Back });
    }

    private static string PlayerName => DevArgs.Name ?? Settings.Current.DriverName;
    private static string Address => DevArgs.Server ?? Settings.Current.LastHost;
    private static int Port => DevArgs.Port ?? Settings.Current.Port;

    private void Host()
    {
        Settings.Save();
        var route = Routes.LoadWorld();
        var state = new SessionState { RouteTitle = route.Info.Name.Length > 0 ? route.Info.Name : "Untitled", Route = route };
        var hosted = HostedSession.Start(PlayerName, Port, state, out var error);
        if (hosted is null)
        {
            Log.Warn($"Host: {error}");
            Notify($"Couldn't host: {error}");
            return;
        }

        Game.Instance.UseSession(hosted.Client, hosted);
        Game.Instance.Push(new LobbyScreen($"Hosting on UDP {Port}"));
    }

    private void Join()
    {
        Settings.Save();
        var joined = JoinedSession.Start(PlayerName, Address, Port, out var error);
        if (joined is null)
        {
            Log.Warn($"Join: {error}");
            Notify($"Couldn't join: {error}");
            return;
        }

        Game.Instance.UseSession(joined.Client, joined);
        Game.Instance.Push(new LobbyScreen($"{Address}:{Port}"));
    }

    private string Shown(Field field, string value) => _editing == field ? _buffer + "_" : value;

    private void BeginEdit(Field field, string value)
    {
        _editing = field;
        _buffer = value;
    }

    private void EndEdit(bool keep)
    {
        var s = Settings.Current;
        if (keep && _buffer.Trim().Length > 0)
        {
            if (_editing == Field.Name)
                s.DriverName = _buffer.Trim().ToUpperInvariant();
            else
                s.LastHost = _buffer.Trim();
            Settings.Save();
            Sfx.Select();
        }
        else
            Sfx.Back();

        _editing = Field.None;
    }

    protected override void Back()
    {
        Settings.Save();
        base.Back();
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

        if (_editing == Field.None)
        {
            Menu.Update();
            return;
        }

        Func<char, bool> allow = _editing == Field.Address ? c => char.IsLetterOrDigit(c) || c is '.' or '-' or ':' : c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_';
        if (Keyboard.Edit(ref _buffer, _editing == Field.Name ? 20 : 64, allow))
            EndEdit(true);
        else if (ImGui.IsKeyPressed(ImGuiKey.Escape))
            EndEdit(false);
    }

    protected override (string Key, string Action)[] HintKeys() => _editing != Field.None
        ? [("ENTER", "Save"), ("ESC", "Cancel")]
        : [("ENTER", "Select"), ("← →", "Change"), ("ESC", "Back")];
}
