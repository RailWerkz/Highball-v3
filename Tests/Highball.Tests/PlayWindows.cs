using System.Reflection;
using Brutal.ImGuiApi;
using Brutal.ImGuiApi.Internal;
using Highball.App;
using Highball.Input;
using Highball.Options;
using Highball.Screens;
using Highball.Sim;
using Highball.World;
using RailWerkz.Core.Settings;

namespace Highball.Tests;

/// The game's windows on a copy of a route (DrivenTrain), each opened, pictured, and every kind of thing done in it done: the Consist
/// Creator, the Extra Board, Track warrants, Horn & bell, Save & Load, the Lineup and its Schedule, Time & Weather, the Map and
/// Keybinds. The Extra Board's file is one of its own in the results' folder; the save made is taken away again; the schedule's in the
/// route's line data in memory only.
public sealed class PlayWindows(string only = "") : ITest
{
    public string Name => only.Length == 0 ? "play-windows" : $"play-{only}";
    public TimeSpan Longest => TimeSpan.FromMinutes(6);

    /// A window's or its child's (each named inside the one before), as ImGui names them.
    internal static ImGuiWindowPtr Window(params string[] path)
    {
        var name = path[0];
        var window = ImGui.Internal.FindWindowByName(name);
        foreach (var child in path[1..])
        {
            if (window.IsNull())
                return window;
            name = $"{name}/{child}_{(uint)window.GetID(child):X8}";
            window = ImGui.Internal.FindWindowByName(name);
        }

        return window;
    }

    /// What's called this in a window (its ids pushed before it, if any), used as a click on it would.
    internal static bool Use(ImGuiWindowPtr window, params object[] ids)
    {
        if (window.IsNull())
            return false;
        var id = ids[0] is int n ? window.GetID(n) : window.GetID((string)ids[0]);
        foreach (var next in ids[1..])
            id = next is int i ? ImGui.Internal.GetIDWithSeed(i, id) : ImGui.Internal.GetIDWithSeed((string)next, id);
        ImGui.Internal.ActivateItemByID(id);
        return true;
    }

    private static void Type(string words)
    {
        foreach (var c in words)
            ImGui.GetIO().AddInputCharacter(c);
    }

    private static IEnumerable<Step> Wait(double seconds = 0.35) { yield return Step.For(seconds); }

    public IEnumerable<Step> Run(Run run)
    {
        var scene = new DrivenTrain();
        foreach (var step in scene.Enter(run, "es44ah", "b40-8", "gondola_greenville_52", "autorack_89_trilevel", "boxcar_50_hc", "tank_trinity_t108_long", "covered_hopper_ps_4750"))
            yield return step;
        if (!scene.Ready)
            yield break;
        var parts = new (string Name, Func<Run, DrivenTrain, IEnumerable<Step>> Do)[]
        {
            ("consist", Consist), ("left", Left), ("lineup", LineupAndSchedule), ("weather", TimeAndWeather), ("map-keys", MapAndKeys),
        };
        foreach (var (name, part) in parts)
            if (only.Length == 0 || only == name)
                foreach (var step in part(run, scene))
                    yield return step;
        run.Pass("Done");
    }

