using Highball.App;
using Highball.Screens;
using Highball.Sim;
using Highball.World;
using RailWerkz.Core.Settings;

namespace Highball.Tests;

/// The air hoses: a train of one of each sort of car, every coupling pictured from beside with its hose joined; some parted and pictured
/// as they swing and once they hang; then a short one on the sharpest curve near.
public sealed class Hoses : ITest
{
    public string Name => "hoses";
    public TimeSpan Longest => TimeSpan.FromMinutes(10);

    private static readonly string[] Mixed = ["es44ah", "boxcar_60_hc", "autorack_89_trilevel", "flatcar_aar_50ton", "gondola_greenville_52", "wellcar_nsc_53", "open_hopper_ps3_2bay",
        "covered_hopper_trinity_2bay", "flatcar_bulkhead_62", "boxcar_csx_acf50", "tank_23000_funnelflow", "amfleet2_coach", "viewliner2_sleeper", "ac4400cw"];
    private static readonly string[] Curved = ["ac4400cw", "autorack_89_trilevel", "covered_hopper_acf_2971", "flatcar_centerbeam_73", "boxcar_fmc_50"];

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

        foreach (var (cars, name, choice) in new[] {
            (Mixed, "straight", segments.Where(x => x.TrackType == "Main" && x.Part.Length > 60.0 && !x.Part.Curve)),
            (Curved, "curve", segments.Where(x => x.Part.Curve && x.Part.Length > 60.0).OrderBy(x => x.Part.Radius).AsEnumerable()) })
        {
            string? refused = "nowhere";
            foreach (var put in choice)
            {
                refused = sim.Apply(new PlaceCommand([.. cars.Select(c => new CarSpec(c, 0, false, 0.0, "", ""))], put.Id, true, put.Part.Length * 0.5, "Q123"), 0);
                if (refused is null)
                {
                    run.Note($"NOTE  {name}: {(put.Part.Curve ? $"radius {put.Part.Radius:0}" : "straight")}");
                    break;
                }
            }

            if (!run.Check(refused is null, $"{name}: a train put on: {refused}"))
                continue;
            var train = sim.Trains[^1];
            for (var k = 0; k < train.Hose.Length; k++)
                train.Hose[k] = true;
            var first = true;
            for (var k = 0; k < train.Hose.Length; k++)
            {
                for (var turn = 0; turn < 10 && (turn == 0 || !Look(0)); turn++)
                    yield return Step.For(0.2);
                Look(0);
                yield return Step.For(first ? 15.0 : 2.0);
                first = false;
                var label = $"{name}-{k:00}-{cars[k]}-{cars[k + 1]}";
                run.Shot(label);
                if (k % 4 == 1)
                {
                    train.Hose[k] = false;
                    yield return Step.For(0.35);
                    run.Shot(label + "-parting");
                    yield return Step.For(1.5);
                    run.Shot(label + "-parted");
                    train.Hose[k] = true;
                    yield return Step.For(0.35);
                    run.Shot(label + "-joining");
                }

                bool Look(int _)
                {
                    var poses = Peek.Field<List<VehiclePose>>(screen, "_poses");
                    if (poses.FirstOrDefault(p => p.Key == train.Id * TrainPoses.KeysPerTrain + k) is not { } pose)
                        return false;
                    var at = train.Cars[k].Facing > 0 ? pose.RearCoupler.At : pose.FrontCoupler.At;
                    var across = System.Numerics.Vector3.Transform(System.Numerics.Vector3.UnitX, pose.Body.Turn);
                    var along = System.Numerics.Vector3.Transform(System.Numerics.Vector3.UnitZ, pose.Body.Turn);
                    var o = source.FromRoute((at.X + across.X * 2.6 + along.X * -0.5, at.Z + across.Z * 2.6 + along.Z * -0.5));
                    var to = source.FromRoute((at.X - along.X * 0.4, at.Z - along.Z * 0.4));
                    (camera.X, camera.Y, camera.Z) = (o.X, at.Y + 0.5, o.Z);
                    fly.Stop();
                    fly.Look(MathF.Atan2((float)(to.X - o.X), (float)-(to.Z - o.Z)), -0.32f, 1f, 2f);
                    (camera.Yaw, camera.Pitch) = (fly.YawTarget, fly.PitchTarget);
                    return true;
                }
            }
        }

        run.Pass("Pictured");
    }
}
