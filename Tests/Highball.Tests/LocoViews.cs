using Brutal.ImGuiApi;

namespace Highball.Tests;

/// A locomotive placed and selected (LocoScene), its views switched with 1 (the cab) and 2 (following it round), a picture of each.
public sealed class LocoViews : ITest
{
    public string Name => "loco-views";
    public TimeSpan Longest => TimeSpan.FromMinutes(6);

    /// How long each view's given to settle before its picture (seconds).
    private const double Settle = 4.0;

    public IEnumerable<Step> Run(Run run)
    {
        var scene = new LocoScene();
        foreach (var step in scene.Enter(run))
            yield return step;
        if (!scene.Ready)
            yield break;

        // The views: 1 its cab, 2 following it round, and back to its cab.
        foreach (var (key, view, name) in new[] { (ImGuiKey._1, "Cab", "4-cab"), (ImGuiKey._2, "Orbit", "5-chase"), (ImGuiKey._1, "Cab", "6-cab-again") })
        {
            Input.Press(key);
            yield return Step.For(Settle);
            run.Shot(name);
            if (!run.Check(scene.Shown == view, $"Key {(key == ImGuiKey._1 ? 1 : 2)} shows the {view} view (shown: {scene.Shown})"))
                yield break;
        }
    }
}