    private static IEnumerable<Step> Consist(Run run, DrivenTrain scene)
    {
        var consist = Peek.Field<ConsistWindow>(scene.Screen, "_consist");
        const string Panel = "##consist creator";
        consist.Toggle();
        yield return Step.For(1.5);
        var cars = consist.Cars;
        cars.Clear();
        run.Check(consist.Panel.Top < ImGui.GetIO().DisplaySize.Y, "The Consist Creator's up");
        yield return Step.For(0.5);
        run.Shot("consist-1-empty");
        Use(Window(Panel), "##add1");
        yield return Step.For(0.4);
        run.Check(cars.Count == 1 && cars[0].Def.Kind == VehicleKind.Locomotive, "The picked engine put on at the end");
        foreach (var group in VehicleLibrary.Groups.Skip(1).Take(5))
        {
            Use(Window(Panel, "##groups"), $"##group{group}");
            yield return Step.For(0.4);
            foreach (var _ in Enumerable.Range(0, 3))
            {
                Use(Window(Panel), "##add1");
                yield return Step.For(0.3);
            }
        }

        run.Check(cars.Count == 16, $"Fifteen cars behind it ({cars.Count})");
        // (Two clicks on a card, as a player gives them.)
        var k = MathF.Min(RailWerkz.UI.Style.S(1f), ImGui.GetIO().DisplaySize.X / 1920f);
        Input.Point(consist.Panel.Left + RailWerkz.UI.Casing.Rim(k) + 360f * k, consist.Panel.Top + RailWerkz.UI.Casing.Rim(k) + 130f * k);
        yield return Step.For(0.3);
        Input.Click();
        yield return Step.For(0.08);
        Input.Click();
        yield return Step.For(0.5);
        run.Check(cars.Count == 17, $"A card clicked twice puts it on ({cars.Count})");
        Use(Window(Panel, "##consist"), "##car3");
        yield return Step.For(0.4);
        run.Check(Peek.Field<int>(consist, "_car") == 3, "Car 4 picked in the train");
        var (was, livery) = (cars[3], cars[3].LiveryIndex);
        if (was.Def.Loads)
        {
            Use(Window(Panel), "##load1");
            yield return Step.For(0.3);
            run.Check(was.Lading >= 0.75, "Loaded");
        }

        Use(Window(Panel), "##way1");
        yield return Step.For(0.3);
        run.Check(was.Reversed, "Turned round");
        Use(Window(Panel), "##move1");
        yield return Step.For(0.3);
        run.Check(cars[4] == was, "Moved back");
        Use(Window(Panel), "##move0");
        yield return Step.For(0.3);
        run.Check(cars[3] == was, "Moved ahead");
        Use(Window(Panel), "##copy0");
        yield return Step.For(0.3);
        run.Check(cars.Count == 18 && cars[4].Def == was.Def && cars[4].Reversed, "Copied");
        Use(Window(Panel), "##copy1");
        yield return Step.For(0.3);
        run.Check(cars.Count == 17, "Removed");
        Use(Window(Panel), "##add0");
        yield return Step.For(0.3);
        run.Check(cars.Count == 18, "Put on ahead of the picked car");
        Use(Window(Panel), "##loadall");
        yield return Step.For(0.3);
        run.Check(cars.Where(c => c.Def.Loads).All(c => c.Lading > 0.0), "Every car loaded");
        run.Shot("consist-2-train");
        Use(Window(Panel), "##livery");
        yield return Step.For(0.5);
        run.Shot("consist-3-livery");
        for (var i = 0; i < 4; i++)
            if (ImGui.Internal.FindWindowByName($"##Combo_{i:00}") is var list && !list.IsNull())
                run.Note($"NOTE  List {i}: {list.Size.X} x {list.Size.Y}, content {list.ContentSize.X} x {list.ContentSize.Y}, ideal {list.ContentSizeIdeal.Y}, padding {list.WindowPadding.Y}, flags {list.Flags}");
        Input.Press(ImGuiKey.Escape);
        yield return Step.For(0.4);
        run.Check(Game.Instance.Top == scene.Screen && consist.Shown, "Escape only closes the list");
        // (With the Drive panel and the train's own window beside it.)
        Input.Press(ImGuiKey.F1);
        yield return Step.For(1.5);
        run.Shot("consist-4-dash");
        Input.Press(ImGuiKey.F1);
        yield return Step.For(1.0);
        Use(Window(Panel), "##placehot");
        yield return Step.For(1.0);
        run.Check(consist.Placing && consist.Hot, "Placing it on the track, hot");
        run.Shot("consist-5-placing");
        Input.Press(ImGuiKey.Delete);
        yield return Step.For(1.0);
        run.Check(!consist.Placing && consist.Shown, "Given up with Delete, and back");
        Use(Window(Panel), "##clearall");
        yield return Step.For(0.4);
        run.Check(cars.Count == 0, "Cleared");
        Peek.Field<TimeWeatherWindow>(scene.Screen, "_weather").Shown = true;
        yield return Step.For(1.0);
        run.Check(!consist.Shown, "Put away as Time & Weather's opened");
        Peek.Field<TimeWeatherWindow>(scene.Screen, "_weather").Shown = false;
        yield return Step.For(0.8);
    }

