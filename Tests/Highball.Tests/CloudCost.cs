using Highball.App;
using Highball.Screens;
using Highball.Sim;
using Highball.World;
using RailWerkz.Core.Settings;

namespace Highball.Tests;

/// What the clouds cost the GPU and how they look, the same every run, for one build against another (read only: no train's placed, the
/// route's never written): single player opened at Plymouth Diamond, the camera held 260 m up; at each cloud quality and sky, the game's
/// own GPU timings of the clouds and their shadows, and a picture, the clouds' age and drift set the same first. Then what could go
/// stale: the hour changed at a stroke and the camera sent 30 km off, each pictured at once and again when settled. The player's
/// settings are put back after.
public sealed class CloudCost : ITest
{
    public string Name => "cloud-cost";
    public TimeSpan Longest => TimeSpan.FromMinutes(12);

    private static readonly ExtraBoardPlace Plymouth = new("Plymouth Diamond", 1024827.189, 483.979, 444090.095, 35.258f, -37.815f);

    public IEnumerable<Step> Run(Run run)
    {
        var s = Settings.Current;
        var kept = (s.SkyMatchComputer, s.SkyMonth, s.SkyDay, s.SkyHour, s.WeatherMode, s.Clouds, s.CloudQuality, s.FrameGenerator, s.Upscaling);
        try
        {
            foreach (var step in Measure(run))
                yield return step;
        }
        finally
        {
            (s.SkyMatchComputer, s.SkyMonth, s.SkyDay, s.SkyHour, s.WeatherMode, s.Clouds, s.CloudQuality, s.FrameGenerator, s.Upscaling) = kept;
        }

        run.Pass("Done");
    }

