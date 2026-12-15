using Brutal.ImGuiApi;

namespace Highball.Tests;

/// The ES44AH in one of its liveries (0 highball, 1 highball_early, 2 csx, 3 csx_early), its cab view, and pictures of its inside
/// looked round from the engineer's seat: ahead, the PTC and control stand, down at the stand, across, behind, the ceiling.
public sealed class CabInterior(string name, int livery) : ITest
{
    public string Name => name;
    public TimeSpan Longest => TimeSpan.FromMinutes(6);

    public IEnumerable<Step> Run(Run run)
    {
        var scene = new LocoScene();
        foreach (var step in scene.Enter(run, loco: "es44ah", livery: livery))
            yield return step;
        if (!scene.Ready)
            yield break;
        Input.Press(ImGuiKey._1);
        yield return Step.For(5.0);
        if (!run.Check(scene.Shown == "Cab", $"Cab view shown ({scene.Shown})"))
            yield break;
        var cab = Peek.Field<App.CabCamera>(scene.Screen, "_cab");
        foreach (var (turn, tilt, zoom, shot) in new[] {
                     (0f, -0.15f, 1f, "4-ahead"), (-0.62f, -0.34f, 1f, "5-ptc"), (-0.3f, -0.9f, 1f, "6-stand"), (-1.3f, -0.5f, 1f, "7-left"),
                     (0.9f, -0.3f, 1f, "8-across"), (1.6f, -0.2f, 1f, "9-right"), (2.6f, -0.15f, 1f, "10-back-right"), (3.14f, -0.1f, 1f, "11-back"),
                     (-2.4f, -0.2f, 1f, "12-back-left"), (0.5f, 0.6f, 1f, "13-ceiling") })
        {
            Peek.Set(cab, "_turnTarget", turn);
            Peek.Set(cab, "_tiltTarget", tilt);
            Peek.Set(cab, "_zoomTarget", zoom);
            yield return Step.For(2.5);
            run.Shot(shot);
        }
    }
}