    private static IEnumerable<Step> Left(Run run, DrivenTrain scene)
    {
        var (screen, sim) = (scene.Screen, scene.Simulation);
        // --- The Extra Board, its file one of its own. ---
        var board = Peek.Field<ExtraBoard>(screen, "_extraBoard");
        var file = Peek.Field<string>(board, "_file");
        var kept = Peek.Field<List<ExtraBoardPlace>>(board, "_places").ToList();
        Peek.Set(board, "_file", Path.Combine(run.Folder, "extraboard.xml"));
        Peek.Field<List<ExtraBoardPlace>>(board, "_places").Clear();
        var extra = Peek.Field<ExtraBoardWindow>(screen, "_extraBoardWindow");
        extra.Shown = true;
        yield return Step.For(1.0);
        string[] Page(string id) => [id, $"{id}page"];
        foreach (var name in new[] { "Barstow yard", "Cajon summit", "Needles" })
        {
            Use(Window(Page("##extraboard")), "##extraname");
            yield return Step.For(0.3);
            Type(name);
            yield return Step.For(0.3);
            Input.Press(ImGuiKey.Enter);
            yield return Step.For(0.2);
            Use(Window(Page("##extraboard")), "##extrasave");
            yield return Step.For(0.4);
        }

        run.Check(board.Places.Count == 3 && board.Find("Cajon summit") is not null, $"Three places saved ({string.Join(", ", board.Places.Select(p => p.Name))})");
        Use(Window([.. Page("##extraboard"), "##extralist"]), "##row0");
        yield return Step.For(0.4);
        run.Check(Peek.Field<string?>(extra, "_picked") == "Barstow yard", "One picked");
        run.Shot("left-1-extraboard");
        Use(Window(Page("##extraboard")), "##extraname");
        yield return Step.For(0.3);
        Type("Barstow");
        yield return Step.For(0.3);
        Input.Press(ImGuiKey.Enter);
        yield return Step.For(0.2);
        Use(Window(Page("##extraboard")), "##extra1");
        yield return Step.For(0.4);
        run.Check(board.Find("Barstow") is not null && board.Find("Barstow yard") is null, "Renamed");
        var camera = Peek.Field<Camera>(screen, "_camera");
        var (x, height) = (camera.X, camera.Y);
        camera.Y += 300.0;
        yield return Step.For(0.3);
        Use(Window(Page("##extraboard")), "##extra0");
        yield return Step.For(1.5);
        run.Check(Math.Abs(camera.Y - height) < 30.0, $"Travelled back to it ({camera.Y:0} m, was {height:0})");
        Use(Window(Page("##extraboard")), "##extra2");
        yield return Step.For(0.4);
        run.Check(board.Places.Count == 2, "Deleted");
        Peek.Set(board, "_file", file);
        var places = Peek.Field<List<ExtraBoardPlace>>(board, "_places");
        places.Clear();
        places.AddRange(kept);

        // --- Horn & bell, in its place. ---
        var horns = Peek.Field<HornsWindow>(screen, "_hornsWindow");
        horns.Shown = true;
        yield return Step.For(1.2);
        run.Check(!extra.Shown, "The Extra Board put away as Horn & bell's opened");
        var lead = scene.Train.Cars[scene.Train.LeadUnit];
        var horn = lead.Horn;
        Use(Window([.. Page("##horns"), "##hornlist"]), "##row2");
        yield return Step.For(0.5);
        run.Check(lead.Horn != horn && lead.Horn.Length > 0, $"A horn picked ({lead.Horn})");
        run.Shot("left-2-horn");
        var second = lead.Horn;
        Input.Press(ImGuiKey.DownArrow);
        yield return Step.For(0.4);
        run.Check(lead.Horn != second, $"Stepped on by the arrow ({lead.Horn})");
        Use(Window(Page("##horns")), "##hornsearch");
        yield return Step.For(0.3);
        Type("k5");
        yield return Step.For(0.5);
        run.Shot("left-3-horn-search");
        Input.Press(ImGuiKey.Escape);
        yield return Step.For(0.3);
        Use(Window(Page("##horns")), "##horntab1");
        yield return Step.For(0.5);
        run.Shot("left-4-bell");
        horns.Shown = false;
        yield return Step.For(0.6);

        // --- Track warrants. ---
        var held = (Dictionary<int, TrackWarrant>)sim.Railway.GetType().GetProperties().Select(p => p.GetValue(sim.Railway)).Concat(sim.GetType().GetProperties().Where(p => p.GetIndexParameters().Length == 0)
            .Select(p => p.GetValue(sim))).OfType<Interlocking>().First().Warrants;
        foreach (var (id, from, to, track, work) in new[] { (411, "Seligman", "Kingman", "1", WarrantWork.WorkBetween), (412, "Kingman", "Needles", "", default(WarrantWork)) })
            held[id] = new TrackWarrant(id, scene.Train.Id, id, id + 1, from, to, "", track, work, 0, "14:05", []);
        var warrants = Peek.Field<WarrantWindow>(screen, "_warrantWindow");
        warrants.Shown = true;
        yield return Step.For(0.6);
        run.Shot("left-5-warrants");
        warrants.Shown = false;
        foreach (var id in new[] { 411, 412 })
            held.Remove(id);
        yield return Step.For(0.5);

        // --- Save & Load. ---
        var saves = Peek.Field<SavesWindow>(screen, "_saves");
        saves.Shown = true;
        yield return Step.For(1.0);
        const string Save = "Window test";
        var route = Peek.Field<string>(screen, screen.GetType().GetFields(BindingFlags.Instance | BindingFlags.NonPublic).First(f => f.Name.Contains("<route>")).Name);
        if (!run.Check(WorldSaves.All(route).All(s => s.Name != Save), "No save of the test's name there"))
            yield break;
        Use(Window(Page("##saves")), "##savename");
        yield return Step.For(0.3);
        Type(Save);
        yield return Step.For(0.3);
        Input.Press(ImGuiKey.Enter);
        yield return Step.For(0.2);
        Use(Window(Page("##saves")), "##savewrite");
        yield return Step.For(4.0);
        run.Check(WorldSaves.All(route).Any(s => s.Name == Save), "Saved");
        run.Shot("left-6-saves");
        Peek.Set(saves, "_picked", Save);
        yield return Step.For(0.2);
        Use(Window(Page("##saves")), "##save0");
        yield return Step.For(3.0);
        run.Shot("left-7-loaded");
        run.Check(sim.Trains.Any(t => t.Symbol == scene.Train.Symbol), "Loaded: the train's there");
        Peek.Set(saves, "_picked", Save);
        yield return Step.For(0.2);
        Use(Window(Page("##saves")), "##save1");
        yield return Step.For(1.0);
        run.Check(WorldSaves.All(route).All(s => s.Name != Save), "Deleted");
        saves.Shown = false;
        yield return Step.For(0.8);
    }

