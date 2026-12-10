using Highball.App;
using Highball.Editor;
using Highball.Screens;
using Highball.World;

namespace Highball.Tests;

/// Milepost signs: which tracks each of the route's counts for, read from a copy of the track in memory (nothing changed or saved).
public sealed class MilepostsTest : ITest
{
    public string Name => "mileposts";
    public TimeSpan Longest => TimeSpan.FromMinutes(5);

    public IEnumerable<Step> Run(Run run)
    {
        yield return Step.Until(() => Game.Instance?.Top is MainMenuScreen, 60, "the main menu");
        Game.Instance.Push(new EditorScreen());
        yield return Step.Until(() => Game.Instance.Top is EditorScreen, 10, "the editor");
        var world = Peek.Field<RouteWorld>(Game.Instance.Top!, "_world");
        yield return Step.Until(() => world.Track.Segments.Count > 0, 240, "the route");
        var track = new TrackNetwork(TileFiles.RouteFolder, world.Regions);
        track.Open();
        track.ReadAll();
        var posts = new Mileposts(track);
        run.Note($"      {track.Segments.Count} segments, {track.Objects.Count} objects: {string.Join(", ", track.Objects.Values.GroupBy(o => $"{o.Kind} {o.Model}").Select(g => $"{g.Key} x{g.Count()}"))}");
        // (Put down in the copy, never in a change, so never saved: where some were on the route.)
        foreach (var (x, z, n) in (ReadOnlySpan<(double, double, int)>)[(1025693.399, -442983.919, 83), (1025035.257, -444358.159, 84), (1024554.232, -444353.482, 85),
                     (1027761.360, -440447.340, 87), (1026719.451, -441718.561, 88), (1028756.199, -439233.317, 86)])
        {
            foreach (var sz in (ReadOnlySpan<double>)[z, -z])
                if (track.SegmentsNear((x, sz), 40.0).Count > 0)
                    track.PlaceObject(new RouteObject { Kind = ObjectKind.Sign, Model = SignMeshes.Milepost, X = x, Z = sz, Offset = 3.5, Text = n.ToString() });
        }

        var several = 0;
        foreach (var sign in track.Objects.Values.Where(o => o.Kind == ObjectKind.Sign && o.Model == SignMeshes.Milepost).OrderBy(o => o.Id))
        {
            var number = Mileposts.NumberOf(sign.Text);
            var at = (sign.X, sign.Z);
            var own = track.TrackBeside(sign)!.Value.Segment;
            var near = track.SegmentsNear(at, 40.0);
            var has = near.Where(s => posts.On(s).Any(p => p.Number == number)).ToList();
            foreach (var s in has)
            {
                var post = posts.On(s).First(p => p.Number == number);
                var (x, z) = s.Part.At(post.T);
                run.Check(Math.Sqrt((x - sign.X) * (x - sign.X) + (z - sign.Z) * (z - sign.Z)) < 40.0 && posts.On(s).Count(p => p.Number == number) == 1, $"Milepost {number}: segment {s.Id} ({s.Name ?? "no name"}, {s.Part.DistanceTo(at):0.0} m off)");
            }

            run.Check(has.Contains(own), $"Milepost {number}: its own track has it");
            run.Note($"      Not counted: {string.Join(", ", near.Except(has).Select(s => $"{s.Id} ({s.Name ?? "no name"}, {s.Part.DistanceTo(at):0.0} m off)"))}");
            several += has.Count > 1 ? 1 : 0;
        }

        run.Check(several > 0, $"{several} signs count for more than one track");
        run.Pass("Mileposts");
    }
}
