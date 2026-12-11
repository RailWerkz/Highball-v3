using Highball.App;
using Highball.Screens;
using Highball.Sim;
using Highball.World;
using RailWerkz.Core.Settings;

namespace Highball.Tests;

/// The freight cars: one of every paint of those out of the packs (Run8 in its model's path), and the well cars and centerbeams empty,
/// half and fully loaded, put on in short trains, each car pictured from beside.
public sealed class FreightCars : ITest
{
    public string Name => "freight-cars";
    public TimeSpan Longest => TimeSpan.FromMinutes(20);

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
        var segments = near.SegmentsNear(there, 3000.0).ToList();

        var types = VehicleLibrary.All.Where(v => v.File.Contains("Freight")).ToList();
        var specs = new List<CarSpec>();
        foreach (var v in types.Where(v => v.Load is not null))
            foreach (var lading in new[] { 0.0, 0.3, 0.9, 1.0, 0.8, 0.2 })
                specs.Add(new CarSpec(v.Id, 0, false, lading, "", ""));
        foreach (var v in types)
        {
            var mine = Enumerable.Range(0, v.Liveries.Count).Where(k => v.Liveries[k].Model.Replace('\\', '/').Contains("/Run8/LOD0/")).ToList();
            for (var k = 0; k < mine.Count; k += Math.Max(1, mine.Count / 2))
                specs.Add(new CarSpec(v.Id, mine[k], false, 0.0, "", ""));
        }

        var main = segments.Where(x => x.TrackType == "Main" && x.Part.Length > 60.0 && !x.Part.Curve).ToList();
        var n = 0;
        foreach (var chunk in specs.Chunk(9))
        {
            string? refused = "nowhere";
            foreach (var put in main)
                if ((refused = sim.Apply(new PlaceCommand([.. chunk], put.Id, true, put.Part.Length * 0.5, "Q" + n), 0)) is null)
                    break;
            if (!run.Check(refused is null, $"train {n}: put on: {refused}"))
                continue;
            var train = sim.Trains[^1];
            for (var k = 0; k < chunk.Length; k++)
            {
                for (var turn = 0; turn < 10 && (turn == 0 || !Look()); turn++)
                    yield return Step.For(0.2);
                yield return Step.For(k == 0 ? 8.0 : 2.5);
                Look();
                run.Shot($"{n:00}-{k}-{chunk[k].Vehicle}-{chunk[k].Livery}-{chunk[k].Lading * 100:0}");
                if (train.Cars[k].Def.Load is not null)
                    run.Note($"NOTE  {chunk[k].Vehicle} {chunk[k].Lading * 100:0}%: mix {train.Cars[k].Mix}: {string.Join(", ", CarLoads.Of(train.Cars[k]).Select(p => $"{Path.GetFileName(p.Model)} at {p.Up:0.00}"))}");

                bool Look()
                {
                    var poses = Peek.Field<List<VehiclePose>>(screen, "_poses");
                    if (poses.FirstOrDefault(p => p.Key == train.Id * TrainPoses.KeysPerTrain + k) is not { } pose)
                        return false;
                    var at = pose.Body.At;
                    var across = System.Numerics.Vector3.Transform(System.Numerics.Vector3.UnitX, pose.Body.Turn);
                    var along = System.Numerics.Vector3.Transform(System.Numerics.Vector3.UnitZ, pose.Body.Turn);
                    var o = source.FromRoute((at.X + across.X * 13 + along.X * 10, at.Z + across.Z * 13 + along.Z * 10));
                    var to = source.FromRoute((at.X, at.Z));
                    (camera.X, camera.Y, camera.Z) = (o.X, at.Y + 5.5, o.Z);
                    fly.Stop();
                    fly.Look(MathF.Atan2((float)(to.X - o.X), (float)-(to.Z - o.Z)), -0.22f, 1f, 2f);
                    (camera.Yaw, camera.Pitch) = (fly.YawTarget, fly.PitchTarget);
                    return true;
                }
            }

            sim.Apply(new RemoveCommand(train.Id), 0);
            n++;
        }

        run.Pass("Pictured");
    }
}