    private static IEnumerable<Step> Measure(Run run)
    {
        var s = Settings.Current;
        yield return Step.Until(() => Game.Instance?.Top is MainMenuScreen, 60, "the main menu");
        (s.SkyMatchComputer, s.SkyMonth, s.SkyDay, s.SkyHour, s.WeatherMode, s.Clouds, s.CloudQuality, s.FrameGenerator, s.Upscaling) = (false, 7, 15, 10f, "Fixed", "FairWeather", 3, 0, s.Upscaling);
        Game.Instance.Push(new GameScreen(GameRole.Alone, TileFiles.Route, start: Plymouth));
        yield return Step.Until(() => Game.Instance.Top is GameScreen, 10, "the game screen");
        var screen = (GameScreen)Game.Instance.Top!;
        var world = Peek.Field<RouteWorld?>(screen, "_world");
        if (!run.Check(world is not null, $"Single player opened on {TileFiles.Route}"))
            yield break;
        var loading = Peek.Field<LoadingScreen>(screen, "_loading");
        yield return Step.Until(() => world!.Ready && !loading.Holding, 300, "the route to load");
        var camera = Peek.Field<Camera>(screen, "_camera");
        var fly = Peek.Field<FlyCamera>(screen, "_fly");
        var clouds = Peek.Field<Clouds>(world!.Renderer!, "_clouds");
        var (x, z) = (camera.X, camera.Z);
        var low = world.Terrain!.Source.HeightAt(x, z) + 260.0;

        // (Held there, looking one way, the clouds as old and as far drifted every time.)
        void Stand(double height, float yaw, float pitch)
        {
            (camera.X, camera.Y, camera.Z) = (x, height, z);
            fly.Look(yaw, pitch, 1f, fly.Speed);
        }
        void Settle()
        {
            Peek.Set(clouds, "_age", 600.0);
            Peek.Set(clouds, "_drift", (4000.0, 1400.0));
        }
        double Median(List<double> v) => v.Count == 0 ? 0.0 : v.Order().ElementAt(v.Count / 2);

        yield return Step.For(8.0);
        run.Note($"NOTE  Upscaling {s.Upscaling}, window {Peek.Field<object>(clouds, "_built")}");
        (string Label, string Sky, int Quality, float Hour, double Up, float Yaw, float Pitch)[] cases =
        [
            ("fair", "FairWeather", 3, 10f, 0, 0f, 0.12f), ("fair-sunward", "FairWeather", 3, 10f, 0, 1.6f, 0.2f), ("cumulus", "Cumulus", 3, 15f, 0, 3.1f, 0.15f),
            ("layered", "Layered", 3, 10f, 0, 0f, 0.15f), ("storm", "Storm", 3, 10f, 0, 0f, 0.15f), ("storm-90", "Storm", 3, 10f, 0, 1.6f, 0.15f), ("overcast", "Nimbostratus", 3, 10f, 0, 0f, 0.15f),
            ("fair-evening", "FairWeather", 3, 19.5f, 0, 4.7f, 0.1f), ("storm-evening", "Storm", 3, 19.5f, 0, 4.7f, 0.15f),
            ("fair-above", "FairWeather", 3, 10f, 12000, 0.6f, -0.35f), ("storm-above", "Storm", 3, 10f, 15000, 0.6f, -0.3f),
            ("fair-high", "FairWeather", 2, 10f, 0, 0f, 0.12f), ("storm-high", "Storm", 2, 10f, 0, 0f, 0.15f),
            ("fair-medium", "FairWeather", 1, 10f, 0, 0f, 0.12f), ("storm-medium", "Storm", 1, 10f, 0, 0f, 0.15f),
            ("fair-low", "FairWeather", 0, 10f, 0, 0f, 0.12f), ("storm-low", "Storm", 0, 10f, 0, 0f, 0.15f),
        ];
        // (Only some of them, for a quick look: CLOUD_CASES, their names with commas between.)
        var only = Environment.GetEnvironmentVariable("CLOUD_CASES")?.Split(',');
        foreach (var (label, sky, quality, hour, up, yaw, pitch) in cases)
        {
            if (only is not null && !only.Contains(label))
                continue;
            (s.Clouds, s.CloudQuality, s.SkyHour) = (sky, quality, hour);
            Stand(low + up, yaw, pitch);
            yield return Step.For(3.0);
            Settle();
            yield return Step.For(3.0);
            run.Shot(label);
            var passes = new Dictionary<string, List<double>> { ["Clouds"] = [], ["Cloud shadows"] = [] };
            var frame = new List<double>();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            yield return Step.Until(() =>
            {
                Stand(low + up, yaw, pitch);
                frame.Add(Game.Instance.GpuMs);
                foreach (var (pass, ms) in Game.Instance.GpuPasses)
                    if (passes.TryGetValue(pass, out var list))
                        list.Add(ms);
                return clock.Elapsed.TotalSeconds > 4.0;
            }, 20, label);
            var (march, shadows) = (Median(passes["Clouds"]), Median(passes["Cloud shadows"]));
            run.Note($"TIME  {label,-14} quality {quality}: clouds {march,6:0.00}  before the world {shadows,5:0.00}  both {march + shadows,6:0.00} ms;  GPU frame {Median(frame),6:0.00} ms");
        }

        // (How they hold up: the view kept still and pictured five times running, for shimmer; then pictured while it pans, and while it
        // flies sideways, each beside the same view held, for smearing.)
        if (only is null || only.Contains("steady"))
            foreach (var (label, sky, pitch) in new[] { ("fair", "FairWeather", 0.2f), ("storm", "Storm", 0.2f) })
            {
                (s.Clouds, s.CloudQuality, s.SkyHour) = (sky, 3, 10f);
                Stand(low, 0f, pitch);
                yield return Step.For(1.0);
                Settle();
                yield return Step.For(2.5);
                for (var k = 0; k < 5; k++)
                {
                    run.Shot($"{label}-still-{k}");
                    yield return Step.For(0.15);
                }
                foreach (var (way, turn, speed) in new[] { ("pan", 0.5, 0.0), ("fly", 0.0, 400.0), ("drive", 0.0, 30.0) })
                {
                    const double For = 1.5;
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    var from = x;
                    yield return Step.Until(() =>
                    {
                        var left = Math.Min(clock.Elapsed.TotalSeconds, For) - For;
                        x = from + left * speed;
                        Stand(low, (float)(left * turn), pitch);
                        return left >= -0.02;
                    }, 10, way);
                    run.Shot($"{label}-{way}-moving");
                    x = from;
                    Stand(low, 0f, pitch);
                    yield return Step.For(1.5);
                    run.Shot($"{label}-{way}-held");
                }
            }

        // (With no upscaling, where they cost most.)
        var upscaling = s.Upscaling;
        s.Upscaling = 0;
        foreach (var (label, sky, pitch) in new[] { ("native-fair", "FairWeather", 0.12f), ("native-layered", "Layered", 0.15f), ("native-storm", "Storm", 0.15f) })
        {
            if (only is not null && !only.Contains(label))
                continue;
            (s.Clouds, s.CloudQuality, s.SkyHour) = (sky, 3, 10f);
            Stand(low, 0f, pitch);
            yield return Step.For(4.0);
            Settle();
            yield return Step.For(3.0);
            run.Shot(label);
            var both = new List<double>();
            var first = new List<double>();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            yield return Step.Until(() =>
            {
                Stand(low, 0f, pitch);
                first.Add(Game.Instance.GpuPasses.Where(p => p.Name == "Cloud shadows").Sum(p => p.Milliseconds));
                both.Add(Game.Instance.GpuPasses.Where(p => p.Name is "Clouds" or "Cloud shadows").Sum(p => p.Milliseconds));
                return clock.Elapsed.TotalSeconds > 4.0;
            }, 20, label);
            run.Note($"TIME  {label,-14} quality 3, no upscaling: before the world {Median(first),5:0.00}  both {Median(both),6:0.00} ms;  size {Peek.Field<object>(clouds, "_built")}");
        }
        s.Upscaling = upscaling;

        if (only is not null && !only.Contains("stale"))
            yield break;

        // (What could go stale: the hour, then the place, changed at a stroke; pictured a few frames after, and when settled.)
        (s.Clouds, s.CloudQuality, s.SkyHour) = ("FairWeather", 3, 10f);
        Stand(low, 0f, 0.12f);
        yield return Step.For(2.0);
        s.SkyHour = 18f;
        yield return Step.For(0.15);
        run.Shot("hour-at-once");
        yield return Step.For(2.0);
        run.Shot("hour-settled");
        x += 30000.0;
        Stand(low + 600.0, 0f, 0.12f);
        yield return Step.For(0.15);
        run.Shot("sent-at-once");
        yield return Step.For(2.0);
        run.Shot("sent-settled");
    }
}
