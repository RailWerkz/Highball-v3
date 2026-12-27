using Highball.App;
using Highball.Screens;
using Highball.Sim;
using Highball.World;
using RailWerkz.Core.Settings;

namespace Highball.Tests;

/// How the track, a bridge and a grade crossing look, from set places, so two builds can be compared shot by shot (the material
/// library's first step had to leave the world looking as it did). Single player opened on the route at noon in clear weather, no wind;
/// the fly camera put: beside the route's first bridge, looking at its middle; by its first grade crossing; beside a straight run of
/// track away from both, looking along it; and over the same track looking down at the ties. Then the longest road loaded, given guard
/// rails both sides and a house placed beside it (in memory only: the single-player game saves neither), looked at from beside it.
public sealed class MaterialsLook : ITest
{
    public string Name => "materials-look";
    public TimeSpan Longest => TimeSpan.FromMinutes(8);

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
        var source = world.Terrain!.Source;
        var network = Peek.Field<Simulation>(screen, "_simulation").Railway.Network;

        double Ground(double x, double z) => source.TryHeightAt(x, z, out var h) ? h : 0.0;
        var spots = new List<(string Name, double X, double Y, double Z, float Yaw, float Pitch)>();
        void Look(string name, (double X, double Z) at, double atY, (double X, double Z) from, double up)
        {
            var y = Math.Max(Ground(from.X, from.Z), atY - 30.0) + up;
            var (dx, dy, dz) = (at.X - from.X, atY - y, at.Z - from.Z);
            var flat = Math.Sqrt(dx * dx + dz * dz);
            spots.Add((name, from.X, y, from.Z, MathF.Atan2((float)dx, (float)-dz), (float)Math.Atan2(dy, flat)));
        }

        if (network.Objects.Values.Where(o => o.Kind == ObjectKind.Bridge).MinBy(o => o.Id) is { } bridge)
        {
            var (a, b) = (source.FromRoute((bridge.X, bridge.Z)), source.FromRoute((bridge.EndX, bridge.EndZ)));
            var mid = ((a.Item1 + b.Item1) / 2, (a.Item2 + b.Item2) / 2);
            var (ux, uz) = (b.Item1 - a.Item1, b.Item2 - a.Item2);
            var l = Math.Max(Math.Sqrt(ux * ux + uz * uz), 1e-3);
            var side = (mid.Item1 - uz / l * 30.0 - ux / l * 15.0, mid.Item2 + ux / l * 30.0 - uz / l * 15.0);
            Look("bridge", mid, Ground(mid.Item1, mid.Item2) + 4.0, side, 6.0);
        }
        else
            run.Note("NOTE  no bridge on the route");

        if (network.Objects.Values.Where(o => o.Kind == ObjectKind.Crossing).MinBy(o => o.Id) is { } crossing)
        {
            var at = source.FromRoute((crossing.X, crossing.Z));
            Look("crossing", at, Ground(at.Item1, at.Item2), (at.Item1 + 14.0, at.Item2 + 10.0), 3.0);
        }
        else
            run.Note("NOTE  no grade crossing on the route");

