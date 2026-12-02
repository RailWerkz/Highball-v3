using System.Globalization;
using Brutal.ImGuiApi;
using Highball.Sim;
using RailWerkz.Core.Settings;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// Setting up a game, second step: the train. The trains saved (TrainFiles) in a list on the left, None first to start without one, and
/// Delete under it; the train picked on the right: its name, symbol, how many engines and cars, how long and heavy, and its engines one by
/// one. The page's button (launch: its label) goes into the game (game: the game screen for the train picked), the train made up in F2
/// to be put on the track.
public sealed class TrainScreen(string launch, Func<SavedTrain?, GameScreen> game) : MenuScreen
{
    private readonly Table _list = new(("Name", 2f), ("Saved", 1f));
    private List<SavedTrain> _trains = [];

    /// The train picked's makeup, worked out once it's picked (the row it was for).
    private (int Row, TrainCar[] Cars)? _makeup;

    public override void Enter()
    {
        base.Enter();
        _trains = TrainFiles.All();
        _list.Picked = 0;
    }

    /// Back from a game: trains saved in it listed, the one picked kept.
    public override void Resume()
    {
        var picked = Picked?.Name;
        _trains = TrainFiles.All();
        _list.Picked = picked is null ? 0 : _trains.FindIndex(t => t.Name == picked) + 1;
        _makeup = null;
    }

    /// The train picked (none: None).
    private SavedTrain? Picked => _list.Picked > 0 && _list.Picked <= _trains.Count ? _trains[_list.Picked - 1] : null;

    protected override string BackLabel => "Route";
    protected override string Primary => launch;
    protected override void OnPrimary() => Leave(game(Picked));

    protected override void DrawPage(ImDrawListPtr draw, float2 min, float2 max)
    {
        var button = S(40f);
        var listMax = new float2(min.X + (max.X - min.X) * 0.55f, max.Y - button - Gap);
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

        DrawTrain(draw, new float2(listMax.X + Gap, min.Y), new float2(max.X, listMax.Y));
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
        Canvas.Text(draw, Regular, S(24f), new float2(x, y), Text, train.Name);
        y += S(44f);

        void Line(string name, string value)
        {
            Canvas.Text(draw, Regular, Frame.TextSize, new float2(x, y), TextDim, name);
            Canvas.Text(draw, Regular, Frame.TextSize, new float2(right, y), Text, value, Align.Right);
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
            y += S(10f);
            draw.AddLine(new float2(x, y), new float2(right, y), Frame.PanelLine.Fade(0.5f), 1f);
            y += S(14f);
            foreach (var engine in engines)
            {
                var number = engine.RoadNumber.Length > 0 ? engine.RoadNumber : engine.Livery.Number;
                Canvas.Text(draw, Regular, Frame.TextSize, new float2(x, y), Text, $"{engine.Livery.Name} {number}");
                Canvas.Text(draw, Regular, Frame.TextSize, new float2(right, y), TextDim, engine.Def.Name, Align.Right);
                y += S(30f);
            }
        }

        draw.PopClipRect();
    }
}
