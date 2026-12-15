using Highball.App;
using Highball.World;
using RailWerkz.Core.Settings;

namespace Highball.Tests;

/// The sky's clouds where they are and what they cost: fair weather from 300 m over the track along the horizon and a little above it,
/// round the four quarters, then from 12 km up looking down; Layered and Storm once each; and frame times (240 frames) along the
/// horizon and looking down, with clouds and with a clear sky. With storm, only the Storm sky: round the four quarters along the horizon
/// and looking up, from 15 km up at a slant, and its frame time. The settings it changes are put back after.
public sealed class CloudSky(string name = "cloud-sky", bool storm = false) : ITest
{
    public string Name => name;
    public TimeSpan Longest => TimeSpan.FromMinutes(8);

    public IEnumerable<Step> Run(Run run)
    {
        var s = Settings.Current;
        var kept = (s.SkyMonth, s.SkyDay, s.SkyHour, s.WeatherMode, s.Clouds);
        var scene = new LocoScene();
        foreach (var step in scene.Enter(run, () =>
                 {
                     (s.SkyMonth, s.SkyDay, s.SkyHour) = (7, 15, 10f);
                     (s.WeatherMode, s.Clouds) = ("Fixed", "FairWeather");
                 }))
            yield return step;
        if (!scene.Ready)
        {
            (s.SkyMonth, s.SkyDay, s.SkyHour, s.WeatherMode, s.Clouds) = kept;
            yield break;
        }

        run.Note($"NOTE  Cloud quality {s.CloudQuality}");
        var camera = Peek.Field<Camera>(scene.Screen, "_camera");
        var fly = Peek.Field<FlyCamera>(scene.Screen, "_fly");
        camera.Y += 260.0;
        var low = camera.Y;

        double ms = 0;
        IEnumerable<Step> Time()
        {
            var before = Game.FrameStamp;
            for (var i = 0; i < 240; i++)
                yield return Step.Next;
            ms = (Game.FrameStamp - before) * 1000.0 / System.Diagnostics.Stopwatch.Frequency / 240;
        }

        if (storm)
        {
            s.Clouds = "Storm";
            foreach (var (label, pitch) in new[] { ("horizon", 0.05f), ("up", 0.3f) })
                for (var q = 0; q < 4; q++)
                {
                    fly.Look(q * MathF.PI * 0.5f, pitch, 1f, fly.Speed);
                    yield return Step.For(q == 0 && label == "horizon" ? 6.0 : 4.0);
                    run.Shot($"storm-{label}-{q * 90}");
                }
            fly.Look(0f, 0.05f, 1f, fly.Speed);
            foreach (var step in Time())
                yield return step;
            run.Note($"NOTE  storm, horizon: {ms:0.00} ms a frame");
            camera.Y = low + 15000.0;
            fly.Look(0.6f, -0.3f, 1f, fly.Speed);
            yield return Step.For(6.0);
            run.Shot("storm-above");
            (s.SkyMonth, s.SkyDay, s.SkyHour, s.WeatherMode, s.Clouds) = kept;
            run.Pass("Storm looked at");
            yield break;
        }

        for (var q = 0; q < 4; q++)
        {
            fly.Look(q * MathF.PI * 0.5f, 0.03f, 1f, fly.Speed);
            yield return Step.For(4.0);
            run.Shot($"horizon-{q * 90}");
        }
        fly.Look(0f, 0.03f, 1f, fly.Speed);
        yield return Step.For(2.0);
        foreach (var step in Time())
            yield return step;
        run.Note($"NOTE  fair weather, horizon: {ms:0.00} ms a frame");

        for (var q = 0; q < 4; q++)
        {
            fly.Look(q * MathF.PI * 0.5f, 0.15f, 1f, fly.Speed);
            yield return Step.For(4.0);
            run.Shot($"up-{q * 90}");
        }

        foreach (var sky in new[] { "Layered", "Storm" })
        {
            s.Clouds = sky;
            fly.Look(0f, 0.06f, 1f, fly.Speed);
            yield return Step.For(5.0);
            run.Shot($"{sky.ToLowerInvariant()}");
        }

        s.Clouds = "FairWeather";
        camera.Y = low + 12000.0;
        fly.Look(0f, -1.5f, 1f, fly.Speed);
        yield return Step.For(6.0);
        run.Shot("above");
        foreach (var step in Time())
            yield return step;
        run.Note($"NOTE  fair weather, looking down from 12 km: {ms:0.00} ms a frame");
        fly.Look(0.6f, -0.35f, 1f, fly.Speed);
        yield return Step.For(4.0);
        run.Shot("above-slant");

        s.Clouds = "Clear";
        camera.Y = low;
        fly.Look(0f, 0.03f, 1f, fly.Speed);
        yield return Step.For(3.0);
        foreach (var step in Time())
            yield return step;
        run.Note($"NOTE  clear, horizon: {ms:0.00} ms a frame");

        (s.SkyMonth, s.SkyDay, s.SkyHour, s.WeatherMode, s.Clouds) = kept;
        run.Pass("Clouds looked at");
    }
}