    private static IEnumerable<Step> LineupAndSchedule(Run run, DrivenTrain scene)
    {
        var (screen, sim) = (scene.Screen, scene.Simulation);
        var lines = sim.Railway.Lines;
        // (Any left on the copy by a run that failed.)
        lines.Schedule.RemoveAll(t => t.Symbol is "Q123" or "M456" or "U789" or "");
        lines.SymbolList.RemoveAll(s => s.Symbol is "Q123" or "M456" or "U789");
        var places = lines.Locations.Where(l => l.Kind != LocationKind.Beyond).ToList();
        int Place(int i) => places.Count == 0 ? 0 : places[Math.Min(i, places.Count - 1)].Id;
        var now = Scheduler.Now();
        double Hour(DateTime t) => Math.Round((t - t.Date).TotalHours * 60.0) / 60.0;
        int[] ids = [lines.NextId++, lines.NextId++, lines.NextId++];
        foreach (var (symbol, from, to) in new[] { ("Q123", Place(0), Place(3)), ("M456", Place(2), Place(0)), ("U789", Place(1), Place(4)) })
            lines.SymbolList.Add(new ListedSymbol(lines.NextId++, symbol, "BNSF", "", "", "", "", from, "", to, ""));
        var running = now.AddMinutes(-12);
        lines.Schedule.Add(new ScheduledTrain(ids[0], "Q123", Hour(running), RunDays.Daily, "", "", [new ScheduledUnits("es44ah", 2)], "", [new ScheduledBlock(40, "Covered Hopper", true, "LAX")]));
        lines.Schedule.Add(new ScheduledTrain(ids[1], "M456", Hour(now.AddMinutes(45)), RunDays.Dates, "2026-12-24 2026-12-26", "", [new ScheduledUnits("es44ah", 3)], "",
            [new ScheduledBlock(25, "Boxcar", false, "BAR"), new ScheduledBlock(10, "Tank Car", true, "")]));
        lines.Schedule.Add(new ScheduledTrain(ids[2], "U789", Hour(now.AddHours(2)), RunDays.Daily, "", "", [new ScheduledUnits("es44ah", 1)], "", [],
            Stops: [new ScheduledStop(Place(2), StopWork.CrewChange, 15, []), new ScheduledStop(Place(3), StopWork.AddHelpers, 5, [new ScheduledUnits("es44ah", 2)])],
            Made: new ScheduledMade(ScheduledType.UnitCoal, [], true, true, "", true, false)));
        sim.Apply(new Highball.Sim.ControlCommand(scene.Train.Id, false), 0);
        var due = new DateTime(running.Year, running.Month, running.Day, running.Hour, running.Minute, 0);
        sim.Scheduler.Take(new ScheduleState([(ids[0], due.Date)], [], [new ScheduledRunning(scene.Train.Id, new ScheduleRun(ids[0], due.Date, due), due.AddMinutes(8), null)], now));
        var lineup = Peek.Field<LineupWindow>(screen, "_lineupWindow");
        lineup.Shown = true;
        yield return Step.For(1.5);
        run.Shot("lineup-1");
        var form = Peek.Field<ScheduleForm>(lineup, "_form");
        // (Its changes kept in memory: the form drawn by the window saves to the route's copy.)
        Use(Window("Lineup###lineup"), "##lineuptab1");
        yield return Step.For(0.5);
        Peek.Set(form, "_schedulePicked", ids[2]);
        yield return Step.For(0.6);
        run.Shot("lineup-2-schedule-made");
        ImGuiWindowPtr Form() => Window("Lineup###lineup", "##scheduleform");
        ScheduledTrain Now(int id) => sim.Railway.Lines.Schedule.First(t => t.Id == id);
        Use(Form(), ids[2], "##scheddays1");
        yield return Step.For(0.4);
        run.Check(Now(ids[2]).Days == RunDays.Weekdays, "Weekdays");
        Use(Form(), ids[2], "##schedmid1");
        yield return Step.For(0.4);
        run.Check(Now(ids[2]).Made!.MidDp, "Mid DP");
        var stops = Now(ids[2]).Stopping.Length;
        Use(Form(), ids[2], "##schedstopadd");
        yield return Step.For(0.4);
        run.Check(Now(ids[2]).Stopping.Length == stops + 1, "A stop added");
        Use(Form(), ids[2], stops, "##schedstopdel");
        yield return Step.For(0.4);
        run.Check(Now(ids[2]).Stopping.Length == stops, "and taken off");
        Use(Form(), ids[2], $"##schedroad{MakeUp.Roads[0]}");
        yield return Step.For(0.4);
        run.Check(Now(ids[2]).Made!.Off.Contains(MakeUp.Roads[0]), "A railroad unticked");
        Use(Form(), ids[2], "##schedloaded0");
        yield return Step.For(0.4);
        run.Check(!Now(ids[2]).Made!.Loaded, "Empty");
        Use(Form(), ids[2], "##schedcarsopen0");
        yield return Step.For(0.6);
        run.Shot("lineup-3-car-types");
        Input.Press(ImGuiKey.Escape);
        yield return Step.For(0.4);
        Peek.Set(form, "_schedulePicked", ids[1]);
        yield return Step.For(0.6);
        run.Shot("lineup-4-schedule-blocks");
        var (scale, at) = (MathF.Min(RailWerkz.UI.Style.S(1f), ImGui.GetIO().DisplaySize.X / 1920f), Window("Lineup###lineup").Pos);
        Input.Point(at.X + RailWerkz.UI.Casing.Rim(scale) + 1240f * scale, at.Y + RailWerkz.UI.Casing.Rim(scale) + (54f + 22f + 64f + 14f) * scale);
        yield return Step.For(0.3);
        Input.Click();
        yield return Step.For(0.5);
        run.Shot("lineup-4b-block-added");
        run.Note($"NOTE  {Now(ids[1]).Blocks.Length} blocks: {string.Join(", ", Now(ids[1]).Blocks.Select(b => b.Kind))}");
        run.Check(Now(ids[1]).Blocks.Length == 3, "A block added");
        Use(Form(), ids[1], 2, "##schedblockdel");
        yield return Step.For(0.4);
        run.Check(Now(ids[1]).Blocks.Length == 2, "and taken off");
        Use(Form(), ids[1], "##schedunitsadd");
        yield return Step.For(0.4);
        run.Check(Now(ids[1]).Units.Length == 2, "Units added");
        Use(Form(), ids[1], "##schedtype");
        yield return Step.For(0.5);
        run.Shot("lineup-5-type");
        Input.Press(ImGuiKey.Escape);
        yield return Step.For(0.4);
        Use(Form(), "##schedule0");
        yield return Step.For(0.5);
        run.Check(sim.Railway.Lines.Schedule.Count >= 4, "A new train on the schedule");
        Use(Form(), "##schedule1");
        yield return Step.For(0.5);
        run.Check(sim.Railway.Lines.Schedule.Count(t => t.Symbol.Length == 0) == 0, "and deleted");
        lineup.Shown = false;
        sim.Railway.Lines.Schedule.RemoveAll(t => ids.Contains(t.Id));
        sim.Railway.Lines.SymbolList.RemoveAll(s => s.Symbol is "Q123" or "M456" or "U789");
        sim.Railway.Lines.Save(sim.Railway.Network.RouteFolder);
        yield return Step.For(0.5);
    }

