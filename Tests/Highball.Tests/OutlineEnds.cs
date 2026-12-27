using System.Reflection;
using Brutal.Numerics;
using Highball.App;
using Highball.Editor;
using Highball.Screens;
using Highball.World;

namespace Highball.Tests;

/// Bridges laid by outline on a copy of a route (HIGHBALL_TEST_ROUTE; never the route itself) where a retaining wall's already under one
/// end, and where no track's on it, with five corners: each shot, and how long one takes to come out.
public sealed class OutlineEnds : ITest
{
    public string Name => "outline-ends";
    public TimeSpan Longest => TimeSpan.FromMinutes(8);

    private static readonly BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;

    public IEnumerable<Step> Run(Run run)
    {
        var copy = Environment.GetEnvironmentVariable("HIGHBALL_TEST_ROUTE");
        if (copy is null || !Directory.Exists(copy) || Path.GetFullPath(copy).StartsWith(Path.GetFullPath(RailWerkz.Core.IO.ContentPath.SourceRoot), StringComparison.OrdinalIgnoreCase))
        {
            run.Fail("HIGHBALL_TEST_ROUTE isn't a copy of a route");
            yield break;
        }

        yield return Step.Until(() => Game.Instance?.Top is MainMenuScreen, 60, "the main menu");
        typeof(TileFiles).GetMethod("Use", Any)!.Invoke(null, [copy]);
        if (!Path.GetFullPath(TileFiles.RouteFolder).Equals(Path.GetFullPath(copy), StringComparison.OrdinalIgnoreCase))
        {
            run.Fail($"The route's {TileFiles.RouteFolder}");
            yield break;
        }

        // (What a run that failed left in the copy.)
        foreach (var file in Directory.GetFiles(copy, "Tile_*.xml", SearchOption.AllDirectories).Where(f => Path.GetFileName(Path.GetDirectoryName(f)) is "Walls" or "Outlines"))
            File.Delete(file);
        Game.Instance.Push(new EditorScreen());
        yield return Step.Until(() => Game.Instance.Top is EditorScreen, 10, "the editor");
        var editor = (EditorScreen)Game.Instance.Top!;
        var world = Peek.Field<RouteWorld>(editor, "_world");
        yield return Step.For(1.0);
        if (!Peek.Field<bool>(editor, "_world3D"))
            typeof(EditorScreen).GetMethod("SetWorld3D", Any)!.Invoke(editor, [true]);
        yield return Step.Until(() => world.Terrain is not null, 240, "the editor's 3D view");
        var source = world.Terrain!.Source;
        var camera = Peek.Field<Camera>(editor, "_camera");
        var fly = Peek.Field<FlyCamera>(editor, "_fly");

        // (The middle bridge of three; along the track, and out along the road under it.)
        (double X, double Z) a = (1024584.940, -445356.342), b = (1024596.389, -445301.631);
        var length = Math.Sqrt(Math.Pow(b.X - a.X, 2) + Math.Pow(b.Z - a.Z, 2));
        (double X, double Z) along = ((b.X - a.X) / length, (b.Z - a.Z) / length), outward = (-along.Z, along.X);
        (double X, double Z) At(double s, double u) => ((a.X + b.X) / 2 + along.X * s + outward.X * u, (a.Z + b.Z) / 2 + along.Z * s + outward.Z * u);
        float Ground((double X, double Z) p) => source.FromRoute(p) is var w ? source.UnwalledHeightAt(w.X, w.Z) : 0f;

        IEnumerable<Step> Look(string name, (double X, double Z) from, double up, (double X, double Z) to, double toUp)
        {
            var (f, t) = (source.FromRoute(from), source.FromRoute(to));
            (camera.X, camera.Y, camera.Z) = (f.X, source.HeightAt(f.X, f.Z) + up, f.Z);
            var (dx, dz) = (t.X - f.X, t.Z - f.Z);
            var pitch = Math.Atan2(source.HeightAt(t.X, t.Z) + toUp - camera.Y, Math.Sqrt(dx * dx + dz * dz));
            fly.Look(MathF.Atan2((float)dx, (float)-dz), (float)pitch, 1f, fly.Speed);
            fly.Stop();
            yield return Step.For(1.0);
            yield return Step.Until(() => world.Ready, 240, "the ground there");
            yield return Step.For(3.0);
            run.Shot(name);
        }

        float Under((double X, double Z) p) => source.FromRoute(p) is var w ? source.HeightAt(w.X, w.Z) : 0f;
        IEnumerable<Step> Settled()
        {
            yield return Step.For(1.0);
            yield return Step.Until(() => world.Ready, 120, "the ground built again");
            yield return Step.For(1.5);
        }

        double GroundOf((double X, double Z) p) => Under(p);
        var begin = typeof(EditorScreen).GetMethod("BeginChange", Any)!;
        var end = typeof(EditorScreen).GetMethod("EndChange", Any)!;
        var half = length / 2 + 0.5;

        // How long till the ground's shaped, and the nearest tile's of it.
        IEnumerable<Step> Bedded(string what)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var due = Peek.Field<HashSet<Tile>>(world, "_trackbedDue");
            var first = 0.0;
            yield return Step.For(0.15);
            while (watch.Elapsed.TotalSeconds < 15 && (due.Count > 0 || Peek.Field<object?>(world, "_trackbedWork") is not null))
            {
                if (first == 0.0 && due.Count is > 0 and < 8)
                    first = watch.Elapsed.TotalSeconds;
                yield return Step.For(0.02);
            }

            run.Note($"      {what}: {first:0.00} s to the first tiles, {watch.Elapsed.TotalSeconds:0.00} s to them all");
        }

