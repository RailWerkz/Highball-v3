using System.Reflection;
using Brutal.ImGuiApi;
using Highball.App;
using Highball.Screens;
using Highball.Sim;
using Highball.World;
using RailWerkz.Core.Settings;

namespace Highball.Tests;

/// An engine with an EOT, then a flag, pictured from behind by night and day, and its front; then the board's System windows, each tab.
public sealed class SystemWindowsTest : ITest
{
    public string Name => "system-windows";
    public TimeSpan Longest => TimeSpan.FromMinutes(8);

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
        var source = world.Terrain!.Source;
        var middle = source.FromRoute((1027500.0, -440800.0));
        (camera.X, camera.Y, camera.Z) = (middle.X, 600.0, middle.Z);
        Peek.Field<FlyCamera>(screen, "_fly").Stop();
        var near = sim.Railway.Network;
        yield return Step.Until(() => near.SegmentsNear((1027500.0, -440800.0), 3000.0).Any(s => s.Part.Length > 60.0), 120, "track to be read in");
        yield return Step.For(3.0);
        var put = near.SegmentsNear((1027500.0, -440800.0), 3000.0).First(s => s.TrackType == "Main" && s.Part.Length > 60.0);
        var refused = sim.Apply(new PlaceCommand([new CarSpec("es44ah", 0, false, 0.0, "", "")], put.Id, true, 50.0, "Q123"), 0);
        if (!run.Check(refused is null, $"An engine put on: {refused}"))
            yield break;
        var (train, settings) = (sim.Trains[^1], Settings.Current);
        yield return Step.For(1.0);
        var orbit = Peek.Field<object>(screen, "_chase");
        Peek.Set(screen, "_selected", ((int, int)?)(train.Id, 0));
        yield return Step.For(0.5);
        Input.Press(ImGuiKey._2);
        yield return Step.For(3.0);
        Peek.Set(orbit, "_distanceTarget", 18f);
        sim.Apply(new EndDeviceCommand(train.Id, EndDevice.Eot), 0);
        run.Check(train.HasEot, "An EOT hung");
        train.Cars[0].RoadNumber = "3250";
        var hour = settings.SkyHour;
        foreach (var (at, turns, name) in new[] { (12f, 8, "day"), (1f, 1, "night") })
        {
            settings.SkyHour = at;
            yield return Step.For(4.0);
            for (var k = 0; k < turns; k++)
            {
                SetYaw(orbit, (float)(k * Math.PI * 2.0 / turns));
                yield return Step.For(1.0);
                run.Shot($"4-{name}-{k}");
            }
        }

        SetYaw(orbit, -0.5f);
        Peek.Set(orbit, "_distanceTarget", 22f);
        yield return Step.For(2.0);
        for (var k = 0; k < 8; k++)
        {
            run.Shot($"4-flash-{k}");
            yield return Step.For(0.22);
        }

        settings.SkyHour = 12f;
        yield return Step.For(2.0);
        run.Shot("4-eot-day");
        sim.Apply(new EndDeviceCommand(train.Id, EndDevice.Flag), 0);
        yield return Step.For(1.0);
        run.Shot("4-flag-day");

        // (Some trains, a block and track and time for the windows to show; each put through the simulation, as the board puts them.)
        var network = sim.Railway.Network;
        var signal = network.Signals.Values.FirstOrDefault(s => s.Kind == SignalKind.Controlled);
        if (signal is not null)
            sim.Apply(new BlockCommand(-1, -1, true, signal.Tile, signal.Id), 0);
        var segment = train.Path.Legs[^1].Segment;
        sim.Apply(new BlockCommand(segment.Id, -1, true, segment.Tile), 0);
        sim.Apply(new TrainSheetCommand(train.Id, "Q123", new TrainSheet { KeyTrain = true, Conductor = "JONES" }), 0);
        var board = Peek.Field<DispatchBoard>(screen, "_board");
        Peek.Set(board, "_summary", true);
        Peek.Set(board, "_logs", true);
        Input.Press(ImGuiKey.F3);
        yield return Step.Until(() => board.Pages.Count > 0, 120, "the board to open");
        yield return Step.For(3.0);
        var other = network.Segments.Values.FirstOrDefault(s => s.TrackType == "Main" && s.Id != segment.Id && !sim.Trains.Any(t => t.Path.Legs.Any(l => l.Segment == s)));
        if (other is not null)
            run.Note($"      Track and time: {sim.Apply(new TrackTimeCommand(-1, train.Id, "Q123", "CP A to CP B", [other.Id], 1800.0), 0) ?? "given"}");
        yield return Step.For(1.0);
        run.Shot("5-summary");
        (float X, float Y, float W, float H) Of(string name) => ImGui.Internal.FindWindowByName(name) is var w && w.IsNull() ? default : (w.Pos.X, w.Pos.Y, w.Size.X, w.Size.Y);
        var at0 = Of("SYSTEM SUMMARY###systemsummary");
        run.Check(at0.W > 100f, $"The System Summary is shown ({at0})");
        var scale = RailWerkz.UI.Style.S(1f);
        foreach (var (x, name) in new[] { (130f, "6-authorities"), (240f, "7-blocks"), (40f, "8-trains") })
        {
            Input.Point(at0.X + x * scale, at0.Y + 57f * scale);
            yield return Step.For(0.3);
            Input.Click();
            yield return Step.For(0.6);
            run.Shot(name);
        }

        // (The board clicked, then a train right-clicked.)
        Input.Point(at0.X + 60f * scale, at0.Y - 60f * scale);
        yield return Step.For(0.3);
        Input.Click();
        yield return Step.For(0.5);
        run.Shot("9-board-clicked");
        Input.Point(at0.X + 60f * scale, at0.Y + 99f * scale);
        yield return Step.For(0.3);
        ImGui.GetIO().AddMouseButtonEvent(1, true);
        ImGui.GetIO().AddMouseButtonEvent(1, false);
        yield return Step.For(0.6);
        run.Shot("10-menu");
        Input.Point(at0.X + 60f * scale, at0.Y - 60f * scale);
        yield return Step.For(0.2);
        Input.Click();
        yield return Step.For(0.3);

        var draft = typeof(DispatchBoard).GetNestedType("SheetDraft", BindingFlags.NonPublic)!;
        Peek.Set(board, "_sheet", Activator.CreateInstance(draft, train, sim.Signals.SheetOf(train.Id), false)!);
        yield return Step.For(1.0);
        run.Shot("11-sheet");
        var sheet = Of("Train Sheet Summary###trainsheet");
        run.Check(sheet.W > 100f, $"The sheet is shown ({sheet})");
        foreach (var (x, name) in new[] { (85f, "12-os"), (165f, "13-composition"), (255f, "14-comments"), (330f, "15-crew") })
        {
            Input.Point(sheet.X + x * scale, sheet.Y + 37f * scale);
            yield return Step.For(0.3);
            Input.Click();
            yield return Step.For(0.6);
            run.Shot(name);
        }

        settings.SkyHour = hour;
        run.Pass("Pictured");
    }

    private static void SetYaw(object orbit, float yaw) => Peek.Set(orbit, "_turnTarget", yaw);
}
