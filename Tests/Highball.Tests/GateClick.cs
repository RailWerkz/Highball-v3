using Brutal.ImGuiApi;
using Highball.App;
using Highball.Screens;
using Highball.Sim;
using Highball.World;
using RailWerkz.Core.Settings;

namespace Highball.Tests;

/// A gate in the game, on a copy of a route (its folder in HIGHBALL_TEST_ROUTE: never the route itself): pointed at and clicked with the
/// mouse, it swings open and shut; and a train goes through it shut.
public sealed class GateClick : ITest
{
    public string Name => "gate-click";
    public TimeSpan Longest => TimeSpan.FromMinutes(4);

    public IEnumerable<Step> Run(Run run)
    {
        yield return Step.Until(() => Game.Instance?.Top is MainMenuScreen, 60, "the main menu");
        var copy = Environment.GetEnvironmentVariable("HIGHBALL_TEST_ROUTE");
        if (copy is null || !Directory.Exists(copy) || Path.GetFullPath(copy) == Path.GetFullPath(TileFiles.Route))
        {
            run.Fail("HIGHBALL_TEST_ROUTE isn't a copy of a route");
            yield break;
        }

        var s = Settings.Current;
        (s.SkyMonth, s.SkyDay, s.SkyHour) = (6, 15, 12f);
        (s.WeatherMode, s.Temperature, s.SnowCover, s.Precipitation, s.PrecipitationRate, s.WindSpeed) = ("Fixed", 22f, 0f, "None", 0f, 0f);
        Game.Instance.Push(new GameScreen(GameRole.Alone, copy));
        yield return Step.Until(() => Game.Instance.Top is GameScreen, 10, "the game screen");
        var screen = (GameScreen)Game.Instance.Top!;
        var world = Peek.Field<RouteWorld?>(screen, "_world")!;
        var loading = Peek.Field<LoadingScreen>(screen, "_loading");
        yield return Step.Until(() => world.Ready && !loading.Holding, 200, "the route to load");
        Input.Front();
        var sim = Peek.Field<Simulation>(screen, "_simulation");
        var camera = Peek.Field<Camera>(screen, "_camera");
        var fly = Peek.Field<FlyCamera>(screen, "_fly");
        var source = world.Terrain!.Source;
        (double X, double Z) here = (1025035.0, -444457.0);
        var middle = source.FromRoute(here);
        (camera.X, camera.Y, camera.Z) = (middle.X, 400.0, middle.Z);
        fly.Stop();
        yield return Step.Until(() => world.Track.SegmentsNear(here, 3000.0).Any(t => t.Part.Length > 150.0), 60, "track to be read in");

        // (Square across a long track with none beside it.)
        var track = world.Track.SegmentsNear(here, 3000.0).Where(t => t.Part.Length > 150.0 && world.Track.SegmentsNear(t.Part.At(0.5), 9.0).Count() == 1).OrderBy(t => t.Id).FirstOrDefault();
        if (!run.Check(track is not null, "A track by itself"))
            yield break;
        var (m, d) = (track!.Part.At(0.5), track.Part.DirectionAt(0.5));
        (double X, double Z) At(double along, double off) => (m.X + d.X * along + d.Z * off, m.Z + d.Z * along - d.X * off);
        var half = GateLine.Apart(20 * 0.3048, 2, 6) * 0.5;
        world.Fences.Begin();
        // (Those of runs before.)
        foreach (var old in world.Fences.Items.Values.Where(f => Math.Abs(f.Look.Points[0].X - m.X) + Math.Abs(f.Look.Points[0].Z - m.Z) < 40.0).ToList())
            world.Fences.Remove(old);
        var fence = world.Fences.Add(new FenceLook([At(0, -12), At(0, -half), At(0, half), At(0, 12)]) { Gates = [new FenceGate(1, 1, GateKind.Track, true, false)] });
        world.Fences.End();
        void See(double along, double off, double up, double toOff, double toUp)
        {
            var (f, t) = (source.FromRoute(At(along, off)), source.FromRoute(At(0, toOff)));
            (camera.X, camera.Y, camera.Z) = (f.X, source.HeightAt(f.X, f.Z) + up, f.Z);
            var (dx, dz) = (t.X - f.X, t.Z - f.Z);
            fly.Look(MathF.Atan2((float)dx, (float)-dz), (float)Math.Atan2(source.HeightAt(t.X, t.Z) + toUp - camera.Y, Math.Sqrt(dx * dx + dz * dz)), 1f, fly.Speed);
            fly.Stop();
        }

        GateStands Now() => sim.Railway.Gates.Stands(fence.Id, 1);
        See(-9, 2, 2.6, half * 0.5, 1.4);
        yield return Step.For(1.0);
        yield return Step.Until(() => world.Ready, 120, "the ground there");
        var centre = ImGui.GetMainViewport().Size * 0.5f;
        Input.Point(centre.X, centre.Y);
        yield return Step.For(2.0);
        run.Shot("1-pointed-at");
        run.Check(world.Renderer!.Fences.Hovered == (fence.Id, 1), "Pointed at");
        Input.Click();
        yield return Step.For(1.0);
        run.Check(Now() == GateStands.Open, $"Clicked: {Now()}");
        run.Shot("2-swinging");
        yield return Step.For(4.0);
        run.Shot("3-open");
        // (Its leaf, stood along the track, clicked to shut it.)
        foreach (var way in new[] { 2.0, -2.0 })
        {
            if (Now() != GateStands.Open)
                break;
            var (f, t) = (source.FromRoute(At(way, 0)), source.FromRoute(At(way, half)));
            (camera.X, camera.Y, camera.Z) = (f.X, source.HeightAt(f.X, f.Z) + 1.3, f.Z);
            var (dx, dz) = (t.X - f.X, t.Z - f.Z);
            fly.Look(MathF.Atan2((float)dx, (float)-dz), 0f, 1f, fly.Speed);
            fly.Stop();
            yield return Step.For(0.5);
            Input.Click();
            yield return Step.For(0.5);
        }

        run.Check(Now() == GateStands.Shut, $"Its open leaf clicked: {Now()}");
        See(-12, 8, 3.0, 0, 1.2);
        yield return Step.For(5.0);
        run.Shot("4-shut");
        var why = sim.Apply(new PlaceCommand([new CarSpec(VehicleLibrary.All.First(v => v.Kind == VehicleKind.Car && v.Loads).Id, 0, false, 0.0, "", "")], track.Id, true, track.Part.Length * 0.5 - 25.0, "", Hot: true), 0);
        if (!run.Check(why is null, $"A car put on {why}"))
            yield break;
        var train = sim.Trains[^1];
        sim.Apply(new HandbrakesCommand(train.Id, HandbrakesCommand.AllCars, false), 0);
        for (var k = 0; k < 100 && Now() is GateStands.Shut or GateStands.Open; k++)
        {
            Array.Fill(train.Velocity, 5.0);
            yield return Step.For(0.1);
        }

        run.Note($"      gate {string.Join(", ", sim.Railway.Gates.On(track).Select(g => $"{g.Along:0.0}"))} m along {track.Id}, front {train.Path.Front - Train.Margin:0.0} m along {train.Path.FrontLeg.Segment.Id} ({(train.Path.FrontLeg.Forward ? "forward" : "back")}), {train.Velocity[0]:0.0} m/s");
        run.Check(Now() is GateStands.KnockedLeft or GateStands.KnockedRight && sim.Wrecks.Shown.Count == 0, $"Run into: {Now()}");
        yield return Step.For(0.3);
        run.Shot("5-run-into");
        Array.Fill(train.Velocity, 5.0);
        yield return Step.For(2.0);
        run.Shot("6-knocked");
    }
}
