using Highball.App;
using Highball.Screens;
using Highball.World;
using RailWerkz.Core.Settings;

namespace Highball.Tests;

/// Each of the skies pictured from one place at one time of day, for Time & Weather's pictures of them (Content/UI/Clouds, cut out of
/// these by hand).
public sealed class CloudPictures : ITest
{
    public string Name => "cloud-pictures";
    public TimeSpan Longest => TimeSpan.FromMinutes(5);

    public IEnumerable<Step> Run(Run run)
    {
        var s = Settings.Current;
        var scene = new LocoScene();
        foreach (var step in scene.Enter(run, () =>
                 {
                     (s.SkyMatchComputer, s.SkyMonth, s.SkyDay, s.SkyHour) = (false, 7, 15, 10f);
                     (s.WeatherMode, s.Clouds) = ("Fixed", "Clear");
                 }))
            yield return step;
        if (!scene.Ready)
            yield break;
        Peek.Field<Camera>(scene.Screen, "_camera").Y += 120.0;
        var fly = Peek.Field<FlyCamera>(scene.Screen, "_fly");
        fly.Look(0.5f, 0.2f, 1f, fly.Speed);
        foreach (var sky in CloudPreset.All)
        {
            s.Clouds = sky.Id;
            yield return Step.For(5.0);
            run.Shot(sky.Id);
        }

        run.Pass("The skies pictured");
    }
}
