using Highball.World;
using RailWerkz.UI.Anim;

namespace Highball.Screens;

/// What a loading screen says is being done: one short thing at a time, of those really going on (the world's own counts of what's left,
/// and its background work, Workers, by its jobs' names), each in turn and long enough to read.
public sealed class LoadingWords
{
    /// How long each is said at least (seconds).
    private const double Least = 0.6;

    /// The background jobs' names (Workers), and what each is said as.
    private static readonly Dictionary<string, string> Jobs = new()
    {
        ["Terrain textures"] = "Loading ground textures",
        ["Material textures"] = "Loading textures",
        ["Horizon"] = "Building the horizon",
        ["Grading"] = "Grading the land",
        ["Trackbed"] = "Laying ballast",
        ["Track meshes"] = "Meshing track",
        ["Road meshes"] = "Meshing roads",
        ["Vegetation cells"] = "Planting trees",
        ["Lights and poles"] = "Setting poles",
        ["Signals"] = "Setting signals",
        ["signage"] = "Placing signs",
        ["buildings"] = "Placing buildings",
    };

    /// When each was last going on, and last said.
    private readonly Dictionary<string, double> _seen = [], _said = [];
    private string _now = "Opening the route";
    private double _since = double.MinValue;

    /// What to say this frame, the world being got ready (none: not opened yet).
    public string Now(RouteWorld? world)
    {
        var now = Tween.Now;
        foreach (var going in Going(world))
            _seen[going] = now;
        if (now - _since < Least)
            return _now;

        // (Of those going on since this one was put up (over in a frame, even), the one said longest ago; none but this, it stays.)
        var next = _seen.Where(s => s.Value >= _since && s.Key != _now).Select(s => s.Key).OrderBy(s => _said.GetValueOrDefault(s, double.MinValue)).FirstOrDefault();
        if (next is null)
            return _now;
        (_now, _since) = (next, now);
        _said[next] = now;
        return _now;
    }

    private static IEnumerable<string> Going(RouteWorld? world)
    {
        if (world is null)
            yield break;
        if (world.Terrain is not { } terrain)
        {
            yield return "Reading the map";
            yield break;
        }

        if (terrain.Building > 0)
            yield return "Building terrain";
        if (!world.Track.Streamed || world.Track.Reading > 0)
            yield return "Loading track";
        if (world.Renderer is not { } renderer)
            yield break;
        if (!world.Roads.Streamed || world.Roads.Reading > 0)
            yield return "Loading roads";
        if (renderer.PlantsLoading > 0)
            yield return "Building trees";
        foreach (var worker in Workers.List)
            if (!worker.IsStep && (worker.Running || worker.Current > 0.0) && Jobs.TryGetValue(worker.Name, out var said))
                yield return said;
    }
}