        ((System.Collections.IDictionary)typeof(RouteWorld).GetField("_trackbedBuilt", Any)!.GetValue(world)!).Clear();
        world.TrackbedDue([Tiles.Under(At(0, 0))]);
        foreach (var step in Bedded("nothing changed, all worked out again"))
            yield return step;

        // A wall from well either side, along one end; the bridge up to it.
        foreach (var step in Look("0-before", At(0, 60), 12, At(0, 0), 5))
            yield return step;
        begin.Invoke(editor, null);
        world.Walls.Add(new WallLook([At(half, -14), At(half, 24)], true));
        end.Invoke(editor, null);
        var wall = world.Walls.Walls.Values.Single();
        foreach (var step in Bedded("the wall"))
            yield return step;
        foreach (var step in Settled())
            yield return step;
        (double X, double Z)[] corners = [At(-half, -6), At(half, -6), At(half, 11), At(-half, 11)];
        begin.Invoke(editor, null);
        var first = world.Outlines.Add(world.Track.OutlineLook(corners, [.. corners.Select(GroundOf)]));
        end.Invoke(editor, null);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        yield return Step.Until(() => world.Decks.ContainsKey(first.Id) && Peek.Field<HashSet<int>>(world, "_deckMeshDue").Count == 0, 20, "the bridge built");
        run.Note($"      built {clock.Elapsed.TotalMilliseconds:0} ms after it was laid");
        foreach (var step in Bedded("the first bridge"))
            yield return step;
        foreach (var step in Settled())
            yield return step;
        var deck = world.Decks[first.Id];
        run.Note($"      wall high on its {(wall.Look.HighLeft ? "left" : "right")}, piers at {string.Join(" ", deck.Piers.Select(p => $"{p:0.00}"))}");
        run.Check(deck.Abutments.Length == 3, $"{deck.Abutments.Length} walls of its own: an abutment and its wing walls at the end without one");
        run.Check(Math.Abs(Under(At(half + 0.6, 0)) - deck.Height(At(half, 0).X, At(half, 0).Z)) < 0.15, $"behind the wall the ground's {Under(At(half + 0.6, 0)) - deck.Height(At(half, 0).X, At(half, 0).Z):0.00} m from the deck");
        foreach (var step in Look("1-wall-side", At(0, 60), 12, At(half - 10, 8), 5))
            yield return step;
        foreach (var step in Look("2-wall-under", At(half - 16, 24), 2, At(half, 6), 5))
            yield return step;
        foreach (var step in Look("3-wall-over", At(half + 14, 24), 6, At(half - 4, 8), 0))
            yield return step;

        // One with no track, its corners a kinked five, over the same road further out.
        (double X, double Z)[] five = [At(-26, 45), At(44, 45), At(50, 52), At(44, 57), At(-26, 53)];
        begin.Invoke(editor, null);
        var second = world.Outlines.Add(world.Track.OutlineLook(five, [.. five.Select(GroundOf)]));
        end.Invoke(editor, null);
        foreach (var step in Bedded("the second bridge"))
            yield return step;
        foreach (var step in Settled())
            yield return step;
        var plain = world.Decks[second.Id];
        run.Note($"      no track: ends {string.Concat(second.Look.Ends.Select(e => e ? 1 : 0))}, heights {string.Join(" ", second.Look.Heights.Select(v => $"{v:0.0}"))}, {plain.Tracks.Length} tracks, {plain.Girders.Length} girders, piers at {string.Join(" ", plain.Piers.Select(p => $"{p:0.00}"))}");
        var up = Enumerable.Range(-52, 105).SelectMany(k => new[] { 47.0, 50.0, 52.0 }.Select(u => At(k * 0.5, u))).Where(p => plain.Contains(p) && Outline.Nearest(plain.Ring, p).Distance > 1.5)
            .Max(p => Under(p) - plain.Height(p.X, p.Z));
        run.Check(up < -1.0, $"the ground's no higher than {up:0.00} m over its deck anywhere under it");
        run.Check(five.Zip(second.Look.Heights).All(p => Math.Abs(plain.Height(p.First.X, p.First.Z) - p.Second) < 0.01), "its deck's level with its corners");
        foreach (var step in Look("4-plain-side", At(0, 105), 12, At(0, 50), 5))
            yield return step;
        foreach (var step in Look("5-plain-end", At(44, 60), 5, At(20, 52), 0))
            yield return step;
        foreach (var step in Look("6-plain-over", At(-20, 80), 30, At(0, 50), 5))
            yield return step;

        var undo = typeof(EditorScreen).GetMethod("Undo", Any)!;
        for (var k = 0; k < 3; k++)
            undo.Invoke(editor, null);
        foreach (var step in Settled())
            yield return step;
        run.Check(world.Outlines.Items.Count == 0 && world.Walls.Walls.Count == 0 && world.Decks.Count == 0, "all undone");
        foreach (var step in Look("7-undone", At(0, 60), 12, At(0, 0), 5))
            yield return step;
    }
}
