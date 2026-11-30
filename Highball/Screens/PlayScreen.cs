using Highball.App;
using Highball.World;
using RailWerkz.UI;

namespace Highball.Screens;

/// Setting up a game, alone (Singleplayer) or hosting others (Multiplayer: the player's game is the host's, and the others join it):
/// the route to play (one of Content/Route's), and starting it.
public sealed class PlayScreen : MenuScreen
{
    private readonly string[] _routes = TileFiles.Routes();
    private int _route;

    public PlayScreen(bool multiplayer) : base(multiplayer ? "MULTIPLAYER" : "SINGLEPLAYER")
    {
        Menu.Look = MenuLook.Rows;
        _route = Math.Max(0, Array.IndexOf(_routes, TileFiles.Route));
        Menu.Add(new MenuItem
        {
            Label = "Route",
            Value = () => _routes.Length > 0 ? _routes[_route] : "",
            OnChange = d => _route = Math.Clamp(_route + d, 0, Math.Max(_routes.Length - 1, 0)),
            SeparatorAfter = true,
        });
        Menu.Add(new MenuItem
        {
            Label = multiplayer ? "Host game" : "Play",
            Enabled = () => _routes.Length > 0,
            OnSelect = () => Game.Instance.Push(new GameScreen(_routes[_route])),
        });
    }
}