    private static IEnumerable<Step> TimeAndWeather(Run run, DrivenTrain scene)
    {
        var weather = Peek.Field<TimeWeatherWindow>(scene.Screen, "_weather");
        const string Panel = "##timeweather";
        var s = Settings.Current;
        (s.SkyMatchComputer, s.WeatherMode) = (false, "Fixed");
        weather.Shown = true;
        yield return Step.For(4.0);
        run.Shot("weather-1");
        Use(Window(Panel), "##weatherpreset1");
        yield return Step.For(1.0);
        var noon = SkyClock.Now.SkyHour;
        run.Note($"NOTE  Noon: {SkyClock.Now.SkyHour:0.00} h");
        var k = MathF.Min(RailWerkz.UI.Style.S(1f), ImGui.GetIO().DisplaySize.X / 1920f);
        (float X, float Y) At(float x, float y) => (weather.Panel.Left + x * k, weather.Panel.Top + y * k);
        IEnumerable<Step> Drag((float X, float Y) from, (float X, float Y) to)
        {
            Input.Point(from.X, from.Y);
            yield return Step.For(0.2);
            Input.Down();
            yield return Step.For(0.1);
            Input.Point(to.X, to.Y);
            yield return Step.For(0.3);
            Input.Up();
            yield return Step.For(0.5);
        }

        // (Along the day bar, to six in the evening.)
        foreach (var step in Drag(At(1201f, 42f), At(530f + 1343f * 0.75f, 42f)))
            yield return step;
        run.Check(MathF.Abs(SkyClock.Now.SkyHour - noon) > 3f, $"The day bar dragged ({SkyClock.Now.SkyHour:0.00} h)");
        run.Shot("weather-2-evening");
        var day = SkyClock.Now.SkyDay;
        Use(Window(Panel), "##weatherdayon");
        yield return Step.For(0.5);
        run.Check(SkyClock.Now.SkyDay != day, "The day stepped on");
        Use(Window(Panel), "##cloudsStorm");
        yield return Step.For(0.5);
        run.Check(s.Clouds == "Storm", "The storm sky picked");
        var from0 = s.WindDirection;
        foreach (var step in Drag(At(965f, 351f - 40f), At(965f + 60f, 351f)))
            yield return step;
        var from1 = s.WindDirection;
        run.Check(from1 == 90f, $"The wind turned to the east ({from0} to {from1})");
        Use(Window(Panel), "##weatherfalling1");
        yield return Step.For(0.5);
        run.Shot("weather-3-falling");
        Use(Window(Panel), "##weathermode1");
        yield return Step.For(1.0);
        run.Check(s.WeatherMode == "Evolving", "Evolving");
        run.Shot("weather-4-evolving");
        Input.Press(ImGuiKey.F1);
        yield return Step.For(1.5);
        run.Shot("weather-5-dash");
        Input.Press(ImGuiKey.F1);
        yield return Step.For(0.8);
        weather.Shown = false;
        yield return Step.For(0.8);
    }