        // (A straight run away from bridges and crossings: the longest straight among the first segments.)
        var marks = network.Objects.Values.Where(o => o.Kind is ObjectKind.Bridge or ObjectKind.Crossing).Select(o => source.FromRoute((o.X, o.Z))).ToList();
        var run0 = network.Segments.Values.OrderBy(g => g.Id).Take(400)
            .Select(g => (Segment: g, A: source.FromRoute((g.Part.At(0.5).X, g.Part.At(0.5).Z)), B: source.FromRoute((g.Part.At(0.52).X, g.Part.At(0.52).Z))))
            .Where(t => marks.All(m => Math.Abs(m.Item1 - t.A.Item1) + Math.Abs(m.Item2 - t.A.Item2) > 300.0))
            .FirstOrDefault();
        if (run0.Segment is not null)
        {
            var (ux, uz) = (run0.B.Item1 - run0.A.Item1, run0.B.Item2 - run0.A.Item2);
            var l = Math.Max(Math.Sqrt(ux * ux + uz * uz), 1e-6);
            (ux, uz) = (ux / l, uz / l);
            var at = run0.A;
            var g = Ground(at.Item1, at.Item2);
            Look("track", (at.Item1 + ux * 25.0, at.Item2 + uz * 25.0), g, (at.Item1 - uz * 4.0, at.Item2 + ux * 4.0), 2.0);
            Look("ties", (at.Item1 + ux * 3.0, at.Item2 + uz * 3.0), g, (at.Item1 - uz * 0.5, at.Item2 + ux * 0.5), 2.2);
        }
        else
            run.Note("NOTE  no track");

        // (The longest road piece loaded: guard rails along both its sides, and a building beside it, if there are any.)
        if (world.Roads.Segments.Values.Where(r => r.Type != RoadType.Driveway).MaxBy(r => r.Part.Length) is { } road)
        {
            world.Roads.SetRails(road, GuardRails.Both);
            var mid = source.FromRoute(road.Part.At(0.5));
            var ahead = source.FromRoute(road.Part.At(0.5 + 2.0 / road.Part.Length));
            var (ux, uz) = (ahead.Item1 - mid.Item1, ahead.Item2 - mid.Item2);
            var l = Math.Max(Math.Sqrt(ux * ux + uz * uz), 1e-6);
            (ux, uz) = (ux / l, uz / l);
            var g = Ground(mid.Item1, mid.Item2);
            Look("guardrail", mid, g + 0.6, (mid.Item1 - uz * 9.0 - ux * 12.0, mid.Item2 + ux * 9.0 - uz * 12.0), 1.6);
            Look("guardrail-end", source.FromRoute(road.Part.At(Math.Min(1.0, 3.0 / road.Part.Length))), g + 0.5,
                source.FromRoute(road.Part.At(Math.Min(1.0, 3.0 / road.Part.Length))) is var e ? (e.Item1 - uz * 7.0 - ux * 5.0, e.Item2 + ux * 7.0 - uz * 5.0) : default, 1.4);
            if (PlacedFiles.NamesIn(PlacedGroup.Structures).FirstOrDefault() is { } building)
            {
                var house = (mid.Item1 + uz * 24.0, mid.Item2 - ux * 24.0);
                var routeHouse = source.ToRoute(house.Item1, house.Item2);
                world.Track.PlaceObject(new RouteObject { Kind = ObjectKind.Structure, Model = building, X = routeHouse.X, Z = routeHouse.Z,
                    Y = Ground(house.Item1, house.Item2), Heading = Math.Atan2(-uz, -ux) * 180.0 / Math.PI });
                Look("building", house, Ground(house.Item1, house.Item2) + 2.5, (house.Item1 - uz * 14.0 + ux * 6.0, house.Item2 + ux * 14.0 + uz * 6.0), 1.7);
            }
            else
                run.Note("NOTE  no building models");

            run.Note($"NOTE  road {road.Id}, {road.Type}, {road.Part.Length:0} m");
        }
        else
            run.Note("NOTE  no road loaded");

        foreach (var (name, x, y, z, yaw, pitch) in spots)
        {
            (camera.X, camera.Y, camera.Z) = (x, y, z);
            fly.Look(yaw, pitch, 1f, fly.Speed);
            fly.Stop();
            yield return Step.For(3.0);
            yield return Step.Until(() => world.Ready, 240, $"the world round the {name} to load");
            yield return Step.For(6.0);
            run.Note($"NOTE  {name}: camera {x:0.0} {y:0.0} {z:0.0}, yaw {yaw:0.00}, pitch {pitch:0.00}");
            run.Shot(name);
        }

        run.Pass($"{spots.Count} shots");
    }
}
