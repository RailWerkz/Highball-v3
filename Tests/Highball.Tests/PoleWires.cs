using Highball.App;
using Highball.Screens;
using Highball.Sim;
using Highball.World;
using RailWerkz.Core.Settings;

namespace Highball.Tests;

/// A pole line's wires going off into the distance against the sky: single player opened on the route at noon in clear weather, the fly
/// camera put beside the nearest wired pole, at eye height, looking along its wires to the next and on, a little up; then lower, so the
/// far ones run against trees and ground too.
public sealed class PoleWires : ITest
{
    public string Name => "pole-wires";
    public TimeSpan Longest => TimeSpan.FromMinutes(6);

    public IEnumerable<Step> Run(Run run)
    {
        yield return Step.Until(() => Game.Instance?.Top is MainMenuScreen, 60, "the main menu");
        var s = Settings.Current;
        (s.SkyMonth, s.SkyDay, s.SkyHour) = (6, 15, 12f);
        (s.WeatherMode, s.Temperature, s.SnowCover, s.Precipitation, s.PrecipitationRate, s.WindSpeed) = ("Fixed", 22f, 0f, "None", 0f, 0f);

        var def = VehicleLibrary.All.First(v => v.Kind == VehicleKind.Locomotive);
        var train = new SavedConsist("Test", DateTime.Now, "TEST", [new CarSpec(def.Id, 0, false, 0.0, "", "")]);
        Game.Instance.Push(new GameScreen(GameRole.Alone, TileFiles.Route, train: train));
        yield return Step.Until(() => Game.Instance.Top is GameScreen, 10, "the game screen");
        var screen = (GameScreen)Game.Instance.Top!;
        var world = Peek.Field<RouteWorld?>(screen, "_world")!;
        var loading = Peek.Field<LoadingScreen>(screen, "_loading");
        yield return Step.Until(() => world.Ready && !loading.Holding, 240, "the route to load");
        Input.Front();
        yield return Step.For(3.0);

        var camera = Peek.Field<Camera>(screen, "_camera");
        var fly = Peek.Field<FlyCamera>(screen, "_fly");
        var origin = world.Terrain!.Source.Origin;
        // (The route has no pole line of its own: one put up for this run, in the network only, never saved, out over the route's longest
        // water by its track (WaterSpray's), the way the water runs furthest from there, so the sky's open round it.)
        var simulation = Peek.Field<Simulation>(screen, "_simulation");
        var network = simulation.Railway.Network;
        var source = world.Terrain!.Source;
        var found = WaterSpray.OverWater(run, simulation.Railway);
        if (!run.Check(found is not null, "Water to put the line over"))
            yield break;
        var wet = found!.Value;
        var (dx, dz) = Enumerable.Range(0, 32).Select(i => (Math.Sin(i * Math.PI / 16), -Math.Cos(i * Math.PI / 16)))
            .MaxBy(w => Enumerable.Range(1, 40).TakeWhile(k => WaterSpray.IsWater(wet.X + w.Item1 * k * 20.0, wet.Z + w.Item2 * k * 20.0)).Count());
        var (wx, wz) = source.FromRoute((wet.X, wet.Z));
        (camera.X, camera.Y, camera.Z) = (wx, wet.Y + 150.0, wz);
        fly.Stop();
        yield return Step.For(3.0);
        yield return Step.Until(() => world.Ready, 240, "the ground there to load");
        yield return Step.For(3.0);

        const int Poles = 25;
        const double Spacing = 45.0, Lead = 20.0;
        RouteObject? last = null, first = null;
        for (var k = 0; k < Poles; k++)
        {
            var (x, z) = (wx + dx * (Lead + k * Spacing), wz + dz * (Lead + k * Spacing));
            var y = source.TryHeightAt(x, z, out var ground) ? ground : wet.Y;
            var (rx, rz) = source.ToRoute(x, z);
            var pole = network.PlaceObject(new RouteObject { Kind = ObjectKind.Pole, Model = "pole_distribution", X = rx, Y = y, Z = rz, Heading = Math.Atan2(dx, -dz) * 180.0 / Math.PI });
            if (last is not null && network.CanWire(last, pole))
                network.Wire(last, pole);
            last = pole;
            first ??= pole;
        }

        if (!run.Check(first is not null, $"A pole line put up ({network.Objects.Count} objects)"))
            yield break;
        var start = network.Objects[first!.Id];
        run.Note($"NOTE  {Poles} poles, {Spacing} m apart, wires: {start.Wires.Length}");
        var a = (X: wx + dx * Lead, Y: Math.Max(start.Y, wet.Y - 2.0), Z: wz + dz * Lead);
        yield return Step.For(6.0);

        var yaw = MathF.Atan2((float)dx, (float)-dz);
        foreach (var (name, back, side, up, pitch) in new[] { ("sky", 12.0, 5.0, 3.0, 0.10f), ("level", 12.0, 5.0, 3.0, 0.02f), ("far", 12.0, 3.0, 5.0, 0.02f) })
        {
            (camera.X, camera.Y, camera.Z) = (a.X - dx * back + dz * side, a.Y + up, a.Z - dz * back - dx * side);
            fly.Look(yaw, pitch, 1f, fly.Speed);
            fly.Stop();
            yield return Step.For(4.0);
            run.Shot(name);
        }

        run.Pass("Pole wires shot");
    }
}