    private static IEnumerable<Step> MapAndKeys(Run run, DrivenTrain scene)
    {
        var map = scene.Screen.GetType().GetFields(BindingFlags.Instance | BindingFlags.NonPublic).Select(f => f.GetValue(scene.Screen)).OfType<RouteMap>().First();
        map.Shown = true;
        yield return Step.For(3.0);
        run.Shot("map-1");
        var size = ImGui.GetIO().DisplaySize;
        Input.Point(size.X * 0.5f, size.Y * 0.5f);
        for (var i = 0; i < 6; i++)
        {
            Input.Wheel(1f);
            yield return Step.For(0.15);
        }

        yield return Step.For(1.0);
        run.Shot("map-2-closer");
        map.Shown = false;

        var keys = Peek.Field<KeybindsWindow>(scene.Screen, "_keybinds");
        keys.Shown = true;
        yield return Step.For(1.0);
        run.Shot("keys-1");
        Use(Window("Keybinds###keybinds"), "##keytab1");
        yield return Step.For(0.5);
        run.Shot("keys-2-second-tab");
        Use(Window("Keybinds###keybinds"), "##keytab0");
        yield return Step.For(0.4);
        var contexts = Peek.Field<Context[]>(keys, "_contexts");
        var bind = Bindings.All.First(b => b.Context == contexts[0]);
        var other = Bindings.All.Where(b => b.Context == contexts[0] && b.Id != bind.Id && Bindings.Keys(b.Id).Length > 0).First();
        var saved = Settings.Current.Keybinds.ToDictionary(p => p.Key, p => p.Value);
        Use(Window("Keybinds###keybinds", "##keybindslist"), bind.Id, "##1");
        yield return Step.For(0.5);
        run.Shot("keys-3-waiting");
        run.Check(keys.Capturing, "Waiting for a key");
        Input.Press(Bindings.Keys(other.Id)[0].Key);
        yield return Step.For(0.6);
        run.Check(Settings.Current.Keybinds.ContainsKey(bind.Id), $"{bind.Label} given {other.Label}'s key");
        run.Shot("keys-4-clash");
        Use(Window("Keybinds###keybinds", "##keybindslist"), bind.Id, "##reset");
        yield return Step.For(0.5);
        run.Check(!Settings.Current.Keybinds.ContainsKey(bind.Id), "Reset");
        Use(Window("Keybinds###keybinds"), "##keysearch");
        yield return Step.For(0.3);
        Type("horn");
        yield return Step.For(0.5);
        run.Shot("keys-5-search");
        Input.Press(ImGuiKey.Escape);
        yield return Step.For(0.3);
        run.Check(saved.Count == Settings.Current.Keybinds.Count, "The binds as they were");
        keys.Shown = false;
        yield return Step.For(0.5);
    }
}
