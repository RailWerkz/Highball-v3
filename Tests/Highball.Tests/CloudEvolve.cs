using Highball.App;
using Highball.World;
using RailWerkz.Core.Settings;

namespace Highball.Tests;

/// The sky changing, without waiting hours for it: fixed fair weather, then the weather's state taken as a host's would be (Weather.Take)
/// turning from fair weather to a layered sky and on to overcast, a shot at each stage; then fair weather again with the clouds' age
/// stepped on six minutes at a time (their life: forming, growing and thinning away), the same view each time; then from 12 km up at
/// a slant, for the tops. The settings it changes are put back after.
public sealed class CloudEvolve : ITest
{
    public string Name => "cloud-evolve";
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

        var camera = Peek.Field<Camera>(scene.Screen, "_camera");
        var fly = Peek.Field<FlyCamera>(scene.Screen, "_fly");
        var renderer = Peek.Field<RouteWorld?>(scene.Screen, "_world")!.Renderer!;
        var clouds = Peek.Field<Clouds>(renderer, "_clouds");
        var weather = scene.Simulation.Weather;
        camera.Y += 260.0;
        var low = camera.Y;
        fly.Look(0f, 0.12f, 1f, fly.Speed);
        yield return Step.For(5.0);

        // (The sky turning, stage by stage.)
        foreach (var (from, to) in new[] { ("FairWeather", "Layered"), ("Layered", "Nimbostratus") })
            foreach (var blend in new[] { 0f, 0.33f, 0.66f, 1f })
            {
                weather.Take(weather.State with { CloudsFrom = from, Clouds = to, CloudsBlend = blend }, weather.Clock);
                yield return Step.For(3.0);
                run.Shot($"turn-{from.ToLowerInvariant()}-{to.ToLowerInvariant()}-{blend * 100:0}");
            }

        // (Fair weather's clouds living: the same view, six minutes on each time.)
        weather.Take(weather.State with { CloudsFrom = "FairWeather", Clouds = "FairWeather", CloudsBlend = 1f }, weather.Clock);
        yield return Step.For(3.0);
        var age = Peek.Field<double>(clouds, "_age");
        for (var minutes = 0; minutes <= 24; minutes += 6)
        {
            Peek.Set(clouds, "_age", age + minutes * 60.0);
            yield return Step.For(2.5);
            run.Shot($"life-{minutes:00}min");
        }

        camera.Y = low + 12000.0;
        fly.Look(0.6f, -0.35f, 1f, fly.Speed);
        yield return Step.For(6.0);
        run.Shot("above-slant");
        fly.Look(0.6f, -0.12f, 1f, fly.Speed);
        camera.Y = low + 3000.0;
        yield return Step.For(5.0);
        run.Shot("tops-level");

        (s.SkyMonth, s.SkyDay, s.SkyHour, s.WeatherMode, s.Clouds) = kept;
        run.Pass("Sky turned and clouds lived");
    }
}
