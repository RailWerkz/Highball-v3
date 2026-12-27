using System.Reflection;
using Brutal.Numerics;
using Highball.App;
using Highball.Editor;
using Highball.Screens;
using Highball.World;

namespace Highball.Tests;

/// Bridges laid by outline as plate girders and as trusses on a copy of a route (HIGHBALL_TEST_ROUTE; never the route itself): under the
/// tracks over a road, and slanted with a bent side and no track; each built, shot, saved and undone.
public sealed class OutlineTypes : ITest
{
    public string Name => "outline-types";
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

        IEnumerable<Step> Built(int id, string what)
        {
            yield return Step.Until(() => world.Decks.ContainsKey(id) && Peek.Field<HashSet<int>>(world, "_deckMeshDue").Count == 0, 20, "the bridge built");
            yield return Step.For(0.3);
            foreach (var step in Settled())
                yield return step;
            var deck = world.Decks[id];
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var mesh = new MeshBuilder((0.0, 0.0));
            BridgeMeshes.OutlineBridge(mesh, deck, GroundOf);
            run.Note($"      {what}: {deck.Type}, {deck.Length:0.0} m, piers at {string.Join(" ", deck.Piers.Select(p => $"{p:0.00}"))}, laid out in {clock.Elapsed.TotalMilliseconds:0} ms");
        }

        (double X, double Z)[] corners = [At(-half, -6), At(half, -6), At(half, 11), At(-half, 11)];
        // (Slanted, one side bent.)
        (double X, double Z)[] slanted = [At(-30, 45), At(36, 45), At(44, 53), At(8, 56), At(-22, 53)];
        begin.Invoke(editor, null);
        var first = world.Outlines.Add(world.Track.OutlineLook(corners, [.. corners.Select(GroundOf)]) with { Type = BridgeType.PlateGirder });
        var second = world.Outlines.Add(world.Track.OutlineLook(slanted, [.. slanted.Select(_ => GroundOf(At(-30, 45)))]) with { Ends = [false, true, false, false, true], Type = BridgeType.PlateGirder });
        end.Invoke(editor, null);
        foreach (var (type, name) in new[] { (BridgeType.PlateGirder, "plate"), (BridgeType.ThroughTruss, "truss") })
        {
            if (type != BridgeType.PlateGirder)
            {
                begin.Invoke(editor, null);
                foreach (var outline in new[] { first, second })
                    world.Outlines.Set(outline, outline.Look with { Type = type });
                end.Invoke(editor, null);
            }

            foreach (var (outline, what) in new[] { (first, "tracks"), (second, "slanted") })
            {
                foreach (var step in Built(outline.Id, $"{name} {what}"))
                    yield return step;
                run.Check(world.Decks[outline.Id].Type == type && world.Decks[outline.Id].Sided, $"{name} {what} built as one");
            }

            foreach (var step in Look($"{name}-side", At(-14, 42), 9, At(0, 8), 7))
                yield return step;
            foreach (var step in Look($"{name}-end", At(half + 16, 18), 6, At(half - 6, 6), 2))
                yield return step;
            foreach (var step in Look($"{name}-along", At(half + 14, 2), 3.5, At(0, 2), 9))
                yield return step;
            foreach (var step in Look($"{name}-under", At(-6, 22), 1.8, At(half - 4, 0), 7))
                yield return step;
            foreach (var step in Look($"{name}-slant-side", At(0, 95), 14, At(5, 50), 6))
                yield return step;
            foreach (var step in Look($"{name}-slant-over", At(-34, 74), 22, At(4, 50), 4))
                yield return step;
        }

        yield return Step.For(1.0);
        var saved = Directory.GetFiles(copy, "Tile_*.xml", SearchOption.AllDirectories).Where(f => Path.GetFileName(Path.GetDirectoryName(f)) == "Outlines").Select(File.ReadAllText);
        run.Check(string.Concat(saved).Split("Type=\"ThroughTruss\"").Length == 3, "the type's saved");

        var undo = typeof(EditorScreen).GetMethod("Undo", Any)!;
        for (var k = 0; k < 2; k++)
            undo.Invoke(editor, null);
        foreach (var step in Settled())
            yield return step;
        run.Check(world.Outlines.Items.Count == 0 && world.Decks.Count == 0, "all undone");
    }
}
