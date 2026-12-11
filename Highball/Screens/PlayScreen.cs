using System.Globalization;
using Brutal.ImGuiApi;
using Highball.App;
using Highball.Net;
using Highball.World;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// Setting up a game, first step: the route (one of Content/Route's, by its name), in a list on the left; Select Train goes on
/// to the train (TrainScreen), and from there into the game. Multiplayer: under the routes, hosting (others join this player's game, on
/// its port) or joining (the host's address and port; the route's the host's, which this player must have too).
public sealed class PlayScreen(bool multiplayer) : MenuScreen
{
    private readonly string[] _routes = TileFiles.Routes();
    private string[][]? _routeRows;
    private readonly Table _routeList = new(("Route", 1f));

    /// Multiplayer: joining (else hosting), the port and the host's address as typed, and which is being typed in.
    private bool _join;
    private string _port = Protocol.DefaultPort.ToString(CultureInfo.InvariantCulture), _address = "";
    private bool _typingPort, _typingAddress;

    /// Joining: the games heard on the local network, listed (picking one fills in its address and port; opening it joins), and the one
    /// picked (its address and port).
    private LanServers? _lan;
    private readonly Table _serverList = new(("Server", 1.1f), ("Route", 1f), ("Players", 0.45f));
    private (string Address, int Port)? _server;

    public override void Enter()
    {
        base.Enter();
        _routeList.Picked = _routes.Length == 0 ? -1 : Math.Max(0, Array.IndexOf(_routes, TileFiles.Route));
    }

    public override void Exit()
    {
        _lan?.Dispose();
        _lan = null;
        base.Exit();
    }

    private string? Route => _routeList.Picked >= 0 && _routeList.Picked < _routes.Length ? _routes[_routeList.Picked] : null;

    /// The port typed, if it's one.
    private int? Port => int.TryParse(_port, out var port) && port is > 0 and < 65536 ? port : null;

    protected override string Title => multiplayer ? "Multiplayer" : "Singleplayer";

    protected override string Primary => "Select Train";

    protected override bool PrimaryEnabled => !multiplayer ? Route is not null : Port is not null && (_join ? _address.Length > 0 : Route is not null);

    protected override void OnPrimary()
    {
        if (!PrimaryEnabled)
            return;
        var (route, port, address) = (Route, Port ?? Protocol.DefaultPort, _address);
        if (!multiplayer)
            Game.Instance.Push(new TrainScreen("Launch", route!, (train, start) => new GameScreen(GameRole.Alone, route!, train: train, start: start)));
        else if (_join)
            Game.Instance.Push(new TrainScreen("Join", null, (train, start) => new GameScreen(GameRole.Join, address: address, port: port, train: train, start: start)));
        else
            Game.Instance.Push(new TrainScreen("Host", route!, (train, start) => new GameScreen(GameRole.Host, route!, port: port, train: train, start: start)));
    }

    protected override void DrawPage(ImDrawListPtr draw, float2 min, float2 max)
    {
        var columnMax = new float2(min.X + S(420f), max.Y);
        var typing = _typingPort || _typingAddress;
        var connection = S(250f);
        var routesMax = multiplayer ? new float2(columnMax.X, max.Y - connection - Gap) : columnMax;
        _routeRows ??= [.. _routes.Select(r => new[] { TileFiles.RouteName(r) })];
        _routeList.Draw(draw, min, routesMax, _routeRows, keys: !typing);
        if (_routeList.Opened && !typing)
            OnPrimary();
        if (multiplayer)
            DrawConnection(draw, new float2(min.X, routesMax.Y + Gap), columnMax);
        if (multiplayer && _join)
            DrawServers(draw, new float2(columnMax.X + Gap, min.Y), new float2(MathF.Min(max.X, columnMax.X + Gap + S(620f)), max.Y), typing);
    }

    /// The games heard on the local network: each its machine's name, its route's (another version's said so: it can't be joined), and
    /// its players; picking one fills in its address and port, opening it joins.
    private void DrawServers(ImDrawListPtr draw, float2 min, float2 max, bool typing)
    {
        _lan ??= new LanServers();
        var servers = _lan.Heard();
        _serverList.Picked = _server is { } was ? servers.ToList().FindIndex(s => (s.Address, s.Port) == was) : -1;
        var rows = servers.Select(s => new[] { s.Name, s.Compatible ? s.Route : $"{s.Route} (other version)", $"{s.Players}/{s.Most}" }).ToArray();
        _serverList.Draw(draw, min, max, rows, keys: !typing);
        if (_serverList.Picked >= 0 && _serverList.Picked < servers.Count)
        {
            var picked = servers[_serverList.Picked];
            if (_server != (picked.Address, picked.Port))
                (_server, _address, _port) = ((picked.Address, picked.Port), picked.Address, picked.Port.ToString(CultureInfo.InvariantCulture));
            if (_serverList.Opened && picked.Compatible)
                OnPrimary();
        }
    }

    /// Hosting or joining, the port, and (joining) the host's address.
    private void DrawConnection(ImDrawListPtr draw, float2 min, float2 max)
    {
        Frame.Panel(draw, min, max);
        var inset = S(10f);
        var x = min.X + inset;
        var right = max.X - inset;
        var y = Frame.Header(draw, new float2(x, min.Y + inset), new float2(right, max.Y), "Connection") + S(14f);
        x += S(8f);
        right -= S(8f);
        var height = S(42f);
        var half = (right - x - S(12f)) * 0.5f;
        if (Frame.Button(draw, new float2(x, y), new float2(x + half, y + height), "Host", lit: !_join))
            _join = false;
        if (Frame.Button(draw, new float2(right - half, y), new float2(right, y + height), "Join", lit: _join))
            _join = true;
        y += height + S(14f);
        var label = S(96f);
        Frame.LabelledField(draw, new float2(x, y), new float2(right, y + height), label, "Port", ref _port, ref _typingPort, 5, char.IsAsciiDigit);
        y += height + S(10f);
        if (_join)
            Frame.LabelledField(draw, new float2(x, y), new float2(right, y + height), label, "Address", ref _address, ref _typingAddress, 45,
                c => char.IsAsciiDigit(c) || c == '.');
        else
            _typingAddress = false;
    }
}
