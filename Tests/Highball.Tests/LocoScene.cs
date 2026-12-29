using Highball.App;
using Highball.Screens;
using Highball.Sim;
using Highball.World;

namespace Highball.Tests;

/// What several tests start from: single player as the menus go there, a locomotive put on the nearest track to where the route opens
/// (with the Consist Creator's placing, the track clicked) and selected by a click on it. Enter's steps leave it ready, or fail the run.
public sealed class LocoScene
{
    /// How high over the track the camera looks straight down to place the engine (metres), and how far from where the route opens
    /// track's looked for (metres).
    private const double Above = 40.0, Search = 3000.0;

    public GameScreen Screen { get; private set; } = null!;
    public Simulation Simulation { get; private set; } = null!;
    public RouteWorld World { get; private set; } = null!;
    public bool Ready { get; private set; }

    /// The train the engine was put on as.
    public Train Train { get; private set; } = null!;

    /// before: done once the main menu's up, before the game's gone into (settings changed for the test, say). farEnd: the engine put
    /// at the other end of the route instead, on track in the tile with track furthest from where it opens (the camera flown there and
    /// the ground let load round it first). place: where on the track to put it instead (the railway, where the route opened: a place
    /// on the track, route metres, or none). start: where the route opens (where the player was last, unless given).
    public IEnumerable<Step> Enter(Run run, Action? before = null, bool farEnd = false, string? loco = null,
        Func<Railway, (double X, double Z), (double X, double Y, double Z)?>? place = null, int livery = 0, ExtraBoardPlace? start = null)
    {
        yield return Step.Until(() => Game.Instance?.Top is MainMenuScreen, 60, "the main menu");
        run.Pass("Main menu up");
        before?.Invoke();

        var def = loco is not null ? VehicleLibrary.Find(loco) : VehicleLibrary.All.FirstOrDefault(v => v.Kind == VehicleKind.Locomotive);
        if (!run.Check(def is not null, $"A locomotive to place ({def?.Id ?? loco})"))
            yield break;
        var train = new SavedConsist("Test", DateTime.Now, "TEST", [new CarSpec(def!.Id, livery, false, 0.0, "", "")]);
        // (As Singleplayer, the route and the train picked, goes in: TrainScreen pushing the game.)
        Game.Instance.Push(new GameScreen(GameRole.Alone, TileFiles.Route, train: train, start: start));
        yield return Step.Until(() => Game.Instance.Top is GameScreen, 10, "the game screen");
        var screen = Screen = (GameScreen)Game.Instance.Top!;
        var world = Peek.Field<RouteWorld?>(screen, "_world");
        var simulation = Peek.Field<Simulation?>(screen, "_simulation");
        if (!run.Check(world is not null && simulation is not null, $"Single player opened on {TileFiles.Route}"))
            yield break;
        (World, Simulation) = (world!, simulation!);
        var loading = Peek.Field<LoadingScreen>(screen, "_loading");
        yield return Step.Until(() => world!.Ready && !loading.Holding, 240, "the route to load");
        run.Pass("Route loaded");
        Input.Front();
        yield return Step.For(2.0);
        run.Shot("1-loaded");

        // Track near where the route opened: the nearest piece long enough for the engine, its middle looked straight down on.
        var camera = Peek.Field<Camera>(screen, "_camera");
        var source = world!.Terrain!.Source;
        var opened = source.ToRoute(camera.X, camera.Z);
        var railway = simulation!.Railway;
        if (farEnd)
        {
            // (Every tile with a track file, as the network found them when it opened; the furthest from here flown to, high over it.)
            var files = Peek.Field<Dictionary<Tile, string>>(railway.Network, "_files");
            var here = Tiles.Under(opened);
            if (!run.Check(files.Count > 0, $"Tiles with track ({files.Count})"))
                yield break;
            var far = files.Keys.MaxBy(t => (double)(t.I - here.I) * (t.I - here.I) + (double)(t.J - here.J) * (t.J - here.J));
            var regions = Peek.Field<Dictionary<Tile, string>>(railway.Network, "_tileRegions");
            opened = ((far.I + 0.5) * Tiles.Size, -(far.J + 0.5) * Tiles.Size);
            var (fx, fz) = source.FromRoute(opened);
            (camera.X, camera.Z) = (fx, fz);
            camera.Y = (source.TryHeightAt(fx, fz, out var ground) ? ground : camera.Y - 300.0) + 300.0;
            run.Note($"NOTE  Far end: tile ({far.I}, {far.J}){(regions.TryGetValue(far, out var region) ? $" in {region}" : "")}, {Math.Sqrt((double)(far.I - here.I) * (far.I - here.I) + (double)(far.J - here.J) * (far.J - here.J)) * Tiles.Size / 1000.0:0} km from where the route opens");
            yield return Step.For(2.0);
            yield return Step.Until(() => world.Ready && railway.Network.SegmentsNear(opened, Tiles.Size).Count > 0, 240, "the far end's ground and track to load");
            if (source.TryHeightAt(fx, fz, out ground))
                camera.Y = ground + 300.0;
            yield return Step.For(2.0);
            run.Shot("1b-far-end");
        }

        var middle = place is not null ? place(railway, opened) : railway.Network.SegmentsNear(opened, Search)
            .Where(s => s.Part.Length > def.Length + 10.0)
            .Select(s => railway.Place(new Leg(s, true), s.Part.Length * 0.5).At)
            .OrderBy(p => (p.X - opened.X) * (p.X - opened.X) + (p.Z - opened.Z) * (p.Z - opened.Z))
            .Cast<(double X, double Y, double Z)?>()
            .FirstOrDefault();
        if (!run.Check(middle is not null, "Track near where the route opens"))
            yield break;
        var (wx, wz) = source.FromRoute((middle!.Value.X, middle.Value.Z));
        var fly = Peek.Field<FlyCamera>(screen, "_fly");
        fly.Look(camera.Yaw, -1.55f, 1f, fly.Speed);
        (camera.X, camera.Y, camera.Z) = (wx, middle.Value.Y + Above, wz);
        run.Note($"NOTE  Track at route ({middle.Value.X:0}, {middle.Value.Z:0}), {Math.Sqrt((middle.Value.X - opened.X) * (middle.Value.X - opened.X) + (middle.Value.Z - opened.Z) * (middle.Value.Z - opened.Z)):0} m from where it opened");
        yield return Step.For(1.0);
        yield return Step.Until(() => world.Ready, 120, "the ground round the track to load");
        yield return Step.For(1.0);

        // Placed: the Consist Creator's placing on (its Place button's doing), the track clicked under the middle of the screen.
        var consist = Peek.Field<ConsistWindow>(screen, "_consist");
        consist.Placing = true;
        Input.PointAtMiddle();
        yield return Step.For(1.0);
        run.Shot("2-placing");
        var before_ = simulation.Trains.Count;
        Input.Click();
        yield return Step.Until(() => simulation.Trains.Count > before_, 10, "the engine to be placed");
        if (!run.Check(simulation.Trains.Count > before_, "Locomotive placed"))
            yield break;
        Train = simulation.Trains[^1];
        yield return Step.For(1.5);

        // Selected: clicked on, under the same place.
        Input.Click();
        yield return Step.Until(() => Peek.Field<(int, int)?>(screen, "_selected") is not null, 5, "the engine to be selected");
        run.Pass("Locomotive selected");
        run.Shot("3-selected");
        Ready = true;
    }

    /// The view shown now (Free, Cab, Orbit).
    public string Shown => Peek.Field<object>(Screen, "_shown").ToString()!;
}
