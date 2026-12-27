using Highball.App;
using Highball.Screens;
using Highball.Sim;
using Highball.World;
using RailWerkz.Core.Settings;

namespace Highball.Tests;

/// The sun in the enterable buildings (IndoorRooms, shadows.glsl's sunReachesIn): the car shop, the steel center and the boxcar warehouse
/// stood side by side at Plymouth Diamond, only in what's drawn (the route's neither changed nor written), looked at with the sun low, each
/// view with the buildings' rooms known and with them forgotten; and what the GPU takes both ways. Doors open, then shut.
public sealed class IndoorSun(bool shut) : ITest
{
    public string Name => shut ? "indoor-sun-shut" : "indoor-sun";
    public TimeSpan Longest => TimeSpan.FromMinutes(5);

    private static readonly ExtraBoardPlace Plymouth = new("Plymouth Diamond", 1024827.189, 483.979, 444090.095, 35.258f, -37.815f);
    private const System.Reflection.BindingFlags Any = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;

    public IEnumerable<Step> Run(Run run)
    {
        var s = Settings.Current;
        var was = (s.SkyMonth, s.SkyDay, s.SkyHour, s.WeatherMode, s.Temperature, s.SnowCover, s.Precipitation, s.PrecipitationRate, s.WindSpeed, s.GrassDensity, s.TreeDensity);
        try
        {
            foreach (var step in Look(run))
                yield return step;
        }
        finally
        {
            (s.SkyMonth, s.SkyDay, s.SkyHour, s.WeatherMode, s.Temperature, s.SnowCover, s.Precipitation, s.PrecipitationRate, s.WindSpeed, s.GrassDensity, s.TreeDensity) = was;
        }
    }

