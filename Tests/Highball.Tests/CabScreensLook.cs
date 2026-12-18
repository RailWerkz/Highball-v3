using Brutal.ImGuiApi;

namespace Highball.Tests;

/// A locomotive (the ES44AH, JR CSX, 3000, unless given) from its cab, its desk screens looked at close: the engineer's, the conductor's.
public sealed class CabScreensLook(string name = "cab-screens", string loco = "es44ah", int livery = 0) : ITest
{
    public string Name => name;
    public TimeSpan Longest => TimeSpan.FromMinutes(6);

    public IEnumerable<Step> Run(Run run)
    {
        var scene = new LocoScene();
        foreach (var step in scene.Enter(run, loco: loco, livery: livery))
            yield return step;
        if (!scene.Ready)
            yield break;
        Input.Press(ImGuiKey._1);
        yield return Step.For(5.0);
        if (!run.Check(scene.Shown == "Cab", $"Cab view shown ({scene.Shown})"))
            yield break;
        var cab = Peek.Field<App.CabCamera>(scene.Screen, "_cab");
        foreach (var (turn, tilt, zoom, shot) in new[] { (-0.32f, -0.36f, 3.5f, "4-ifd1"), (0.13f, -0.36f, 3.5f, "5-ifd2"), (-0.32f, -0.36f, 1.0f, "6-ifd1-seat") })
        {
            Peek.Set(cab, "_turnTarget", turn);
            Peek.Set(cab, "_tiltTarget", tilt);
            Peek.Set(cab, "_zoomTarget", zoom);
            yield return Step.For(3.0);
            run.Shot(shot);
        }
    }
}
