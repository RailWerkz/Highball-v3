using Highball.App;
using Highball.Screens;
using Highball.Sim;
using Highball.World;
using RailWerkz.Core.Settings;

namespace Highball.Tests;

/// The route's wye (junction 137): single player opened at noon in clear weather, the wye pictured from low along its points toward
/// its frog, then the camera flown far off (its tile let go) and back, pictured again, a few times over, to see whether it builds the
/// same each time.
public sealed class WyeLook : ITest
{
    public string Name => "wye";
    public TimeSpan Longest => TimeSpan.FromMinutes(10);

    private const int Junction = 137;

    public IEnumerable<Step> Run(Run run)
    {
        yield return Step.Until(() => Game.Instance?.Top is MainMenuScreen, 60, "the main menu");
        var s = Settings.Current;
        (s.SkyMonth, s.SkyDay, s.SkyHour) = (6, 15, 12f);
        (s.WeatherMode, s.Temperature, s.SnowCover, s.Precipitation, s.PrecipitationRate, s.WindSpeed) = ("Fixed", 22f, 0f, "None", 0f, 0f);

        Game.Instance.Push(new GameScreen(GameRole.Alone, TileFiles.Route));
        yield return Step.Until(() => Game.Instance.Top is GameScreen, 10, "the game screen");
        var screen = (GameScreen)Game.Instance.Top!;
        var world = Peek.Field<RouteWorld?>(screen, "_world")!;
        var loading = Peek.Field<LoadingScreen>(screen, "_loading");
        yield return Step.Until(() => world.Ready && !loading.Holding, 240, "the route to load");
        Input.Front();
        yield return Step.For(2.0);

        var simulation = Peek.Field<Simulation>(screen, "_simulation");
        var network = simulation.Railway.Network;
        var source = world.Terrain!.Source;
        var camera = Peek.Field<Camera>(screen, "_camera");
        var fly = Peek.Field<FlyCamera>(screen, "_fly");

        var tile = new Tile(502, 213);
        var middle = source.FromRoute(((tile.I + 0.5) * Tiles.Size, -(tile.J - 0.5) * Tiles.Size));
        (camera.X, camera.Y, camera.Z) = (middle.X, 600.0, middle.Z);
        fly.Stop();
        yield return Step.Until(() => network.Junctions.ContainsKey(Junction), 90, $"junction {Junction} to be read in");
        var junction = network.Junctions[Junction];
        var points = network.Nodes[junction.Points[0]];
        run.Note($"NOTE  Wye {Junction}: points node {points.Id} ({points.Segments.Count} segments), legs {string.Join(",", junction.Legs)}, whole {network.Whole(junction)}");
        foreach (var end in network.TurnoutEnds(junction))
            run.Note($"NOTE    end: normal {string.Join(",", end.Normal.Select(x => x.Id))} reverse {string.Join(",", end.Reverse.Select(x => x.Id))} hand {end.Hand}");
        foreach (var id in junction.Legs.Concat(points.Segments.Select(x => x.Id)).Distinct())
            if (network.Segments.TryGetValue(id, out var sg))
                run.Note($"NOTE    seg {id}: {(sg.Part.Curve ? $"curve r{sg.Part.Radius:0} sweep {sg.Part.Sweep * 180 / Math.PI:0.00}" : "straight")} {sg.Part.Length:0.0} m {sg.From.Id}->{sg.To.Id}");

        // (Low over the approach, looking along it through the points toward the frog.)
        var approach = points.Segments.First(x => !junction.Legs.Contains(x.Id));
        var away = TrackNetwork.Leaving(approach, points);
        var at = source.FromRoute((points.X + away.X * 25.0, points.Z + away.Z * 25.0));
        var over = source.FromRoute((points.X, points.Z));
        var yaw = MathF.Atan2((float)(over.X - at.X), (float)-(over.Z - at.Z));
        var far = source.FromRoute((points.X + 9000.0, points.Z + 9000.0));
        for (var round = 1; round <= 2; round++)
        {
            var (ux, uz) = ((over.X - at.X) / 25.0, (over.Z - at.Z) / 25.0);
            foreach (var (name, x, z, up, pitch) in new[]
                     {
                         ("low", over.X - ux * 4.0, over.Z - uz * 4.0, 1.8, -0.16f), ("frog", over.X + ux * 14.0, over.Z + uz * 14.0, 2.0, -0.35f), ("frog-near", over.X + ux * 22.0, over.Z + uz * 22.0, 1.6, -0.3f),
                         ("frog-past", over.X + ux * 48.0, over.Z + uz * 48.0, 2.2, -0.3f),
                         ("above", over.X + ux * 22.0, over.Z + uz * 22.0, 22.0, -1.5f),
                     })
            {
                (camera.X, camera.Y, camera.Z) = (x, points.Y + up, z);
                fly.Look(yaw, pitch, 1f, fly.Speed);
                fly.Stop();
                yield return Step.For(3.0);
                yield return Step.Until(() => world.Ready, 120, "the track there to be built");
                yield return Step.For(2.0);
                run.Shot($"{round}-{name}");
            }

            // (Far off, so its tile's let go, then back.)
            (camera.X, camera.Y, camera.Z) = (far.X, 400.0, far.Z);
            fly.Stop();
            yield return Step.For(6.0);
            yield return Step.Until(() => world.Ready, 120, "the far track to be built");
            yield return Step.For(2.0);
        }

        // (Thrown the other way, pictured again.)
        simulation.Railway.Throw(junction, 1 - simulation.Railway.SetOf(junction));
        run.Note($"NOTE  Thrown: set {simulation.Railway.SetOf(junction)}");
        {
            var (ux, uz) = ((over.X - at.X) / 25.0, (over.Z - at.Z) / 25.0);
            foreach (var (name, x, z, up, pitch) in new[] { ("thrown-low", over.X - ux * 4.0, over.Z - uz * 4.0, 1.8, -0.16f), ("thrown-frog", over.X + ux * 14.0, over.Z + uz * 14.0, 2.0, -0.35f) })
            {
                (camera.X, camera.Y, camera.Z) = (x, points.Y + up, z);
                fly.Look(yaw, pitch, 1f, fly.Speed);
                fly.Stop();
                yield return Step.For(3.0);
                yield return Step.Until(() => world.Ready, 120, "the track there to be built");
                yield return Step.For(2.0);
                run.Shot(name);
            }
        }

        run.Pass("Wye pictured");
    }
}
