using System.Globalization;
using Brutal.ImGuiApi;
using Highball.Sim;
using RailWerkz.Core.Settings;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// Setting up a game, second step: the train. The trains saved (TrainFiles) in a list on the left, None first to start without one, and
/// Delete under it; the train picked on the right: its name, symbol, how many engines and cars, how long and heavy, and its engines one by
/// one; and on the far right the route's Extra Board, the places saved on it, to start at the one picked (the first, where the player
/// last was; none of it joining, the route not known yet). The page's button (launch: its label) goes into the game (game: the game
/// screen for the train and the place picked), the train made up in F2 to be put on the track.
public sealed class TrainScreen(string launch, string? route, Func<SavedTrain?, ExtraBoardPlace?, GameScreen> game) : MenuScreen
{
    private readonly Table _list = new(("Name", 2f), ("Saved", 1f));
    private List<SavedTrain> _trains = [];
    private readonly Table _placeList = new(("Extra Board", 1f));
    private ExtraBoard? _board;

    /// The train picked's makeup, worked out once it's picked (the row it was for).
    private (int Row, TrainCar[] Cars)? _makeup;

    public override void Enter()
    {
        base.Enter();
        _trains = TrainFiles.All();
        _list.Picked = 0;
        _board = route is null ? null : new ExtraBoard(route);
        _placeList.Picked = 0;
    }

    /// Back from a game: trains saved in it listed, the one picked kept.
    public override void Resume()
    {
        base.Resume();
        var picked = Picked?.Name;
        _trains = TrainFiles.All();
        _list.Picked = picked is null ? 0 : _trains.FindIndex(t => t.Name == picked) + 1;
        _makeup = null;
        var place = Place?.Name;
        _board = route is null ? null : new ExtraBoard(route);
        _placeList.Picked = place is null ? 0 : _board?.Places.ToList().FindIndex(p => p.Name == place) + 1 ?? 0;
    }

    /// The train picked (none: None).
    private SavedTrain? Picked => _list.Picked > 0 && _list.Picked <= _trains.Count ? _trains[_list.Picked - 1] : null;

    /// The place on the Extra Board picked (none: where the player last was).
    private ExtraBoardPlace? Place => _board is { } board && _placeList.Picked > 0 && _placeList.Picked <= board.Places.Count ? board.Places[_placeList.Picked - 1] : null;

    protected override string Title => "Train";
    protected override string BackLabel => "Route";
    protected override string Primary => launch;
    protected override void OnPrimary() => App.Game.Instance.Push(game(Picked, Place));

    protected override void DrawPage(ImDrawListPtr draw, float2 min, float2 max)
    {
        var button = S(40f);
        var listMax = new float2(min.X + (max.X - min.X) * (_board is null ? 0.55f : 0.4f), max.Y - button - Gap);
        string[][] rows = [["None", ""], .. _trains.Select(t => new[] { t.Name, t.Saved.ToString("yyyy.MM.dd  HH:mm", CultureInfo.InvariantCulture) })];
        _list.Draw(draw, min, listMax, rows);
        if (_list.Opened)
            OnPrimary();
        if (Frame.Button(draw, new float2(min.X, listMax.Y + Gap), new float2(min.X + S(260f), max.Y), "Delete Selected Train", enabled: Picked is not null)
            && Picked is { } doomed)
        {
            TrainFiles.Delete(doomed.Name);
            _trains = TrainFiles.All();
            _list.Picked = Math.Min(_list.Picked, _trains.Count);
        }

        var right = max.X;
        if (_board is { } board)
        {
            var placeMin = min.X + (max.X - min.X) * 0.7f;
            string[][] places = [[board.Last is null ? "Middle of the route" : "Last position"], .. board.Places.Select(p => new[] { p.Name })];
            _placeList.Draw(draw, new float2(placeMin, min.Y), new float2(max.X, listMax.Y), places, keys: false);
            if (_placeList.Opened)
                OnPrimary();
            right = placeMin - Gap;
        }

        DrawTrain(draw, new float2(listMax.X + Gap, min.Y), new float2(right, listMax.Y));
    }

    /// The train picked: its name, symbol, how many engines and cars, how long and heavy, and its engines one by one.
    private void DrawTrain(ImDrawListPtr draw, float2 min, float2 max)
    {
        Frame.Panel(draw, min, max);
        if (Picked is not { } train)
            return;
        if (_makeup?.Row != _list.Picked)
            _makeup = (_list.Picked, [.. train.Cars.Select(c => c.Make()).OfType<TrainCar>()]);
        var cars = _makeup.Value.Cars;
        var engines = cars.Where(c => c.Def.Kind == VehicleKind.Locomotive).ToArray();

        var x = min.X + S(18f);
        var right = max.X - S(18f);
        var y = min.Y + S(16f);
        draw.PushClipRect(min, max, true);
        Frame.Caps(draw, S(24f), new float2(x, y), Rgba.White, train.Name);
        y += S(44f);

        void Line(string name, string value)
        {
            Frame.Caps(draw, Frame.TextSize, new float2(x, y), Frame.Dim, name);
            Frame.Caps(draw, Frame.TextSize, new float2(right, y), Frame.Words, value, Align.Right);
            y += S(30f);
        }

        if (train.Symbol.Length > 0)
            Line("Symbol", train.Symbol);
        Line("Engines", engines.Length.ToString(CultureInfo.InvariantCulture));
        Line("Cars", (cars.Length - engines.Length).ToString(CultureInfo.InvariantCulture));
        Line("Length", Units.Length(cars.Sum(c => c.Def.Length)));
        Line("Weight", ConsistWindow.Mass(cars.Sum(c => c.Mass)));

        if (engines.Length > 0)
        {
            y += S(24f);
            foreach (var engine in engines)
            {
                var number = engine.RoadNumber.Length > 0 ? engine.RoadNumber : engine.Livery.Number;
                Frame.Caps(draw, Frame.TextSize, new float2(x, y), Frame.Words, $"{engine.Livery.Name} {number}");
                Frame.Caps(draw, Frame.TextSize, new float2(right, y), Frame.Dim, engine.Def.Name, Align.Right);
                y += S(30f);
            }
        }

        draw.PopClipRect();
    }
}
