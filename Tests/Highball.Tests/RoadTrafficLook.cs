using Highball.App;
using Highball.Screens;
using Highball.Sim;
using Highball.World;
using RailWerkz.Core.Settings;

namespace Highball.Tests;

/// The road traffic's vehicles (a route's AITraffic.xml, and Content/Meshes/Vehicles' Vehicle.xml), on a copy of a route (its folder in
/// HIGHBALL_TEST_ROUTE: never the route itself): every one it lists found, each picked as often as its share says, and how two of its
/// rigs look beside the same tractor placed parked; and the two buildings.
public sealed class RoadTrafficLook : ITest
{
    public string Name => "road-traffic";
    public TimeSpan Longest => TimeSpan.FromMinutes(4);

    public IEnumerable<Step> Run(Run run)
    {
        var copy = Environment.GetEnvironmentVariable("HIGHBALL_TEST_ROUTE");
        if (copy is null || !Directory.Exists(copy) || Path.GetFullPath(copy).StartsWith(Path.GetFullPath(RailWerkz.Core.IO.ContentPath.SourceRoot), StringComparison.OrdinalIgnoreCase))
        {
            run.Fail("HIGHBALL_TEST_ROUTE isn't a copy of a route");
            yield break;
        }

        yield return Step.Until(() => Game.Instance?.Top is MainMenuScreen, 60, "the main menu");
        var mix = AiTraffic.Load(copy);
        var lines = System.Xml.Linq.XElement.Load(Path.Combine(copy, "AITraffic.xml")).Elements("Vehicle").Count();
        run.Check(mix.Vehicles.Count >= lines, $"All {lines} vehicles listed are found ({mix.Vehicles.Count}); gaps {mix.LeastGap:0} to {mix.MostGap:0} s, {mix.Speed:0.0} m/s");
        run.Check(mix.Vehicles.SelectMany(v => v.Of).All(d => RoadVehicleDef.Find(d.Id) is not null), "Each is found again by its id, as a joined player finds it");
        var random = new Random(1);
        var picks = Enumerable.Range(0, 100000).Select(_ => mix.Pick(random)).ToList();
        var whole = mix.Vehicles.Sum(v => v.Share);
        foreach (var (of, share) in mix.Vehicles)
        {
            var got = picks.Count(of.Contains) / 1000.0;
            run.Check(Math.Abs(got - share / whole * 100.0) < 0.6, $"{of[0].Id}: {got:0.0}% of the time, {share / whole * 100.0:0.0}% wanted; {of[0].Length:0.000} m, {of[0].Mass:0} kg");
        }

        run.Check(AiTraffic.Load(Path.Combine(copy, "none")).Vehicles.Count == 5, "A route with no file has the five made kinds");
        typeof(TileFiles).GetMethod("Use", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)!.Invoke(null, [copy]);
        var s = Settings.Current;
        (s.SkyMonth, s.SkyDay, s.SkyHour) = (6, 15, 12f);
        (s.WeatherMode, s.Temperature, s.SnowCover, s.Precipitation, s.PrecipitationRate, s.WindSpeed) = ("Fixed", 22f, 0f, "None", 0f, 0f);
        s.RoadTraffic = false;
        Game.Instance!.Push(new GameScreen(GameRole.Alone, TileFiles.Route));
        yield return Step.Until(() => Game.Instance.Top is GameScreen, 10, "the game screen");
        var screen = (GameScreen)Game.Instance.Top!;
        var world = Peek.Field<RouteWorld?>(screen, "_world")!;
        var loading = Peek.Field<LoadingScreen>(screen, "_loading");
        yield return Step.Until(() => world.Ready && !loading.Holding, 200, "the route to load");
        var camera = Peek.Field<Camera>(screen, "_camera");
        var fly = Peek.Field<FlyCamera>(screen, "_fly");
        var simulation = Peek.Field<Simulation>(screen, "_simulation");
        var source = world.Terrain!.Source;
        var at = source.ToRoute(camera.X, camera.Z);
        var y = source.HeightAt(camera.X, camera.Z) + 30.0;
        // (Side by side, all facing north, up clear of the ground and trees: the two rigs traffic's, the tractors and trailer placed.)
        var still = System.Numerics.Quaternion.CreateFromAxisAngle(System.Numerics.Vector3.UnitY, MathF.PI);
        void Rig(int id, string vehicle, double x)
        {
            var def = RoadVehicleDef.Find(vehicle)!;
            (double, double, double)? trailer = def.Trailer is { } t ? (at.X + x, y, at.Z - def.Hitch + t.Hitch) : null;
            simulation.Traffic.Shown.Add(new RoadVehiclePose(id, vehicle, (at.X + x, y, at.Z), still, trailer is { } to ? (to, still) : null));
        }

        Rig(1, "rw_prop_semi+rw_prop_box_trailer_road", -8.0);
        Rig(2, "rw_prop_semi_blue+rw_prop_flatbed_coils_road", -4.0);
        Rig(3, "Made/Sedan/Red", 8.0);
        Rig(4, "rw_prop_rolloff_truck_green", -12.0);
        Rig(5, "rw_prop_rolloff_truck_yellow_scrap", -16.0);
        Rig(6, "rw_prop_rolloff_truck", -20.0);
        world.Track.Begin();
        world.Track.PlaceObject(new RouteObject { Kind = ObjectKind.Structure, Model = "rw_prop_semi", X = at.X, Z = at.Z, Y = y, Heading = 0.0 });
        world.Track.PlaceObject(new RouteObject { Kind = ObjectKind.Structure, Model = "rw_prop_propane_tank", X = at.X + 4.0, Z = at.Z, Y = y + 0.6, Heading = 0.0 });
        world.Track.PlaceObject(new RouteObject { Kind = ObjectKind.Structure, Model = "rw_steelcenter_open", X = at.X + 150.0, Z = at.Z, Y = y, Heading = 180.0 });
        world.Track.PlaceObject(new RouteObject { Kind = ObjectKind.Structure, Model = "rw_carshop_open", X = at.X - 100.0, Z = at.Z, Y = y, Heading = 180.0 });
        world.Track.End();
        world.Edited();
        foreach (var (name, x, up, z) in new[] { ("front", 4.0, 4.0, -16.0), ("side", -26.0, 6.0, -6.0), ("rear", -14.0, 6.0, 30.0), ("roll-off", -26.0, 3.5, -14.0) })
        {
            var (f, t) = (source.FromRoute((at.X + x, at.Z + z)), source.FromRoute((at.X + (name == "roll-off" ? -15.0 : -3.0), at.Z + (name == "roll-off" ? -1.0 : 3.0))));
            var (dx, dy, dz) = (t.Item1 - f.Item1, 1.5 - up, t.Item2 - f.Item2);
            (camera.X, camera.Y, camera.Z) = (f.Item1, y + up, f.Item2);
            fly.Look(MathF.Atan2((float)dx, (float)-dz), (float)Math.Atan2(dy, Math.Sqrt(dx * dx + dz * dz)), 1f, fly.Speed);
            fly.Stop();
            yield return Step.For(name == "front" ? 10.0 : 2.0);
            run.Shot(name);
        }

        // (The two buildings, their textures those the props share.)
        foreach (var (name, x, up, z, toX) in new[] { ("steel-center", 75.0, 16.0, 235.0, 150.0), ("steel-center-hall", 160.0, 4.0, 160.0, 150.0), ("car-shop", -145.0, 10.0, 75.0, -100.0) })
        {
            var (f, t) = (source.FromRoute((at.X + x, at.Z + z)), source.FromRoute((at.X + toX, at.Z + (name == "car-shop" ? 15.0 : 60.0))));
            var (dx, dy, dz) = (t.Item1 - f.Item1, 4.0 - up, t.Item2 - f.Item2);
            (camera.X, camera.Y, camera.Z) = (f.Item1, y + up, f.Item2);
            fly.Look(MathF.Atan2((float)dx, (float)-dz), (float)Math.Atan2(dy, Math.Sqrt(dx * dx + dz * dz)), 1f, fly.Speed);
            fly.Stop();
            yield return Step.For(4.0);
            run.Shot(name);
        }

        run.Pass("7 shots");
    }
}
