using Brutal.ImGuiApi;
using Highball.App;

namespace Highball.Tests;

/// The ES44AH placed and selected (LocoScene), then what each part of a frame costs the GPU (the game's own timings, as its F12 card
/// shows them) in its cab (1), following it round (2), and in the cab again: a picture and the times of each.
public sealed class CabGpu : ITest
{
    public string Name => "cab-gpu";
    public TimeSpan Longest => TimeSpan.FromMinutes(6);

    /// How long each view settles, then how long its times are gathered over (seconds).
    private const double Settle = 5.0, Gather = 6.0;

    public IEnumerable<Step> Run(Run run)
    {
        var scene = new LocoScene();
        foreach (var step in scene.Enter(run, loco: "es44ah"))
            yield return step;
        if (!scene.Ready)
            yield break;

        foreach (var (key, view, name) in new[] { (ImGuiKey._1, "Cab", "4-cab"), (ImGuiKey._2, "Orbit", "5-chase"), (ImGuiKey._1, "Cab", "6-cab-again") })
        {
            Input.Press(key);
            yield return Step.For(Settle);
            if (!run.Check(scene.Shown == view, $"{view} view shown ({scene.Shown})"))
                yield break;
            run.Shot(name);

            // (The game's smoothed times read every frame for Gather seconds, averaged.)
            var sums = new Dictionary<string, (double Sum, int Count)>();
            double gpu = 0, cpu = 0;
            var frames = 0;
            var until = DateTime.Now.AddSeconds(Gather);
            while (DateTime.Now < until)
            {
                foreach (var (pass, ms) in Game.Instance.GpuPasses)
                    sums[pass] = sums.TryGetValue(pass, out var s) ? (s.Sum + ms, s.Count + 1) : (ms, 1);
                gpu += Game.Instance.GpuMs;
                cpu += Game.Instance.CpuMs;
                frames++;
                yield return Step.Next;
            }

            var renderer = scene.World.Renderer;
            run.Note($"TIMES {name}: GPU {gpu / frames:0.00} ms, CPU {cpu / frames:0.00} ms over {frames} frames; shadow draws {renderer?.ShadowDrawn.Draws} ({renderer?.ShadowDrawn.Triangles / 1000} k tris), view draws {renderer?.ViewDrawn.Draws} ({renderer?.ViewDrawn.Triangles / 1000} k tris)");
            foreach (var (pass, (sum, count)) in sums.OrderByDescending(p => p.Value.Sum / p.Value.Count))
                run.Note($"      {pass,-28} {sum / count,6:0.00} ms");
        }
    }
}
