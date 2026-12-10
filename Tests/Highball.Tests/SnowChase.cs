using Brutal.ImGuiApi;
using RailWerkz.Core.Settings;

namespace Highball.Tests;

/// The deepest snow the settings give (Snow lying 1.5 m, for this run only), a locomotive placed and selected at the route's far end (LocoScene), and the chase
/// view (2) wheeled in close to it: a picture as it comes, and close.
public sealed class SnowChase : ITest
{
    public string Name => "snow-chase";
    public TimeSpan Longest => TimeSpan.FromMinutes(6);

    /// The deepest Snow lying goes (metres: its slider's end), and how many wheel steps in the chase view's brought (each 1.15 times
    /// nearer, to its nearest, 8 m).
    private const float DeepestSnow = 1.5f;

    /// The air for it (°C): (fixed weather keeps no snow on a warm day).
    private const float Cold = -5f;
    private const int WheelSteps = 8;

    public IEnumerable<Step> Run(Run run)
    {
        var scene = new LocoScene();
        foreach (var step in scene.Enter(run, () =>
                 {
                     (Settings.Current.SnowCover, Settings.Current.Temperature) = (DeepestSnow, Cold);
                     run.Note($"NOTE  Snow lying {DeepestSnow} m, {Settings.Current.Temperature} C, weather {Settings.Current.WeatherMode}");
                 }, farEnd: true))
            yield return step;
        if (!scene.Ready)
            yield break;

        Input.Press(ImGuiKey._2);
        yield return Step.For(4.0);
        if (!run.Check(scene.Shown == "Orbit", $"Key 2 shows the chase view (shown: {scene.Shown})"))
            yield break;
        run.Shot("4-chase");
        for (var i = 0; i < WheelSteps; i++)
        {
            Input.Wheel(1f);
            yield return Step.Next;
        }

        yield return Step.For(3.0);
        run.Shot("5-chase-close");
    }
}
