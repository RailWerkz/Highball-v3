using System.Globalization;
using Brutal.ImGuiApi;
using Highball.App;
using Highball.Net;
using Highball.Sim;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// Joining another player's game: the games heard on the local network down the left (picking one fills in its address and port; clicked
/// twice, it's joined), the host's address and port, and the train to bring: one saved where it stood (TrainFiles), put back there, or a consist (ConsistFiles),
/// made up in F2 to be put on the track (None, without one); seen from the side along under them. Join goes into the game.
public sealed class JoinScreen : SetupScreen
{
    private const int LongestAddress = 45;
    private ImInputString _port = Filled(Protocol.DefaultPort.ToString(CultureInfo.InvariantCulture), 5), _address = Filled("", LongestAddress);

    private LanServers? _lan;
    private (string Address, int Port)? _server;

    /// What can be brought, the trains saved and then the consists; the one picked (its row; 0: None), and its cars, made up once it's
    /// picked.
    private List<(SavedTrain? Train, SavedConsist Consist)> _trains = [];
    private int _train;
    private (SavedConsist Of, TrainCar[] Cars)? _made;

    private (SavedTrain? Train, SavedConsist Consist)? Picked => _train > 0 && _train <= _trains.Count ? _trains[_train - 1] : null;

    private static List<(SavedTrain?, SavedConsist)> Saved() =>
        [.. TrainFiles.All(World.TileFiles.Route).Select(t => ((SavedTrain?)t, t.Consist)), .. ConsistFiles.All().Select(c => ((SavedTrain?)null, c))];
    private string Address => _address.ToString().Trim();

    protected override string Title => "Join a game";
    protected override string Primary => "Join";
    protected override bool PrimaryEnabled => PortOf(_port) is not null && Address.Length > 0;

    public override void Enter()
    {
        base.Enter();
        _trains = Saved();
    }

    /// Back from a game: trains saved in it listed, the one picked kept.
    public override void Resume()
    {
        base.Resume();
        var picked = Picked;
        (_trains, _made) = (Saved(), null);
        _train = picked is not var (train, consist) ? 0 : _trains.FindIndex(t => t.Train is null == train is null && t.Consist.Name == consist.Name) + 1;
    }

    public override void Exit()
    {
        _lan?.Dispose();
        _lan = null;
        base.Exit();
    }

    protected override void OnPrimary()
    {
        if (PrimaryEnabled)
            Game.Instance.Push(new GameScreen(GameRole.Join, address: Address, port: PortOf(_port)!.Value,
                train: Picked is (null, var consist) ? consist : null, standing: Picked?.Train));
    }

    public override void Update(float dt)
    {
        base.Update(dt);
        if (Moved() is var by and not 0)
            _train = Stepped(_train, by, 0, _trains.Count + 1);
        if (!Entered() || !PrimaryEnabled)
            return;
        Sfx.Select();
        OnPrimary();
    }

    protected override void DrawPage(ImDrawListPtr draw, float2 min, float2 max, float k)
    {
        var foot = max.Y - (StripTall + Gap) * k;
        DrawServers(draw, min, new float2(min.X + ListWide * k, foot), k);

        var from = new float2(min.X + (ListWide + Gap) * k, min.Y);
        MenuParts.Panel(draw, from, new float2(max.X, foot));
        var at = from + new float2(28f, 24f) * k;
        Section(draw, "Connection", at, k);
        Field(draw, "Address", _address, at + new float2(0f, 38f * k), at.X + 102f * k, at.X + 432f * k, 38f, k, false);
        Field(draw, "Port", _port, at + new float2(0f, 82f * k), at.X + 102f * k, at.X + 432f * k, 38f, k, true);

        var left = from.X + 540f * k;
        Section(draw, "Your train", new float2(left, at.Y), k);
        var (row, _) = Choices(draw, "##trains", new float2(left, at.Y + 38f * k), max.X - 28f * k, foot - 24f * k, k, _trains.Count + 1, _train, i => i == 0 ? "None" : _trains[i - 1].Consist.Name,
            i => i == 0 ? "" : _trains[i - 1].Train is null ? "Consist" : "Train");
        if (row >= 0)
            _train = row;

        if (Picked is var (_, seen) && !ReferenceEquals(_made?.Of, seen))
            _made = (seen, Made(seen));
        Strip(draw, $"{_train}", Picked is null ? [] : _made!.Value.Cars, new float2(min.X, max.Y - StripTall * k), max, k);
    }

    /// The games heard on the local network: each its machine's name, its route's (another version's said so: it can't be joined), and
    /// its players.
    private void DrawServers(ImDrawListPtr draw, float2 min, float2 max, float k)
    {
        _lan ??= new LanServers();
        var servers = _lan.Heard();
        var on = _server is { } was ? servers.ToList().FindIndex(s => (s.Address, s.Port) == was) : -1;
        var (clicked, twice) = Table(draw, "##servers", min, max, k, [("Server", 16f), ("Route", 300f), ("Players", 0f)], servers.Count, on, false, (list, i, a, b, picked) =>
        {
            var middle = (a.Y + b.Y) * 0.5f;
            var server = servers[i];
            Name(list, server.Name, a, a.X + 290f * k, b.Y, k, picked);
            Name(list, server.Compatible ? server.Route : "Other version", a, b.X - 90f * k, b.Y, k, picked, 299f);
            MenuParts.Figures(list, 16f, new float2(b.X - 16f * k, middle), k, picked ? OnAccent : TextDim, $"{server.Players}/{server.Most}", Align.Right);
        });
        if (clicked < 0)
            return;
        var picked = servers[clicked];
        if (_server != (picked.Address, picked.Port))
        {
            _server = (picked.Address, picked.Port);
            (_address, _port) = (Filled(picked.Address, LongestAddress), Filled(picked.Port.ToString(CultureInfo.InvariantCulture), 5));
        }

        if (twice && picked.Compatible)
            OnPrimary();
    }
}
