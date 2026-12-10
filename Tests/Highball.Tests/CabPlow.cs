using Brutal.ImGuiApi;
using Highball.App;
using Highball.Net;
using Highball.Sim;
using RailWerkz.Core.Settings;

namespace Highball.Tests;

/// The plow's thrown snow seen from the cab: a metre of snow lying in frost, the engine at the route's far end driven off in notch 8, and
/// the cab view (1) as it plows, a picture now and then.
public sealed class CabPlow : ITest
{
    public string Name => "cab-plow";
    public TimeSpan Longest => TimeSpan.FromMinutes(8);

    public IEnumerable<Step> Run(Run run)
    {
        var scene = new LocoScene();
        foreach (var step in scene.Enter(run, () =>
                 {
                     (Settings.Current.WeatherMode, Settings.Current.SnowCover, Settings.Current.Temperature, Settings.Current.Precipitation) = ("Fixed", 1.0f, -5f, "None");
                     (Settings.Current.SkyHour) = 12f;
                 }, farEnd: true))
            yield return step;
        if (!scene.Ready)
            yield break;
        var (screen, train) = (scene.Screen, scene.Train);

        Peek.Field<GameLink>(screen, "_link").Send(new HandbrakesCommand(train.Id, HandbrakesCommand.AllCars, false));
        yield return Step.Until(() => train.Cars.All(c => !c.Handbrake), 10, "the handbrakes to release");
        var controls = Peek.Field<TrainControls>(screen, "_controls");
        (controls.Automatic, controls.Independent, controls.Reverser, controls.Notch) = (0.0, 0.0, 1, 8);
        yield return Step.For(1.0);

        Input.Press(ImGuiKey._1);
        yield return Step.For(3.0);
        run.Check(scene.Shown == "Cab", $"Cab view (shown: {scene.Shown})");
        run.Shot("4-cab-standing");
        var started = DateTime.Now;
        for (var shot = 0; shot < 4; shot++)
        {
            yield return Step.For(12.0);
            var ahead = train.Cars.Count > 0 ? train.Cars[0].SnowAhead : 0.0;
            run.Note($"NOTE  {(DateTime.Now - started).TotalSeconds:0} s: {Math.Abs(train.Speed) / 0.44704:0.0} mph, snow ahead {ahead:0.00} m");
            run.Shot($"{shot + 5}-cab-plowing");
        }

        run.Pass("Cab pictures taken");
    }
}
