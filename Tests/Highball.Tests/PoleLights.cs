using Highball.App;
using Highball.Screens;
using Highball.Sim;
using Highball.World;
using RailWerkz.Core.Settings;

namespace Highball.Tests;

/// The painted lights and utility poles (Content/Meshes/Lights, Utility) put up for a run, in the network only, never saved: by the
/// track by the route's longest water (WaterSpray's: open country), on the dry ground beside it, a row of each pole kind wired pole to
/// pole, and a row of each light kind beside them. Shot at noon from above and along the rows, then again after dark with the lamps on.
public sealed class PoleLights : ITest
{
    public string Name => "pole-lights";
    public TimeSpan Longest => TimeSpan.FromMinutes(8);

    public IEnumerable<Step> Run(Run run)
    {
        yield return Step.Until(() => Game.Instance?.Top is MainMenuScreen, 60, "the main menu");
        var s = Settings.Current;
        (s.SkyMonth, s.SkyDay, s.SkyHour) = (6, 15, 12f);
        (s.WeatherMode, s.Temperature, s.SnowCover, s.Precipitation, s.PrecipitationRate, s.WindSpeed) = ("Fixed", 22f, 0f, "None", 0f, 0f);
        s.SkyMatchComputer = false;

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
        var consist = Peek.Field<ConsistWindow>(screen, "_consist");
        if (consist.Shown)
            consist.Toggle();

        var camera = Peek.Field<Camera>(screen, "_camera");
        var fly = Peek.Field<FlyCamera>(screen, "_fly");
        var simulation = Peek.Field<Simulation>(screen, "_simulation");
        var network = simulation.Railway.Network;
        var source = world.Terrain!.Source;
        var found = WaterSpray.OverWater(run, simulation.Railway);
        if (!run.Check(found is not null, "Water by the track to put the rows by"))
            yield break;
        var wet = found!.Value;
        // (The way the most of the rows' ground (along 20 to 400 m, across -20 to 120 m, from 60 m out) is dry.)
        double Dry((double X, double Z) w) => Enumerable.Range(0, 20).SelectMany(a => Enumerable.Range(0, 8).Select(c => (A: 80.0 + a * 20.0, C: -20.0 + c * 20.0)))
            .Count(p => !WaterSpray.IsWater(wet.X + w.X * p.A - w.Z * p.C, wet.Z + w.Z * p.A + w.X * p.C));
        var (dx, dz) = Enumerable.Range(0, 32).Select(i => (Math.Sin(i * Math.PI / 16), -Math.Cos(i * Math.PI / 16))).MaxBy(Dry);
        run.Note($"NOTE  rows' ground dry: {Dry((dx, dz)) / 160.0:P0}");
        var (wx, wz) = source.FromRoute((wet.X, wet.Z));
        (camera.X, camera.Y, camera.Z) = (wx, wet.Y + 150.0, wz);
        fly.Stop();
        yield return Step.For(3.0);
        yield return Step.Until(() => world.Ready, 240, "the ground there to load");
        yield return Step.For(3.0);

        // (Along (dx, dz) from Lead on; each row Side further across (-dz, dx).)
        var heading = Math.Atan2(dx, -dz) * 180.0 / Math.PI;
        const double Lead = 80.0;
        double Height(double x, double z) => source.TryHeightAt(x, z, out var g) ? g : wet.Y;
        RouteObject Put(ObjectKind kind, string model, double along, double across, double turn)
        {
            var (x, z) = (wx + dx * along - dz * across, wz + dz * along + dx * across);
            var (rx, rz) = source.ToRoute(x, z);
            return network.PlaceObject(new RouteObject { Kind = kind, Model = model, X = rx, Y = Height(x, z), Z = rz, Heading = heading + turn });
        }

        var rows = new (string Model, double Across, double Spacing, int Count)[]
        {
            ("pole_telegraph", 0.0, 45.0, 6), ("pole_distribution", 14.0, 45.0, 6), ("pole_telecom", 26.0, 40.0, 6),
            ("pole_40kv", 40.0, 55.0, 6), ("pole_monopole", 60.0, 90.0, 4), ("pole_lattice", 110.0, 120.0, 3),
        };
        var wired = 0;
        foreach (var (model, across, spacing, count) in rows)
        {
            RouteObject? last = null;
            for (var k = 0; k < count; k++)
            {
                var pole = Put(ObjectKind.Pole, model, Lead + k * spacing, across, 0.0);
                if (last is not null && network.CanWire(last, pole))
                {
                    network.Wire(last, pole);
                    wired++;
                }
                last = pole;
            }
        }

        var lights = new[] { "light_cobra", "light_platform", "light_wood_flood", "light_area", "light_yard_mast" };
        for (var k = 0; k < lights.Length; k++)
            Put(ObjectKind.Light, lights[k], Lead + 10.0 + k * 30.0, -14.0, 90.0);
        run.Note($"NOTE  {rows.Sum(r => r.Count)} poles in {rows.Length} rows, {wired} spans; {lights.Length} lights; {network.Objects.Count} objects");
        yield return Step.For(8.0);

        var yaw = MathF.Atan2((float)dx, (float)-dz);
        var g0 = Height(wx + dx * Lead, wz + dz * Lead);
        void Place(double along, double across, double up, float turn, float pitch)
        {
            var (x, z) = (wx + dx * along - dz * across, wz + dz * along + dx * across);
            (camera.X, camera.Y, camera.Z) = (x, Height(x, z) + up, z);
            fly.Look(yaw + turn, pitch, 1f, fly.Speed);
            fly.Stop();
        }

        var shots = new (string Name, double Along, double Across, double Up, float Turn, float Pitch)[]
        {
            ("overview", 0.0, -80.0, 45.0, 0.65f, -0.22f),
            ("poles", Lead - 35.0, 7.0, 2.0, 0.0f, 0.12f),
            ("towers", Lead - 80.0, 85.0, 4.0, 0.0f, 0.18f),
            ("40kv", Lead - 25.0, 34.0, 3.0, 0.0f, 0.2f),
            ("lights", Lead - 15.0, -6.0, 2.5, 0.0f, 0.06f),
        };
        foreach (var hour in new[] { 12f, 22f })
        {
            s.SkyHour = hour;
            yield return Step.For(4.0);
            foreach (var (name, along, across, up, turn, pitch) in shots)
            {
                Place(along, across, up, turn, pitch);
                yield return Step.For(4.0);
                run.Shot($"{name}-{(hour < 18f ? "day" : "night")}");
            }
        }

        // (Each wood pole close to, from both ways along the line: its top, its middle, its plate by eye level.)
        s.SkyHour = 12f;
        yield return Step.For(4.0);
        foreach (var (model, across, top) in new[] { ("telegraph", 0.0, 8.84), ("distribution", 14.0, 10.36), ("telecom", 26.0, 8.84), ("40kv", 40.0, 14.48) })
            foreach (var (way, off, turn) in new[] { ("a", -1.0, 0f), ("b", 1.0, MathF.PI) })
                foreach (var (part, back, up, pitch) in new[] { ("top", 2.6, top + 0.3, -0.3f), ("mid", 2.4, top - 2.4, -0.1f), ("plate", 1.5, 1.8, 0f) })
                {
                    Place(Lead + off * back, across, up, turn, pitch);
                    yield return Step.For(1.5);
                    run.Shot($"close-{model}-{part}-{way}");
                }

        foreach (var (part, up, pitch) in new[] { ("top", 10.4, -0.2f), ("low", 1.8, 0f) })
        {
            Place(Lead + 70.0 + 2.2, -14.0 + 0.8, up, -2.79f, pitch);
            yield return Step.For(1.5);
            run.Shot($"close-wood_flood-{part}");
        }
        // (By the pole's own foot: it stands on a bank, the ground beside it higher or lower.)
        Place(Lead + 70.0, -14.0 - 1.4, 1.8, MathF.PI / 2f, 0f);
        var foot = Height(wx + dx * (Lead + 70.0) + dz * 14.0, wz + dz * (Lead + 70.0) - dx * 14.0);
        run.Note($"NOTE  the flood's foot {foot - (camera.Y - 1.8):+0.00;-0.00} m from the ground at the camera");
        camera.Y = foot + 1.8;
        yield return Step.For(1.5);
        run.Shot("close-wood_flood-tag");

        run.Pass($"Poles and lights shot (ground {g0:0} m)");
    }
}
