using System.Collections;
using System.Reflection;
using Highball.App;
using Highball.Screens;
using Highball.Sim;
using Highball.World;
using RailWerkz.Core.Settings;

namespace Highball.Tests;

/// Where every vehicle's hose meets it: each sort put on in short trains, every end's hose top fitting pictured close from beside and
/// from below its end, and a pair of locos' joined hoses from beside.
public sealed class HoseTops : ITest
{
    public string Name => "hose-tops";
    public TimeSpan Longest => TimeSpan.FromMinutes(20);

    private const int PerTrain = 8;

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
        var sim = Peek.Field<Simulation>(screen, "_simulation");
        var camera = Peek.Field<Camera>(screen, "_camera");
        var fly = Peek.Field<FlyCamera>(screen, "_fly");
        var source = world.Terrain!.Source;
        (double X, double Z) there = (1027500.0, -440800.0);
        var middle = source.FromRoute(there);
        (camera.X, camera.Y, camera.Z) = (middle.X, 600.0, middle.Z);
        fly.Stop();
        var near = sim.Railway.Network;
        yield return Step.Until(() => near.SegmentsNear(there, 3000.0).Any(x => x.Part.Length > 60.0), 120, "track to be read in");
        yield return Step.For(3.0);
        var segments = near.SegmentsNear(there, 6000.0).Where(x => x.Part.Length > 220.0 && !x.Part.Curve).ToList();

        var ids = VehicleLibrary.All.Select(v => v.Id).Distinct().ToList();
        var locos = VehicleLibrary.All.Where(v => v.Kind == VehicleKind.Locomotive).Select(v => v.Id).Distinct().Take(2).ToList();
        var trains = ids.Chunk(PerTrain).Select(c => c.ToArray()).Append([.. locos]).ToList();
        var used = 0;
        for (var n = 0; n < trains.Count; n++)
        {
            var cars = trains[n];
            string? refused = "nowhere";
            for (; used < segments.Count && refused is not null; used++)
            {
                var put = segments[used];
                refused = sim.Apply(new PlaceCommand([.. cars.Select(c => new CarSpec(c, 0, false, 0.0, "", ""))], put.Id, true, put.Part.Length * 0.5, $"T{n}"), 0);
            }

            if (!run.Check(refused is null, $"train {n}: put on: {refused}"))
                continue;
            var train = sim.Trains[^1];
            for (var k = 0; k < train.Hose.Length; k++)
                train.Hose[k] = n == trains.Count - 1;
            for (var k = 0; k < cars.Length; k++)
                foreach (var rear in new[] { false, true })
                {
                    var key = train.Id * TrainPoses.KeysPerTrain + k;
                    for (var wait = 0; wait < 40 && Top(key, rear) is null; wait++)
                    {
                        if (Pose(key) is { } p)
                            Aim(p.Body.At, p.Body.Turn, 6.0, 1.5, 0.0);
                        yield return Step.For(0.25);
                    }

                    if (Pose(key) is not { } pose || Top(key, rear) is not { } top)
                    {
                        run.Note($"NOTE  {cars[k]} {(rear ? "rear" : "front")}: no hose");
                        continue;
                    }

                    var name = $"{n:00}-{k:00}-{cars[k]}-{(rear ? "rear" : "front")}";
                    run.Note($"NOTE  {name}: {Bits(key, pose)}");
                    Aim(top, pose.Body.Turn, rear ? -0.75 : 0.75, 0.05, rear ? -0.25 : 0.25, toward: true);
                    yield return Step.For(n == 0 && k == 0 ? 8.0 : 1.5);
                    run.Shot(name + "-side");
                    Aim(top, pose.Body.Turn, rear ? -0.25 : 0.25, -0.45, rear ? -0.45 : 0.45, toward: true);
                    yield return Step.For(1.0);
                    run.Shot(name + "-below");
                }

            if (n == trains.Count - 1 && Pose(train.Id * TrainPoses.KeysPerTrain) is { } lead)
            {
                var at = lead.RearCoupler.At;
                Aim(at, lead.Body.Turn, -2.4, 0.2, 0.0, toward: true);
                yield return Step.For(4.0);
                run.Shot("locos-joined");
                Aim(at, lead.Body.Turn, -1.2, -0.3, 0.0, toward: true);
                yield return Step.For(1.5);
                run.Shot("locos-joined-close");
            }
        }

        run.Pass("Pictured");

        VehiclePose? Pose(long key) => Peek.Field<List<VehiclePose>>(screen, "_poses").FirstOrDefault(p => p.Key == key) is { Length: > 0 } p ? p : null;

        // (The hose's top fitting where it's drawn: its bit's place, from the vehicles' hoses.)
        (double X, double Y, double Z)? Top(long key, bool rear)
        {
            var hoses = (IDictionary)typeof(VehicleMeshes).GetField("_hoses", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(world.Renderer!.Vehicles)!;
            if (hoses[key] is not IList bits)
                return null;
            foreach (var bit in bits)
            {
                var t = bit!.GetType();
                if ((int)t.GetProperty("Key")!.GetValue(bit)! == 910000 + (rear ? 148 : 48))
                    return ((double, double, double))t.GetProperty("At")!.GetValue(bit)!;
            }

            return null;
        }

        // (Every bit of the car's hoses, in its own axes: key and place.)
        string Bits(long key, VehiclePose pose)
        {
            var hoses = (IDictionary)typeof(VehicleMeshes).GetField("_hoses", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(world.Renderer!.Vehicles)!;
            if (hoses[key] is not IList bits)
                return "none";
            var own = System.Numerics.Quaternion.Conjugate(pose.Body.Turn);
            var said = new List<string>();
            foreach (var bit in bits)
            {
                var t = bit!.GetType();
                var k = (int)t.GetProperty("Key")!.GetValue(bit)! - 910000;
                var (x, y, z) = ((double, double, double))t.GetProperty("At")!.GetValue(bit)!;
                var v = System.Numerics.Vector3.Transform(new System.Numerics.Vector3((float)(x - pose.Body.At.X), (float)(y - pose.Body.At.Y), (float)(z - pose.Body.At.Z)), own);
                said.Add($"{k}:({v.X:0.00} {v.Y:0.00} {v.Z:0.00})");
            }

            return string.Join(" ", said);
        }

        // (The camera put out from a place (across its vehicle, from the side it's on), up and along, looking at it.)
        void Aim((double X, double Y, double Z) at, System.Numerics.Quaternion turn, double out_, double up, double along, bool toward = false)
        {
            var across = System.Numerics.Vector3.Transform(System.Numerics.Vector3.UnitX, turn);
            var ahead = System.Numerics.Vector3.Transform(System.Numerics.Vector3.UnitZ, turn);
            var o = source.FromRoute((at.X + across.X * out_ + ahead.X * along, at.Z + across.Z * out_ + ahead.Z * along));
            var to = source.FromRoute((at.X, at.Z));
            (camera.X, camera.Y, camera.Z) = (o.X, at.Y + up, o.Z);
            fly.Stop();
            var flat = Math.Sqrt((to.X - o.X) * (to.X - o.X) + (to.Z - o.Z) * (to.Z - o.Z));
            fly.Look(MathF.Atan2((float)(to.X - o.X), (float)-(to.Z - o.Z)), toward ? (float)Math.Atan2(-up, Math.Max(flat, 0.05)) : -0.3f, 1f, 2f);
            (camera.Yaw, camera.Pitch) = (fly.YawTarget, fly.PitchTarget);
        }
    }
}
