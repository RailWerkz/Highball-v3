using System.Reflection;
using Brutal.Numerics;
using Highball.App;
using Highball.Editor;
using Highball.Screens;
using Highball.World;

namespace Highball.Tests;

/// Retaining walls laid with the mouse, joined, dragged and finished in the editor on a copy of a route (HIGHBALL_TEST_ROUTE; never the route itself), either side of the
/// road under a bridge where the ground's half way up its cutting: each shot, then undone.
public sealed class WallsLook : ITest
{
    public string Name => "walls-look";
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

        // (Walls a run that failed left in the copy.)
        foreach (var file in Directory.GetFiles(copy, "Tile_*.xml", SearchOption.AllDirectories).Where(f => Path.GetFileName(Path.GetDirectoryName(f)) == "Walls"))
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

        foreach (var side in new[] { 1, -1 })
            foreach (var u in new[] { 14, 40 })
                run.Note($"      {side * u} m out: " + string.Join(" ", Enumerable.Range(-12, 25).Select(k => $"{Ground(At(k * 4, side * u)):0.0}")));
        foreach (var step in Look("0-before", At(0, 75), 14, At(0, 20), 0))
            yield return step;
        run.Note($"      now {string.Join(" ", Enumerable.Range(-12, 25).Select(k => $"{Ground(At(k * 4, 14)):0.0}"))}");

        // Where the ground's half way up, either way from its lowest, 12 to 42 m out.
        (double X, double Z)? Half(double u, int way)
        {
            var low = Enumerable.Range(-20, 41).MinBy(s => Ground(At(s, u)));
            var floor = Ground(At(low, u));
            var top = Enumerable.Range(0, 60).Max(n => Ground(At(low + way * n, u)));
            for (var n = 0.0; n < 60.0 && top - floor > 1.5; n += 0.25)
                if (Ground(At(low + way * n, u)) > (floor + top) / 2)
                    return At(low + way * n, u);
            return null;
        }

        var tool = typeof(EditorScreen).GetMethod("SetTool", Any)!;
        tool.Invoke(editor, [Enum.Parse(tool.GetParameters()[0].ParameterType, "Structures")]);
        var page = typeof(EditorScreen).GetMethod("SetStructuresPage", Any)!;
        page.Invoke(editor, [Enum.Parse(page.GetParameters()[0].ParameterType, "Walls")]);
        var verb = typeof(EditorScreen).GetMethod("SetVerb", Any)!;
        void Verb(string name) => verb.Invoke(editor, [Enum.Parse(verb.GetParameters()[0].ParameterType, name)]);
        var project = typeof(EditorScreen).GetMethod("Project", Any)!;
        void Point((double X, double Z) p, float dx = 0f, float dy = 0f)
        {
            var (min, max) = Peek.Field<(float2, float2)>(editor, "_viewport");
            var (x, z) = source.FromRoute(p);
            if (project.Invoke(editor, [(x, source.HeightAt(x, z) + 0.3, z), min, max - min]) is float2 at)
                Input.Point(at.X + dx, at.Y + dy);
        }

        IEnumerable<Step> Click((double X, double Z) p, float dx = 0f, float dy = 0f)
        {
            Point(p, dx, dy);
            yield return Step.For(0.2);
            Input.Click();
            yield return Step.For(0.5);
        }

        IEnumerable<RetainingWall> Walls() => world.Walls.Walls.Values.OrderBy(w => w.Id);

