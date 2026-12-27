using System.Reflection;
using Highball.App;
using Highball.Screens;
using Highball.Sim;
using Highball.World;
using RailWerkz.Core.Settings;

namespace Highball.Tests;

/// Lamplight kept to its side of the enterable buildings' walls and roofs (lights.glsl, indoor.glsl): the car shop, the steel center and the
/// boxcar warehouse stood side by side at Plymouth Diamond at midnight, only in what's drawn (the route's neither changed nor written), looked
/// at from out of doors and from in their rooms with all their lamps, those indoors alone and those out of doors alone; and what the GPU takes.
public sealed class LampLeaks(bool shut, bool time = false) : ITest
{
    public string Name => time ? "lamp-leaks-time" : shut ? "lamp-leaks-shut" : "lamp-leaks";
    public TimeSpan Longest => TimeSpan.FromMinutes(4);

    private static readonly ExtraBoardPlace Plymouth = new("Plymouth Diamond", 1024827.189, 483.979, 444090.095, 35.258f, -37.815f);
    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

    public IEnumerable<Step> Run(Run run)
    {
        var s = Settings.Current;
        var was = (s.SkyMonth, s.SkyDay, s.SkyHour, s.WeatherMode, s.Temperature, s.SnowCover, s.Precipitation, s.PrecipitationRate, s.WindSpeed);
        try
        {
            foreach (var step in Look(run))
                yield return step;
        }
        finally
        {
            (s.SkyMonth, s.SkyDay, s.SkyHour, s.WeatherMode, s.Temperature, s.SnowCover, s.Precipitation, s.PrecipitationRate, s.WindSpeed) = was;
        }
    }

    private IEnumerable<Step> Look(Run run)
    {
        var s = Settings.Current;
        (s.SkyMonth, s.SkyDay, s.SkyHour) = (6, 15, 0f);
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
        var known = (System.Collections.Concurrent.ConcurrentDictionary<string, List<IndoorRooms.Room>>)typeof(BuildingMeshes).GetField("_rooms", Any)!.GetValue(renderer.Buildings)!;
        var lamps = (System.Collections.IDictionary)typeof(BuildingMeshes).GetField("_lamps", Any)!.GetValue(renderer.Buildings)!;
        yield return Step.Until(() => stood.All(o => known.ContainsKey(o.Model) && lamps.Contains(o.Model)), 60, "the buildings to be read");
        var rooms = stood.ToDictionary(o => o.Model, o => known[o.Model]);
        var all = stood.ToDictionary(o => o.Model, o => (System.Collections.IList)lamps[o.Model]!);

        // (Which lamps are on: every one, those kept in a room, or the rest, the rooms' bounced light off with their lamps.)
        void Light(string which)
        {
            foreach (var (model, its) in all)
            {
                var some = (System.Collections.IList)Activator.CreateInstance(its.GetType())!;
                foreach (var lamp in its)
                    if (which == "all" || which != "bounce" && lamp!.GetType().GetProperty("Room")!.GetValue(lamp) is not null == (which == "indoor"))
                        some.Add(lamp);
                lamps[model] = some;
                known[model] = which == "outdoor" ? [.. rooms[model].Select(r => r with { Light = null })] : rooms[model];
            }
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

        yield return Step.For(3.0);
        (string Name, int Of, (double, double, double) From, (double, double, double) To)[] views =
        [
            ("steel-roof", 0, (4.0, 48.0, 205.0), (8.0, 11.0, 155.0)), ("steel-bay-roof", 0, (82.0, 22.0, -130.0), (55.0, 4.0, -158.0)),
            ("steel-corner", 0, (-36.0, 14.0, 192.0), (-14.0, 1.0, 160.0)),
            ("dock-house", 1, (-2.0, 13.0, 84.0), (-8.0, 3.5, 66.0)), ("dock-step", 1, (4.0, 7.0, 74.0), (-1.1, 4.0, 66.0)), ("dock-shadow", 1, (-20.0, 24.0, 86.0), (-15.0, 0.0, 69.0)), ("dock-doors", 1, (-6.0, 4.5, 75.0), (-14.0, 3.0, 67.5)), ("west-docks", 1, (46.0, 5.0, 14.0), (36.8, 3.0, 4.0)),
            ("shop-doors", 2, (8.0, 12.0, 42.0), (0.0, 4.0, 18.0)),
            ("in-steel", 0, (0.0, 6.0, 120.0), (-31.0, 2.0, 146.0)), ("in-warehouse", 1, (15.0, 5.0, 20.0), (36.0, 3.0, -4.0)),
            ("in-dock-house", 1, (6.0, 4.6, 63.0), (-16.0, 2.5, 66.0)), ("in-shop", 2, (3.0, 3.5, 10.0), (-3.0, 3.0, -18.0)),
        ];
        foreach (var (name, of, a, b) in views)
        {
            if (time && name is not ("dock-house" or "west-docks" or "shop-doors" or "in-steel" or "in-warehouse" or "steel-roof"))
                continue;
            Aim(of, a, b);
            yield return Step.For(time ? 1.5 : 0.8);
            foreach (var which in time ? [] : new[] { "all", "indoor", "outdoor", "bounce" })
            {
                Light(which);
                yield return Step.For(0.8);
                run.Shot($"{name}-{which}");
            }

            Light("all");
            yield return Step.For(0.4);
            var took = new List<float>();
            var each = new Dictionary<string, List<float>>();
            for (var f = 0; f < (time ? 200 : 60); f++)
            {
                took.Add(Game.Instance.GpuPasses.Sum(p => p.Milliseconds));
                foreach (var (pass, ms) in Game.Instance.GpuPasses)
                    (each.TryGetValue(pass, out var list) ? list : each[pass] = []).Add(ms);
                yield return Step.Next;
            }

            run.Note($"NOTE  {name}: GPU {took.Order().ElementAt(took.Count / 2):0.000} ms; {string.Join(", ", each.Select(p => (p.Key, Ms: p.Value.Order().ElementAt(p.Value.Count / 2))).OrderByDescending(p => p.Ms).Take(5).Select(p => $"{p.Key} {p.Ms:0.00}"))}");
        }

        run.Pass("Done");
    }
}
