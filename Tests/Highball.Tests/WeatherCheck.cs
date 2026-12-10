using Brutal.ImGuiApi;
using Highball.App;
using Highball.Sim;
using RailWerkz.Core.Settings;

namespace Highball.Tests;

/// The weather's modes as they're played: a locomotive put over water (WaterSpray's longest stretch), the chase view on it and Time &
/// Weather open, in mid-January. Fixed on a warm day with snow lying and snow falling set (none should lie, rain should fall, the water
/// open); fixed in frost (the snow lying as set, snow falling, the water iced); then evolving (the snow and ice the season leaves).
public sealed class WeatherCheck : ITest
{
    public string Name => "weather-check";
    public TimeSpan Longest => TimeSpan.FromMinutes(8);

    public IEnumerable<Step> Run(Run run)
    {
        var scene = new LocoScene();
        foreach (var step in scene.Enter(run, () =>
                 {
                     var s = Settings.Current;
                     (s.SkyMonth, s.SkyDay, s.SkyHour) = (1, 15, 12f);
                     (s.WeatherMode, s.Temperature, s.SnowCover, s.Precipitation, s.PrecipitationRate, s.WindSpeed) = ("Fixed", 22f, 1.0f, "Snow", 0.6f, 0f);
                 }, place: (railway, _) => WaterSpray.OverWater(run, railway)))
            yield return step;
        if (!scene.Ready)
            yield break;

        Input.Press(ImGuiKey._2);
        yield return Step.For(1.0);
        var chase = Peek.Field<ChaseCamera>(scene.Screen, "_chase");
        Peek.Set(chase, "_turnTarget", MathF.PI * 0.5f);
        Peek.Set(chase, "_tiltTarget", -0.3f);
        Peek.Set(chase, "_distanceTarget", 40f);
        Peek.Field<Screens.TimeWeatherWindow>(scene.Screen, "_weather").Shown = true;

        foreach (var (name, mode, temperature) in new[] { ("fixed-22C-snow-set", "Fixed", 22f), ("fixed-minus5C", "Fixed", -5f), ("evolving-january", "Evolving", -6f) })
        {
            (Settings.Current.WeatherMode, Settings.Current.Temperature) = (mode, temperature);
            yield return Step.For(5.0);
            var w = scene.Simulation.Weather.State;
            run.Note($"NOTE  {name}: {w.Temperature:0.0} C, falling {w.Falling} {w.Rate:0.0}, snow lying {w.SnowDepth:0.00} m, ice {w.Ice:0.00} m");
            run.Shot(name);
        }

        run.Pass("Weather checked");
    }
}
