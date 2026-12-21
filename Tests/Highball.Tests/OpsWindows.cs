using Brutal.ImGuiApi;
using Highball.App;
using Highball.Screens;
using Highball.Sim;
using Highball.World;

namespace Highball.Tests;

/// The schedule's windows in the game, pictured: the lineup (a scheduled train on the route running late, others due), the host's
/// schedule tab with a train's stops written, the board's LINEUP page, and Time & Weather. The schedule's put in the route's line data
/// as it's held in memory only (never saved to the route).
public sealed class OpsWindows : ITest
{
    public string Name => "ops-windows";
    public TimeSpan Longest => TimeSpan.FromMinutes(6);

    public IEnumerable<Step> Run(Run run)
    {
        yield return Step.Until(() => Game.Instance?.Top is MainMenuScreen, 60, "the main menu");
        Game.Instance.Push(new GameScreen(GameRole.Alone, TileFiles.Route));
        yield return Step.Until(() => Game.Instance.Top is GameScreen, 10, "the game screen");
        var screen = (GameScreen)Game.Instance.Top!;
        var world = Peek.Field<RouteWorld?>(screen, "_world")!;
        var loading = Peek.Field<LoadingScreen>(screen, "_loading");
        yield return Step.Until(() => world.Ready && !loading.Holding, 240, "the route to load");
        Input.Front();
        var sim = Peek.Field<Simulation>(screen, "_simulation");
        var camera = Peek.Field<Camera>(screen, "_camera");
        var middle = world.Terrain!.Source.FromRoute((1027500.0, -440800.0));
        (camera.X, camera.Y, camera.Z) = (middle.X, 600.0, middle.Z);
        Peek.Field<FlyCamera>(screen, "_fly").Stop();
        var near = sim.Railway.Network;
        yield return Step.Until(() => near.SegmentsNear((1027500.0, -440800.0), 3000.0).Any(s => s.Part.Length > 60.0), 120, "track to be read in");
        yield return Step.For(2.0);

        // (A train on the route, crewed, taken as a scheduled one that came on 8 minutes late.)
        var put = near.SegmentsNear((1027500.0, -440800.0), 3000.0).First(s => s.TrackType == "Main" && s.Part.Length > 60.0);
        var refused = sim.Apply(new PlaceCommand([new CarSpec("es44ah", 0, false, 0.0, "", ""), new CarSpec("es44ah", 0, false, 0.0, "", "")], put.Id, true, 50.0, "Q123"), 0);
        if (!run.Check(refused is null, $"A train put on{(refused is null ? "" : $": {refused}")}"))
            yield break;
        var train = sim.Trains[^1];
        sim.Apply(new ControlCommand(train.Id, false), 0);
        var lines = sim.Railway.Lines;
        var places = lines.Locations.Where(l => l.Kind != LocationKind.Beyond).ToList();
        run.Note($"      {places.Count} places on the route");
        int Place(int k) => places.Count == 0 ? 0 : places[Math.Min(k, places.Count - 1)].Id;
        var now = Scheduler.Now();
        double Hour(DateTime t) => (t - t.Date).TotalHours;
        var running = now.AddMinutes(-12);
        int[] ids = [lines.NextId++, lines.NextId++, lines.NextId++];
        foreach (var (symbol, from, to) in new[] { ("Q123", Place(0), Place(3)), ("M456", Place(2), Place(0)), ("U789", Place(1), Place(4)) })
            lines.SymbolList.Add(new ListedSymbol(lines.NextId++, symbol, "", "", "", "", "", from, "", to, ""));
        lines.Schedule.Add(new ScheduledTrain(ids[0], "Q123", Math.Round(Hour(running) * 60.0) / 60.0, RunDays.Daily, "", "", [new ScheduledUnits("es44ah", 2)], "",
            [new ScheduledBlock(40, "Covered Hopper", true, "")]));
        lines.Schedule.Add(new ScheduledTrain(ids[1], "M456", Math.Round(Hour(now.AddMinutes(45)) * 60.0) / 60.0, RunDays.Weekdays, "", "", [new ScheduledUnits("es44ah", 3)], "",
            [new ScheduledBlock(25, "Boxcar", false, ""), new ScheduledBlock(10, "Tank Car", true, "")]));
        lines.Schedule.Add(new ScheduledTrain(ids[2], "U789", Math.Round(Hour(now.AddHours(2)) * 60.0) / 60.0, RunDays.Daily, "", "", [new ScheduledUnits("es44ah", 2)], "",
            [new ScheduledBlock(60, "Coal", true, "")],
            Stops: [new ScheduledStop(Place(2), StopWork.CrewChange, 15, []), new ScheduledStop(Place(3), StopWork.AddHelpers, 5, [new ScheduledUnits("es44ah", 2)]),
                new ScheduledStop(Place(4), StopWork.CutHelpers, 5, [])]));
        var due = new DateTime(running.Year, running.Month, running.Day, running.Hour, running.Minute, 0);
        sim.Scheduler.Take(new ScheduleState([(ids[0], due.Date)], [], [new ScheduledRunning(train.Id, new ScheduleRun(ids[0], due.Date, due), due.AddMinutes(8), null)], now));
        yield return Step.For(2.0);

        var style = ImGui.GetStyle();
        float Tab(string label) => ImGui.CalcTextSize(label).X + style.FramePadding.X * 2f;
        (float X, float Y, float W, float H) Of(string name) => ImGui.Internal.FindWindowByName(name) is var w && w.IsNull() ? default : (w.Pos.X, w.Pos.Y, w.Size.X, w.Size.Y);

        // (The lineup, and the host's schedule tab with the train with stops picked.)
        var lineup = Peek.Field<LineupWindow>(screen, "_lineupWindow");
        lineup.Shown = true;
        yield return Step.For(1.5);
        var at = Of("Lineup###lineup");
        run.Check(at.W > 100f, $"The lineup is shown ({at})");
        run.Shot("1-lineup");
        Peek.Set(Peek.Field<ScheduleForm>(lineup, "_form"), "_schedulePicked", ids[2]);
        var tabsY = at.Y + ImGui.GetFontSize() + style.FramePadding.Y * 2f + RailWerkz.UI.Style.S(14f) + ImGui.GetFrameHeight() * 0.5f;
        Input.Point(at.X + RailWerkz.UI.Style.S(16f) + Tab("LINEUP") + style.ItemInnerSpacing.X + Tab("SCHEDULE") * 0.5f, tabsY);
        yield return Step.For(0.3);
        Input.Click();
        yield return Step.For(1.0);
        run.Shot("2-schedule");
        Input.Point(at.X + at.W * 0.5f, at.Y + at.H * 0.7f);
        yield return Step.For(0.2);
        Input.Wheel(-30f);
        yield return Step.For(1.0);
        run.Shot("2-schedule-stops");
        lineup.Shown = false;

        // (The board's System Summary, its LINEUP page.)
        var board = Peek.Field<DispatchBoard>(screen, "_board");
        Peek.Set(board, "_summary", true);
        Input.Press(ImGuiKey.F3);
        yield return Step.Until(() => board.Pages.Count > 0, 120, "the board to open");
        yield return Step.For(3.0);
        var summary = Of("SYSTEM SUMMARY###systemsummary");
        run.Check(summary.W > 100f, $"The System Summary is shown ({summary})");
        var scale = RailWerkz.UI.Style.S(1f);
        Input.Point(summary.X + style.WindowPadding.X + Tab("TRAINS") + Tab("AUTHORITIES") + style.ItemInnerSpacing.X * 2f + Tab("LINEUP") * 0.5f, summary.Y + 57f * scale);
        yield return Step.For(0.3);
        Input.Click();
        yield return Step.For(1.0);
        run.Shot("3-board-lineup");
        Input.Press(ImGuiKey.F3);
        yield return Step.For(2.0);

        // (Time & Weather.)
        Peek.Field<TimeWeatherWindow>(screen, "_weather").Shown = true;
        yield return Step.For(1.0);
        run.Shot("4-time-weather");
        run.Pass("Pictured");
    }
}