    private IEnumerable<Step> Look(Run run)
    {
        var s = Settings.Current;
        (s.SkyMonth, s.SkyDay, s.SkyHour) = (6, 15, 7f);
        (s.WeatherMode, s.Temperature, s.SnowCover, s.Precipitation, s.PrecipitationRate, s.WindSpeed) = ("Fixed", 22f, 0f, "None", 0f, 0f);
        yield return Step.Until(() => Game.Instance?.Top is MainMenuScreen, 60, "the main menu");
        Game.Instance.Push(new GameScreen(GameRole.Alone, TileFiles.Route, start: Plymouth));
        yield return Step.Until(() => Game.Instance.Top is GameScreen, 10, "the game screen");
        var screen = (GameScreen)Game.Instance.Top!;
        var world = Peek.Field<RouteWorld?>(screen, "_world")!;
        var loading = Peek.Field<LoadingScreen>(screen, "_loading");
        yield return Step.Until(() => world.Ready && !loading.Holding, 150, "the route to load");
        var camera = Peek.Field<Camera>(screen, "_camera");
        var fly = Peek.Field<FlyCamera>(screen, "_fly");
        var (source, renderer) = (world.Terrain!.Source, world.Renderer!);

        // (The three, over the highest ground under them, turned ways of their own.)
        var kind = shut ? "closed" : "open";
        var (cx, cz) = (Plymouth.East + 300.0, -Plymouth.North + 300.0);
        (string Model, double X, double Z, double Heading)[] stood = [($"rw_steelcenter_{kind}", cx, cz, 20.0), ($"rw_warehouse_{kind}", cx + 170.0, cz, 200.0), ($"rw_carshop_{kind}", cx - 110.0, cz, 65.0)];
        var top = double.MinValue;
        for (var a = -240.0; a <= 240.0; a += 20.0)
            for (var b = -200.0; b <= 200.0; b += 20.0)
                if (source.FromRoute((cx + a, cz + b)) is var w && source.TryHeightAt(w.Item1, w.Item2, out var h))
                    top = Math.Max(top, h);
        var placed = stood.Select((o, k) => new RouteObject { Id = 900001 + k, Kind = ObjectKind.Structure, Model = o.Model, X = o.X, Z = o.Z, Y = top, Heading = o.Heading, Tile = Tiles.Under(o.X, o.Z) }).ToList();
        renderer.Buildings.Set(placed, placed.Select(o => o.Tile).ToHashSet());
        var rooms = typeof(BuildingMeshes).GetField("_rooms", Any)!.GetValue(renderer.Buildings)!;
        var known = (System.Collections.Concurrent.ConcurrentDictionary<string, List<IndoorRooms.Room>>)rooms;
        yield return Step.Until(() => stood.All(o => known.ContainsKey(o.Model)), 60, "the buildings to be read");
        var kept = known.ToArray();
        run.Check(kept.Where(k => stood.Any(o => o.Model == k.Key)).Sum(k => k.Value.Count) == 8, "eight rooms in the three: " + string.Join(", ", kept.Select(k => $"{k.Key} {k.Value.Count}")));
        yield return Step.For(5.0);

        // (The sun a few degrees up in the morning, and as low the other way in the evening.)
        IEnumerable<Step> SunAt(float from, float step, float up)
        {
            for (var hour = from; ; hour += step)
            {
                s.SkyHour = hour;
                yield return Step.For(0.08);
                if ((step > 0f && from < 12f ? renderer.Sun.Y >= up : renderer.Sun.Y <= up) || MathF.Abs(hour - from) > 5f)
                    break;
            }

            run.Note($"NOTE  sun at {s.SkyHour:0.00}: {MathF.Asin(renderer.Sun.Y) * 180f / MathF.PI:0.0} degrees up, east {renderer.Sun.X:0.00}, south {renderer.Sun.Z:0.00}");
            yield return Step.For(1.5);
        }

        void Aim(int o, (double X, double Y, double Z) from, (double X, double Y, double Z) to)
        {
            var way = TrackNetwork.WayOf(stood[o].Heading);
            (double, double) At(double x, double z) => source.FromRoute((stood[o].X + way.Z * x + way.X * z, stood[o].Z - way.X * x + way.Z * z));
            var ((fx, fz), (tx, tz)) = (At(from.X, from.Z), At(to.X, to.Z));
            (camera.X, camera.Y, camera.Z) = (fx, top + from.Y, fz);
            fly.Look(MathF.Atan2((float)(tx - fx), (float)(fz - tz)), (float)Math.Atan2(to.Y - from.Y, Math.Sqrt((tx - fx) * (tx - fx) + (tz - fz) * (tz - fz))), 1f, fly.Speed);
            fly.Stop();
        }

        void Know(bool on)
        {
            foreach (var (name, its) in kept)
                known[name] = on ? its : [];
        }

        (string Name, int Of, (double, double, double) From, (double, double, double) To)[] views =
        [
            ("steel-hall", 0, (10.0, 4.5, 160.0), (0.0, 6.5, 60.0)), ("steel-annex", 0, (41.0, 4.0, -66.0), (41.0, 4.5, -170.0)),
            ("warehouse", 1, (5.0, 5.0, -56.0), (-12.0, 7.5, 40.0)), ("warehouse-docks", 1, (20.0, 4.0, 5.0), (36.8, 4.0, 14.0)),
            ("car-shop", 2, (3.0, 3.5, 16.0), (-4.0, 5.5, -10.0)), ("outside", 1, (75.0, 9.0, 95.0), (10.0, 5.0, 20.0)),
        ];
        foreach (var (time, from, step) in new[] { ("morning", 5f, 0.05f), ("evening", 18.5f, 0.05f) })
        {
            foreach (var wait in SunAt(from, step, 0.07f))
                yield return wait;
            foreach (var (name, of, a, b) in views)
            {
                Aim(of, a, b);
                yield return Step.For(2.0);
                foreach (var on in new[] { false, true })
                {
                    Know(on);
                    yield return Step.For(0.6);
                    run.Shot($"{name}-{time}-{(on ? "after" : "before")}");
                }
            }
        }

        // What it costs: each way in turn, over and over.
        foreach (var (name, of, a, b) in new[] { views[0], views[2], views[5] })
        {
            Aim(of, a, b);
            yield return Step.For(1.5);
            var took = new[] { new List<float>(), new List<float>() };
            var each = new[] { new Dictionary<string, List<float>>(), new Dictionary<string, List<float>>() };
            for (var k = 0; k < 6; k++)
            {
                Know(k % 2 == 1);
                yield return Step.For(1.0);
                for (var f = 0; f < 60; f++)
                {
                    took[k % 2].Add(Game.Instance.GpuPasses.Sum(p => p.Milliseconds));
                    foreach (var (pass, ms) in Game.Instance.GpuPasses)
                        (each[k % 2].TryGetValue(pass, out var list) ? list : each[k % 2][pass] = []).Add(ms);
                    yield return Step.Next;
                }
            }

            float Middle(List<float> v) => v.Order().ElementAt(v.Count / 2);
            run.Note($"NOTE  {name}: GPU {Middle(took[0]):0.000} ms without the rooms, {Middle(took[1]):0.000} ms with; most moved: {string.Join(", ", each[0].Keys.Where(each[1].ContainsKey).Select(p => (Pass: p, By: Middle(each[1][p]) - Middle(each[0][p]))).OrderByDescending(p => MathF.Abs(p.By)).Take(4).Select(p => $"{p.Pass} {p.By:+0.000;-0.000}"))}");
        }

        run.Pass("Done");
    }
}
