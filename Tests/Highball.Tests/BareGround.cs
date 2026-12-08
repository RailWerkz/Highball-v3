using RailWerkz.Core.Settings;

namespace Highball.Tests;

/// The same place at the route's far end as snow-chase, with no snow lying (for this run only): the ground's own shape under where the
/// snow lies, seen from above as the locomotive's placed.
public sealed class BareGround : ITest
{
    public string Name => "bare-ground";
    public TimeSpan Longest => TimeSpan.FromMinutes(5);

    public IEnumerable<Step> Run(Run run)
    {
        var scene = new LocoScene();
        foreach (var step in scene.Enter(run, () =>
                 {
                     Settings.Current.SnowCover = 0f;
                     run.Note("NOTE  No snow lying");
                 }, farEnd: true))
            yield return step;
    }
}
