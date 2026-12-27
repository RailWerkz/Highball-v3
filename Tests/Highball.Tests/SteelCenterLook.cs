using Highball.App;
using Highball.Screens;
using Highball.Sim;
using Highball.World;
using RailWerkz.Core.Settings;

namespace Highball.Tests;

/// How the steel service center looks in the game (Tools/Buildings/steel_center.py): single player opened on the route at noon in clear
/// weather, the building stood on flat ground off the track (on a copy of a route, its folder in HIGHBALL_TEST_ROUTE: never the route
/// itself), looked at outside and in; then at night, its lamps on.
public sealed class SteelCenterLook : ITest
{
    public string Name => "steel-center";
    public TimeSpan Longest => TimeSpan.FromMinutes(6);

    public IEnumerable<Step> Run(Run run)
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
        var camera = Peek.Field<Camera>(screen, "_camera");
        var fly = Peek.Field<FlyCamera>(screen, "_fly");
        var source = world.Terrain!.Source;

        // (The straight near a place on the Midwest's branch that the ground's flattest beside, away from junctions, crossings and bridges.)
        var here = (X: 1004371.5, Z: -431703.8);
        var over = source.FromRoute(here);
        (camera.X, camera.Y, camera.Z) = (over.Item1, 600.0, over.Item2);
        fly.Stop();
        for (var k = 0; k < 90 && !source.TryHeightAt(over.Item1, over.Item2, out _); k++)
        {
            (camera.X, camera.Y, camera.Z) = (over.Item1, 600.0, over.Item2);
            fly.Stop();
            yield return Step.For(1.0);
            if (k % 20 == 19)
                run.Note($"NOTE  no ground yet: camera {camera.X:0}, {camera.Y:0}, {camera.Z:0}, wanted {over.Item1:0}, {over.Item2:0}, origin {source.Origin}, ready {world.Ready}, on top {Game.Instance.Top?.GetType().Name}");
        }

        if (!source.TryHeightAt(over.Item1, over.Item2, out _))
        {
            run.Shot("no-ground");
            run.Fail("the ground wasn't read in");
            yield break;
        }

        yield return Step.For(3.0);
        yield return Step.Until(() => world.Ready, 120, "the world to load");
        // (The flattest ground for it round there, off the track.)
        double Rough(double x, double z)
        {
            var (low, high) = (double.MaxValue, double.MinValue);
            for (var a = -70.0; a <= 80.0; a += 30.0)
                for (var b = -210.0; b <= 200.0; b += 40.0)
                {
                    var w = source.FromRoute((x + a, z + b));
                    if (!source.TryHeightAt(w.Item1, w.Item2, out var h))
                        return double.MaxValue;
                    (low, high) = (Math.Min(low, h), Math.Max(high, h));
                }

            return high - low;
        }

        var spots = from a in Enumerable.Range(-12, 25) from b in Enumerable.Range(-12, 25) select (X: here.X + a * 60.0, Z: here.Z + b * 60.0);
        var at = spots.Where(p => !world.Track.SegmentsNear(p, 260.0).Any()).MinBy(p => Rough(p.X, p.Z));
        var rough = Rough(at.X, at.Z);
        if (rough > 60.0)
        {
            run.Fail("no ground for it");
            yield break;
        }

        const string Model = "rw_steelcenter_open";
        var rail = double.MinValue;
        for (var a = -70.0; a <= 80.0; a += 10.0)
            for (var b = -210.0; b <= 200.0; b += 10.0)
                if (source.FromRoute((at.X + a, at.Z + b)) is var w && source.TryHeightAt(w.Item1, w.Item2, out var h))
                    rail = Math.Max(rail, h);
        (double X, double Z) At(double x, double z) => (at.X + x, at.Z + z);
        var track = world.Track;
        track.Begin();
        track.PlaceObject(new RouteObject { Kind = ObjectKind.Structure, Model = Model, X = at.X, Z = at.Z, Y = rail, Heading = 180.0 });
        var ground = track.End()!.GroundTiles();
        world.Edited();
        world.TrackbedDue(ground);
        world.GradeDue(ground);
        yield return Step.For(15.0);
        run.Note($"NOTE  at {at.X:0}, {at.Z:0}, ground there {rough:0.0} m from flat");

        var hour = 12f;
        foreach (var (name, from, up, to, toUp) in new (string, (double X, double Z), double, (double X, double Z), double)[]
        {
            ("front", (-75.0, 235.0), 16.0, (0.0, 130.0), 4.0),
            ("annex-corner", (72.0, -215.0), 14.0, (44.0, -172.0), 5.0),
            ("rail-end", (2.0, 206.0), 5.0, (16.0, 175.0), 5.0),
            ("door-outside", (22.5, 180.5), 2.8, (21.5, 175.0), 2.3),
            ("door-inside", (20.0, 169.0), 2.8, (21.5, 175.0), 2.3),
            ("hall", (10.0, 160.0), 4.0, (0.0, 60.0), 4.0),
            ("machines", (-5.0, -20.0), 4.0, (-22.0, -45.0), 2.0),
            ("coils", (2.0, -20.0), 3.2, (12.0, -45.0), 2.0),
            ("annex", (41.0, -66.0), 3.4, (41.0, -170.0), 3.0),
            ("truck-door", (-22.0, -160.0), 3.4, (-32.0, -160.0), 3.6),
            ("night-front", (-75.0, 235.0), 16.0, (0.0, 130.0), 4.0),
            ("night-hall", (10.0, 160.0), 4.0, (0.0, 60.0), 4.0),
            ("night-annex", (85.0, -40.0), 10.0, (45.0, -110.0), 4.0),
            ("night-outside-wall", (45.0, 185.0), 3.0, (33.0, 130.0), 4.0),
        })
        {
            if (hour < 13f && name.StartsWith("night", StringComparison.Ordinal))
            {
                s.SkyHour = hour = 23f;
                yield return Step.For(4.0);
            }

            var (f, t) = (source.FromRoute(At(from.X, from.Z)), source.FromRoute(At(to.X, to.Z)));
            var (dx, dy, dz) = (t.Item1 - f.Item1, toUp - up, t.Item2 - f.Item2);
            (camera.X, camera.Y, camera.Z) = (f.Item1, rail + up, f.Item2);
            fly.Look(MathF.Atan2((float)dx, (float)-dz), (float)Math.Atan2(dy, Math.Sqrt(dx * dx + dz * dz)), 1f, fly.Speed);
            fly.Stop();
            yield return Step.For(1.0);
            yield return Step.Until(() => world.Ready, 120, $"the world round the {name} to load");
            yield return Step.For(3.0);
            run.Shot(name);
        }

        run.Pass("14 shots");
    }
}
