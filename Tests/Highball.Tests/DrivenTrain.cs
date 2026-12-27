using Brutal.ImGuiApi;
using Highball.App;
using Highball.Net;
using Highball.Screens;
using Highball.Sim;
using Highball.World;

namespace Highball.Tests;

/// A train put on a copy of a route (its folder in HIGHBALL_TEST_ROUTE; never the route itself) and driven by this player, its engines
/// started, its air charged and its handbrakes off: for the tests of what's shown while driving. Ready once it's there.
public sealed class DrivenTrain
{
    public GameScreen Screen { get; private set; } = null!;
    public Simulation Simulation { get; private set; } = null!;
    public Train Train { get; private set; } = null!;
    public bool Ready { get; private set; }

    public IEnumerable<Step> Enter(Run run, params string[] cars)
    {
        var copy = Environment.GetEnvironmentVariable("HIGHBALL_TEST_ROUTE");
        if (copy is null || !Directory.Exists(copy) || Path.GetFullPath(copy).StartsWith(Path.GetFullPath(RailWerkz.Core.IO.ContentPath.SourceRoot), StringComparison.OrdinalIgnoreCase))
        {
            run.Fail("HIGHBALL_TEST_ROUTE isn't a copy of a route");
            yield break;
        }

        yield return Step.Until(() => Game.Instance?.Top is MainMenuScreen, 60, "the main menu");
        typeof(TileFiles).GetMethod("Use", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)!.Invoke(null, [copy]);
        if (!Path.GetFullPath(TileFiles.RouteFolder).Equals(Path.GetFullPath(copy), StringComparison.OrdinalIgnoreCase))
        {
            run.Fail($"The route's {TileFiles.RouteFolder}");
            yield break;
        }

        Game.Instance.Push(new GameScreen(GameRole.Alone, TileFiles.Route));
        yield return Step.Until(() => Game.Instance.Top is GameScreen, 10, "the game screen");
        var screen = (GameScreen)Game.Instance.Top!;
        var world = Peek.Field<RouteWorld?>(screen, "_world")!;
        var loading = Peek.Field<LoadingScreen>(screen, "_loading");
        yield return Step.Until(() => world.Ready && !loading.Holding, 240, "the route to load");
        Input.Front();
        var sim = Peek.Field<Simulation>(screen, "_simulation");
        var camera = Peek.Field<Camera>(screen, "_camera");
        var spot = (1027500.0, -440800.0);
        var middle = world.Terrain!.Source.FromRoute(spot);
        (camera.X, camera.Y, camera.Z) = (middle.X, 600.0, middle.Z);
        Peek.Field<FlyCamera>(screen, "_fly").Stop();
        var near = sim.Railway.Network;
        yield return Step.Until(() => near.SegmentsNear(spot, 3000.0).Any(s => s.Part.Length > 60.0), 120, "track to be read in");
        yield return Step.For(2.0);
        var put = near.SegmentsNear(spot, 3000.0).First(s => s.TrackType == "Main" && s.Part.Length > 60.0);
        CarSpec Car(string id) => new(id, 0, false, 0.0, "", "");
        var refused = sim.Apply(new PlaceCommand([.. cars.Select(Car)], put.Id, true, 50.0, "Q123"), 0);
        if (!run.Check(refused is null, $"A train put on{(refused is null ? "" : $": {refused}")}"))
            yield break;
        var train = sim.Trains[^1];
        yield return Step.For(1.0);
        if (Peek.Field<int>(screen, "_controlsFor") != train.Id)
        {
            sim.Apply(new ControlCommand(train.Id, true), 0);
            yield return Step.For(1.0);
        }

        if (!run.Check(Peek.Field<int>(screen, "_controlsFor") == train.Id, "Driving this train"))
            yield break;
        Peek.Field<GameLink>(screen, "_link").Send(new HandbrakesCommand(train.Id, HandbrakesCommand.AllCars, false));
        foreach (var action in new[] { LocoAction.StartUp, LocoAction.ChargeAir })
            Peek.Field<GameLink>(screen, "_link").Send(new LocoCommand(train.Id, LocoCommand.AllEngines, action));
        (Screen, Simulation, Train, Ready) = (screen, sim, train, true);
    }
}
