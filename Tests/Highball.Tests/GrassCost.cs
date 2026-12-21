using System.Diagnostics;
using Highball.App;
using Highball.Screens;
using Highball.Sim;
using Highball.World;
using RailWerkz.Core.Settings;

namespace Highball.Tests;

/// What grass costs the GPU seen from the ground (read only: the route's never written): single player opened at Plymouth Diamond, the
/// camera stood 1.7 m over the ground looking along it, and the Grass density setting (and sun shadows) stepped through, each held a
/// while to grow, then the game's own GPU timings (the frame's and each part's) read. The player's settings put back after.
public sealed class GrassCost : ITest
{
    public string Name => "grass-cost";
    public TimeSpan Longest => TimeSpan.FromMinutes(10);

    private static readonly ExtraBoardPlace Plymouth = new("Plymouth Diamond", 1024827.189, 483.979, 444090.095, 35.258f, -37.815f);

    public IEnumerable<Step> Run(Run run)
    {
        var s = Settings.Current;
        var (grassWas, shadowsWas, generatorWas) = (s.GrassDensity, s.SunShadows, s.FrameGenerator);
        try
        {
            foreach (var step in Measure(run))
                yield return step;
        }
        finally
        {
            (s.GrassDensity, s.SunShadows, s.FrameGenerator) = (grassWas, shadowsWas, generatorWas);
        }
    }

    private static IEnumerable<Step> Measure(Run run)
    {
        var s = Settings.Current;
        yield return Step.Until(() => Game.Instance?.Top is MainMenuScreen, 60, "the main menu");
        Game.Instance.Push(new GameScreen(GameRole.Alone, TileFiles.Route, start: Plymouth));
        yield return Step.Until(() => Game.Instance.Top is GameScreen, 10, "the game screen");
        var screen = (GameScreen)Game.Instance.Top!;
        var world = Peek.Field<RouteWorld?>(screen, "_world");
        if (!run.Check(world is not null, $"Single player opened on {TileFiles.Route}"))
            yield break;
        var loading = Peek.Field<LoadingScreen>(screen, "_loading");
        yield return Step.Until(() => world!.Ready && !loading.Holding, 300, "the route to load");
        run.Pass("Loaded at Plymouth Diamond");
        Input.Front();
        var camera = Peek.Field<Camera>(screen, "_camera");
        var source = world!.Terrain!.Source;
        var perTick = typeof(RailWerkz.Vulkan.GpuTimers).GetField("_millisecondsPerTick", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null);
        run.Note($"NOTE  GPU timers: {perTick} ms a tick");
        run.Note($"NOTE  Settings: grass {s.GrassDensity}, trees {s.TreeDensity}, tree distance {s.TreeDistance}, sun shadows {s.SunShadows}, " +
                 $"shadow distance {s.ShadowDistance}, upscaling {s.Upscaling}, frame generation {s.FrameGenerator}, vsync {s.VSync}");

        // (Stood on the ground 40 m off the place's own spot, looking level along it.)
        camera.X += 40.0;
        camera.Y = source.HeightAt(camera.X, camera.Z) + 1.7;
        camera.Pitch = -0.05f;
        yield return Step.For(10.0);
        camera.Y = source.HeightAt(camera.X, camera.Z) + 1.7;

        var generator = s.FrameGenerator;
        (string Name, int Grass, bool Shadows, int Generator)[] cases =
        [
            ("Grass Off (no bushes either)", -1, true, generator), ("Grass Ultra", 3, true, generator),
            ("Grass Off, frame generation off", -1, true, 0), ("Grass Ultra, frame generation off", 3, true, 0),
            ("Grass Off, no sun shadows, frame generation off", -1, false, 0), ("Grass Ultra, no sun shadows, frame generation off", 3, false, 0),
            ("Grass Ultra, frame generation back on", 3, true, generator),
        ];
        foreach (var (name, grass, shadows, gen) in cases)
        {
            (s.GrassDensity, s.SunShadows, s.FrameGenerator) = (grass, shadows, gen);
            yield return Step.For(10.0);
            camera.Y = source.HeightAt(camera.X, camera.Z) + 1.7;
            var frames = new List<double>();
            var gpu = new List<double>();
            var passes = new Dictionary<string, List<double>>();
            var steps = new Dictionary<string, List<double>>();
            var began = Stopwatch.GetTimestamp();
            var frameField = typeof(RailWerkz.Vulkan.Gpu).GetField("_frameNumber", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
            long FrameNumber() => Convert.ToInt64(frameField.GetValue(null));
            var frameWas = FrameNumber();
            var clock = Stopwatch.StartNew();
            yield return Step.Until(() =>
            {
                var now = Stopwatch.GetTimestamp();
                // (The runner's called once every few of the game's frames: each call's time shared by the frames since the last.)
                var frameNow = FrameNumber();
                if (frameNow > frameWas)
                    frames.Add((now - began) * 1000.0 / Stopwatch.Frequency / (frameNow - frameWas));
                (began, frameWas) = (now, frameNow);
                gpu.Add(Game.Instance.GpuMs);
                camera.Pitch = -0.05f;
                foreach (var w in Workers.List)
                {
                    var key = w.IsStep && w.Within is { } within ? $"{within.Name}/{w.Name}" : w.Name;
                    (steps.TryGetValue(key, out var list) ? list : steps[key] = []).Add(w.Current);
                }
                foreach (var (pass, ms) in Game.Instance.GpuPasses)
                    (passes.TryGetValue(pass, out var list) ? list : passes[pass] = []).Add(ms);
                return clock.Elapsed.TotalSeconds > 8.0;
            }, 40, name);
            frames.RemoveAt(0);
            double Median(List<double> v) => v.Order().ElementAt(v.Count / 2);
            run.Note($"      {name}: frame {Median(frames):0.0} ms ({1000.0 / Median(frames):0} fps), GPU {Median(gpu):0.00} ms");
            run.Note("        " + string.Join(", ", passes.Where(p => Median(p.Value) >= 0.05).OrderByDescending(p => Median(p.Value)).Select(p => $"{p.Key} {Median(p.Value):0.00}")));
            run.Note("        CPU: " + string.Join(", ", steps.Where(p => Median(p.Value) >= 0.1).OrderByDescending(p => Median(p.Value)).Take(14).Select(p => $"{p.Key} {Median(p.Value):0.00}")));
            run.Shot(name.Replace(",", "").Replace(" ", "_").Replace("(", "").Replace(")", "").ToLowerInvariant());
        }

        run.Pass("Done");
    }
}
