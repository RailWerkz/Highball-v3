using Brutal.ImGuiApi;

namespace Highball.Tests;

/// One car placed on its own and selected (LocoScene, with the car's id), then the chase view (2) round it: a picture as it comes, wheeled
/// in close, and swung round to its other side.
public sealed class CarView : ITest
{
    public CarView(string name, string vehicle) => (Name, _vehicle) = (name, vehicle);

    public string Name { get; }
    public TimeSpan Longest => TimeSpan.FromMinutes(6);

    private readonly string _vehicle;

    /// Wheel steps in the chase view (each 1.15 times nearer).
    private const int WheelSteps = 6;

    public IEnumerable<Step> Run(Run run)
    {
        var scene = new LocoScene();
        foreach (var step in scene.Enter(run, loco: _vehicle))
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
