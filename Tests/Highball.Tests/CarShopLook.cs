using Highball.App;
using Highball.Screens;
using Highball.Sim;
using Highball.World;
using RailWerkz.Core.Settings;

namespace Highball.Tests;

/// How the car shop and the shop's fittings look in the game (Tools/Buildings/car_shop.py, shop_props.py): single player opened on the
/// route at noon in clear weather; the shop joined into a straight piece of track, its track 1 in it, and the fittings in a row beside it
/// (on a copy of a route, its folder in HIGHBALL_TEST_ROUTE: never the route itself), each looked at; then at night, its lamps on.
public sealed class CarShopLook : ITest
{
    /// How long a straight the shop wants (metres).
    private const double Straight = 70.0;

    private static readonly string[] Fittings = ["rw_prop_workbench", "rw_prop_toolchest", "rw_prop_wheelset", "rw_prop_car_jack", "rw_prop_bollard",
        "rw_prop_rollup_12x13_closed", "rw_prop_rollup_12x13_open"];

    public string Name => "car-shop";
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
        yield return Step.Until(() => source.TryHeightAt(over.Item1, over.Item2, out _) && world.Track.SegmentsNear(here, 2000.0).Any(g => g.Part.Length > Straight), 120, "the ground and track to be read in");
        yield return Step.For(3.0);
        yield return Step.Until(() => world.Ready, 120, "the world to load");
        var marks = world.Track.Objects.Values.Where(o => o.Kind is ObjectKind.Bridge or ObjectKind.Crossing).ToList();
        double Rough(TrackSegment g)
        {
            var way0 = TrackNetwork.Leaving(g, g.From);
            var (low, high) = (double.MaxValue, double.MinValue);
            for (var x = -18.0; x <= 18.0; x += 6.0)
                for (var z = 0.0; z <= 50.0; z += 6.0)
                {
                    var w = source.FromRoute((g.From.X + way0.X * z + way0.Z * x, g.From.Z + way0.Z * z - way0.X * x));
                    if (!source.TryHeightAt(w.Item1, w.Item2, out var h))
                        return double.MaxValue;
                    (low, high) = (Math.Min(low, h), Math.Max(high, h));
                }

            return high - low;
        }

        var found = world.Track.Segments.Values
            .Where(g => g.Part.Length > Straight && g.Part.DirectionAt(0.0) is var a && g.Part.DirectionAt(1.0) is var b && Math.Abs(a.X * b.Z - a.Z * b.X) < 1e-3 && !world.Track.IsFixed(g) && g.From.Segments.Count == 2 && g.From.Kind == NodeKind.Placed && world.Track.JunctionAt(g.From) is null)
            .Where(g => g.Part.At(0.5) is var m && (m.X - here.X) * (m.X - here.X) + (m.Z - here.Z) * (m.Z - here.Z) < 3000.0 * 3000.0 && marks.All(o => Math.Abs(o.X - g.From.X) + Math.Abs(o.Z - g.From.Z) > 120.0))
            .MinBy(Rough);
        if (found is null)
        {
            run.Fail("no straight track");
            yield break;
        }

        // (That straight taken up, the shop joined to the end left as the Buildings tool joins it, and what's left of the straight laid
        // again from the shop's other end; its other track given some to run out on.)
        var track = world.Track;
        var (near, far) = (found.From, found.To);
        var (kind, whole) = (found.TrackType, found.Part.Length);
        var rough = Rough(found);
        track.Begin();
        track.TakeUp([found]);
        if (!track.Nodes.ContainsKey(near.Id) || !TrackNetwork.TakesBuilding(near))
        {
            run.Fail($"node {near.Id} isn't an open end");
            yield break;
        }

        var tracks = world.Renderer!.Buildings.TracksOf("rw_carshop_open");
        var (at, height, heading) = track.BuildingAtEnd(near, tracks, TrackNetwork.BearingOf(TrackNetwork.EndOf(near).Out));
        var floor = height!.Value;
        var shop = track.PlaceBuilding(new RouteObject { Kind = ObjectKind.Structure, Model = "rw_carshop_open", X = at.X, Z = at.Z, Y = floor, Heading = heading }, tracks);
        var (way, rail) = (TrackNetwork.WayOf(heading), floor);
        // (The model's axes on the route: its front along the track, x across, as PlacedModels has them.)
        var across = (X: way.Z, Z: -way.X);
        (double X, double Z) At(double x, double z) => (at.X + across.X * x + way.X * z, at.Z + across.Z * x + way.Z * z);
        foreach (var end in track.TrackOf(shop).SelectMany(o => (TrackNode[])[o.From, o.To]).Distinct().Where(TrackNetwork.TakesBuilding).ToList())
        {
            var ((ex, ez), way1) = TrackNetwork.EndOf(end);
            var on = Math.Abs((ex - far.X) * way1.Z - (ez - far.Z) * way1.X) < 0.5 && track.Nodes.ContainsKey(far.Id) ? far : null;
            track.LayChain((_, _) => rail, [TrackPart.Straight((ex, ez), on is null ? (ex + way1.X * 60.0, ez + way1.Z * 60.0) : (on.X, on.Z))], end, on, kind);
        }

        // (Built again as the editor has a change built.)
        var ground = track.End()!.GroundTiles();
        world.Edited();
        world.TrackbedDue(ground);
        world.GradeDue(ground);
        yield return Step.For(20.0);
        run.Note($"NOTE  shop on track {found.Id} ({whole:0} m), heading {heading:0.00}, floor {floor:0.00}, {track.TrackOf(shop).Count} pieces of its own, joined {track.IsJoined(shop)}, ground there {rough:0.0} m from flat");
        void Place(string model, double x, double z, double y, double turn = 0.0)
        {
            var p = At(x, z);
            track.PlaceObject(new RouteObject { Kind = ObjectKind.Structure, Model = model, X = p.X, Z = p.Z, Y = y, Heading = (heading + turn + 360.0) % 360.0 });
        }

        double Ground(double x, double z) => source.FromRoute(At(x, z)) is var w && source.TryHeightAt(w.Item1, w.Item2, out var h) ? h : rail;
        var row = 24.0;
        for (var k = 0; k < Fittings.Length; k++)
            Place(Fittings[k], row, 12.0 - k * 4.5, Ground(row, 12.0 - k * 4.5), 90.0);

        var hour = 12f;
        foreach (var (name, from, up, to, toUp) in new (string, (double X, double Z), double, (double X, double Z), double)[]
        {
            ("front", (-22.0, 52.0), 9.0, (0.0, 12.0), 4.0),
            ("rails", (-9.0, 35.0), 5.2, (0.0, 22.0), 0.4),
            ("man-door", (14.0, 14.7), 2.4, (15.1, 18.1), 2.1),
            ("lights", (3.6, -2.6), 7.1, (5.2, -4.6), 8.4),
            ("truck-door", (-12.5, 26.5), 2.6, (-7.4, 18.3), 3.4),
            ("inside", (3.0, 16.0), 2.7, (-4.0, -10.0), 2.3),
            ("benches", (-8.0, -1.0), 2.4, (-16.5, 6.0), 1.6),
            ("fittings", (40.0, 14.0), 4.0, (row, -1.0), 1.4),
            ("fittings-close", (31.0, 9.0), 2.2, (row, 5.0), 1.0),
            ("night-front", (-22.0, 52.0), 9.0, (0.0, 12.0), 4.0),
            ("night-side", (52.0, 30.0), 12.0, (14.0, 0.0), 2.0),
            ("night-inside", (3.0, 16.0), 2.7, (-4.0, -10.0), 2.3),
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

        run.Pass("12 shots");
    }
}
