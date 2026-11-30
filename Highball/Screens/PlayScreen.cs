using Highball.App;
using Highball.Net;
using Highball.World;
using RailWerkz.UI;

namespace Highball.Screens;

/// Setting up a game. Singleplayer: the route to play (one of Content/Route's), and Play. Multiplayer: the route, the UDP port, and Host
/// game (others join this player's game); or the host's address (and its port, the same row), and Join (the host's route, which this
/// player must have too). The port and the address are typed while their row's picked (digits, and the address's dots).
public sealed class PlayScreen : MenuScreen
{
    private readonly string[] _routes = TileFiles.Routes();
    private int _route;
    private string _port = Protocol.DefaultPort.ToString(System.Globalization.CultureInfo.InvariantCulture), _address = "";
    private readonly MenuItem? _portRow, _addressRow;

    public PlayScreen(bool multiplayer) : base(multiplayer ? "MULTIPLAYER" : "SINGLEPLAYER")
    {
        Menu.Look = MenuLook.Rows;
        _route = Math.Max(0, Array.IndexOf(_routes, TileFiles.Route));
        Menu.Add(new MenuItem
        {
            Label = "Route",
            Value = () => _routes.Length > 0 ? _routes[_route] : "",
            OnChange = d => _route = Math.Clamp(_route + d, 0, Math.Max(_routes.Length - 1, 0)),
            SeparatorAfter = !multiplayer,
        });
        if (!multiplayer)
        {
            Menu.Add(new MenuItem
            {
                Label = "Play",
                Enabled = () => _routes.Length > 0,
                OnSelect = () => Game.Instance.Push(new GameScreen(GameRole.Alone, _routes[_route])),
            });
            return;
        }

        Menu.Add(_portRow = new MenuItem { Label = "Port", Value = () => _port, SeparatorAfter = true });
        Menu.Add(new MenuItem
        {
            Label = "Host game",
            Enabled = () => _routes.Length > 0 && Port is not null,
            OnSelect = () => Game.Instance.Push(new GameScreen(GameRole.Host, _routes[_route], port: Port!.Value)),
            SeparatorAfter = true,
        });
        Menu.Add(_addressRow = new MenuItem { Label = "Host's address", Value = () => _address });
        Menu.Add(new MenuItem
        {
            Label = "Join",
            Enabled = () => _address.Length > 0 && Port is not null,
            OnSelect = () => Game.Instance.Push(new GameScreen(GameRole.Join, address: _address, port: Port!.Value)),
        });
    }

    /// The port typed, if it's one.
    private int? Port => int.TryParse(_port, out var port) && port is > 0 and < 65536 ? port : null;

    public override void Update(float dt)
    {
        if (Menu.Current is { } row && row == _portRow)
            Keyboard.Edit(ref _port, 5, char.IsAsciiDigit);
        else if (Menu.Current is { } picked && picked == _addressRow)
            Keyboard.Edit(ref _address, 45, c => char.IsAsciiDigit(c) || c == '.');
        base.Update(dt);
    }

    /// Backspace on a row being typed takes off its last character (Keyboard.Edit), not the screen.
    protected override void Back()
    {
        if (Menu.Current is { } row && (row == _portRow || row == _addressRow) && Brutal.ImGuiApi.ImGui.IsKeyPressed(Brutal.ImGuiApi.ImGuiKey.Backspace, false))
            return;
        base.Back();
    }
}