        // Laid with the mouse: one along the bank, then one on from its end and round a corner into the bank, thirty pixels' aim off.
        Input.Front();
        var line = new[] { 12.0, 20.0, 28.0 }.Select(u => Half(u, 1)!.Value).ToArray();
        foreach (var step in Look("1-aim", At(14, 26), 45, At(14.5, 24), 0))
            yield return step;
        foreach (var p in line)
            foreach (var step in Click(p))
                yield return step;
        Input.Press(Brutal.ImGuiApi.ImGuiKey.Enter);
        yield return Step.For(1.5);
        run.Check(Walls().Count() == 1 && Walls().First().Look.Points.Length == 3, $"{Walls().Count()} wall laid by clicks and Enter");
        var on = Half(36, 1)!.Value;
        foreach (var p in new[] { line[^1], on, (on.X + along.X * 7, on.Z + along.Z * 7) })
            foreach (var step in Click(p, p == line[^1] ? 9f : 0f, p == line[^1] ? 6f : 0f))
                yield return step;
        Input.Press(Brutal.ImGuiApi.ImGuiKey.Enter);
        yield return Step.For(1.5);
        run.Check(Walls().Count() == 2 && WallNetwork.Runs(Walls()).Count == 1, $"{Walls().Count()} walls, joined in {WallNetwork.Runs(Walls()).Count} run");
        foreach (var step in Look("2-joined", At(0, 50), 2, At(14, 26), 2))
            yield return step;

        // A point dragged with Move.
        foreach (var step in Look("3-aim", At(14, 26), 45, At(14.5, 24), 0))
            yield return step;
        Verb("Move");
        var first = Walls().First();
        var (was, version) = (first.Look.Points[1], world.Walls.Version);
        Point(was);
        yield return Step.For(0.3);
        Input.Down();
        yield return Step.For(0.3);
        (double X, double Z) target = (was.X + along.X * 3, was.Z + along.Z * 3);
        Point(((was.X + target.X) / 2, (was.Z + target.Z) / 2));
        yield return Step.For(0.3);
        Point(target);
        yield return Step.For(0.5);
        run.Check(world.Walls.Version == version, "nothing's built again while it's dragged");
        run.Shot("4-dragging");
        var (vmin, vmax) = Peek.Field<(float2, float2)>(editor, "_viewport");
        var (tx, tz) = source.FromRoute(target);
        var meant = project.Invoke(editor, [(tx, source.HeightAt(tx, tz) + 0.3, tz), vmin, vmax - vmin]) as float2?;
        run.Note($"      pointer {Brutal.ImGuiApi.ImGui.GetIO().MousePos}, meant {meant}, dragged to {Peek.Field<(double X, double Z)?>(editor, "_wallDragTo")} (meant {target})");
        Input.Up();
        yield return Step.For(1.5);
        var now = first.Look.Points[1];
        run.Check(Math.Sqrt(Math.Pow(now.X - target.X, 2) + Math.Pow(now.Z - target.Z, 2)) < 1.0, $"dragged {Math.Sqrt(Math.Pow(now.X - was.X, 2) + Math.Pow(now.Z - was.Z, 2)):0.0} m (3 meant)");

        // Its heights set, a railing; the next's thicker, of brick, with a parapet: as the Inspector does.
        var change = typeof(EditorScreen).GetMethod("ChangeWall", Any)!;
        var second = Walls().Last();
        change.Invoke(editor, [first, first.Look with { Tops = [.. Enumerable.Range(0, 3).Select(k => (double)world.WallHeights(first, k)!.Value.Top + (k == 1 ? 1.5 : 0.0))], Edge = WallEdge.Railing }]);
        change.Invoke(editor, [second, second.Look with { Thick = 0.8, Material = "BrickRed", Edge = WallEdge.Parapet }]);
        yield return Step.For(1.0);
        run.Check(world.WallHeights(first, 1) is { } h && Math.Abs(h.Top - first.Look.Tops![1]) < 0.05, "its top's where it's set");
        foreach (var step in Look("5-finished", At(0, 50), 2, At(14, 26), 2))
            yield return step;
        foreach (var step in Look("6-corner", At(6, 48), 3, At(18, 38), 2))
            yield return step;
        foreach (var step in Look("7-behind", At(40, 34), 9, At(16, 26), 0))
            yield return step;
        foreach (var step in Look("8-above", At(14, 26), 40, At(14.5, 24), 0))
            yield return step;

        var undo = typeof(EditorScreen).GetMethod("Undo", Any, [])!;
        for (var n = 0; n < 5; n++)
            undo.Invoke(editor, null);
        run.Check(world.Walls.Walls.Count == 0, "all five undone");
        yield return Step.For(1.0);
        Input.LetGo();
    }
}
