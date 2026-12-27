using System.Reflection;
using Brutal.Numerics;
using Highball.App;
using Highball.Editor;
using Highball.Screens;
using Highball.World;

namespace Highball.Tests;

/// A bridge laid by its outline with the mouse, its ground painted, shaped and undone, in the editor on a copy of a route
/// (HIGHBALL_TEST_ROUTE; never the route itself), in place of a bridge found there: each shot.
public sealed class OutlinesLook : ITest
{
    public string Name => "outlines-look";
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

        var tool = typeof(EditorScreen).GetMethod("SetTool", Any)!;
        tool.Invoke(editor, [Enum.Parse(tool.GetParameters()[0].ParameterType, "Structures")]);
        var page = typeof(EditorScreen).GetMethod("SetStructuresPage", Any)!;
        page.Invoke(editor, [Enum.Parse(page.GetParameters()[0].ParameterType, "Outlines")]);
        var verb = typeof(EditorScreen).GetMethod("SetVerb", Any)!;
        void Verb(string name) => verb.Invoke(editor, [Enum.Parse(verb.GetParameters()[0].ParameterType, name)]);
        var project = typeof(EditorScreen).GetMethod("Project", Any)!;
        void Point((double X, double Z) p, double? height = null, float dx = 0f, float dy = 0f)
        {
            var (min, max) = Peek.Field<(float2, float2)>(editor, "_viewport");
            var (x, z) = source.FromRoute(p);
            if (project.Invoke(editor, [(x, height ?? source.HeightAt(x, z), z), min, max - min]) is float2 at)
                Input.Point(at.X + dx, at.Y + dy);
        }

        IEnumerable<Step> Click((double X, double Z) p, double? height = null, float dx = 0f, float dy = 0f)
        {
            Point(p, height, dx, dy);
            yield return Step.For(0.2);
            Input.Click();
            yield return Step.For(0.5);
        }


        float Under((double X, double Z) p) => source.FromRoute(p) is var w ? source.HeightAt(w.X, w.Z) : 0f;
        IEnumerable<Step> Settled()
        {
            yield return Step.For(1.0);
            yield return Step.Until(() => world.Ready, 120, "the ground built again");
            yield return Step.For(1.5);
        }

        var half = length / 2 + 0.5;
        var corners = new[] { At(-half, -6), At(half, -6), At(half + 3, 11), At(-half, 11) };
        foreach (var step in Look("0-before", At(0, 60), 12, At(0, 0), 5))
            yield return step;
        foreach (var step in Look("1-aim", At(-20, -45), 60, At(0, 0), 5))
            yield return step;
        run.Note($"      ground at the corners {string.Join(" ", corners.Select(c => $"{Under(c):0.00}"))}, in the middle {Under(At(0, 0)):0.00}");
        var before = Enumerable.Range(-30, 61).Select(s => Under(At(s, 12))).ToArray();
        Input.Front();
        var level = Peek.Field<double>(editor, "_outlineLevel");
        for (var k = 0; k < corners.Length; k++)
        {
            foreach (var step in Click(corners[k], k == 0 ? null : level))
                yield return step;
            level = Peek.Field<double>(editor, "_outlineLevel");
            // (Turned out of the straight line of a double click.)
        }

        run.Shot("2-laying");
        var laid = System.Diagnostics.Stopwatch.StartNew();
        Input.Press(Brutal.ImGuiApi.ImGuiKey.Enter);
        yield return Step.For(0.5);
        run.Check(world.Outlines.Items.Count == 1, $"{world.Outlines.Items.Count} outline laid by clicks and Enter");
        if (world.Outlines.Items.Count != 1)
            yield break;
        foreach (var step in Settled())
            yield return step;
        BridgeOutline Laid() => world.Outlines.Items.Values.Single();
        OutlineDeck Deck() => world.Decks[Laid().Id];
        var worst = Laid().Look.Corners.Zip(corners).Max(p => Math.Abs(p.First.X - p.Second.X) + Math.Abs(p.First.Z - p.Second.Z));
        run.Check(worst < 0.6, $"its corners {worst:0.00} m from where they were clicked");
        run.Check(string.Concat(Laid().Look.Ends.Select(e => e ? 1 : 0)) == "0101", $"its ends {string.Concat(Laid().Look.Ends.Select(e => e ? 1 : 0))}, meant 0101");
        run.Note($"      {Deck().Tracks.Length} tracks, {Deck().Girders.Length} girders, {Deck().Length:0.0} m, piers at {string.Join(" ", Deck().Piers.Select(p => $"{p:0.00}"))}, {Deck().Abutments.Length} walls of its own");
        run.Note($"      deck {string.Join(" ", Enumerable.Range(-6, 13).Select(k => $"{Deck().Height(At(k * 5, 0).X, At(k * 5, 0).Z):0.00}"))}");
        run.Note("      beneath (each half metre along, by share across): " + string.Join(" / ", new[] { 0.0, 0.5, 1.0 }.Select(w => string.Concat(Enumerable.Range(0, 60).Select(k =>
            Deck().Between(w, k / 59.0) is var p && world.Track.RoundDeck(Laid().Look.Corners).Beneath(p, Deck().Height(p.X, p.Z), 1.0) ? 'x' : '.')))));
        run.Note($"      ground {string.Join(" ", Enumerable.Range(-8, 17).Select(k => $"{Under(At(k * 5, 0)):0.00}"))}");
        var most = Enumerable.Range(-55, 111).SelectMany(k => new[] { -5.0, 0.0, 5.0, 9.0 }.Select(u => At(k * 0.5, u))).Where(p => Deck().Contains(p) && Outline.Nearest(Deck().Ring, p).Distance > 1.5)
            .Max(p => Under(p) - Deck().Height(p.X, p.Z));
        run.Check(most < -1.0, $"the ground's no higher than {most:0.00} m over the deck anywhere under it");
        foreach (var (s, name) in new[] { (-half - 0.6, "one end"), (half + 2.2, "the other") })
            run.Check(Math.Abs(Under(At(s, 0)) - Deck().Height(At(s, 0).X, At(s, 0).Z)) < 0.15, $"behind {name} the ground's {Under(At(s, 0)) - Deck().Height(At(s, 0).X, At(s, 0).Z):0.00} m from the deck's height");

        IEnumerable<Step> Round(string name)
        {
            foreach (var step in Look($"{name}-side", At(0, 60), 12, At(0, 0), 5))
                yield return step;
            foreach (var step in Look($"{name}-low", At(12, 28), 2, At(-10, 0), 5))
                yield return step;
            foreach (var step in Look($"{name}-end", At(half + 16, 16), 5, At(half, 0), 0))
                yield return step;
            foreach (var step in Look($"{name}-under", At(-8, 14), 1.7, At(half, 0), 4))
                yield return step;
            foreach (var step in Look($"{name}-over", At(-half - 14, 0), 9, At(0, 0), 5))
                yield return step;
        }

        page.Invoke(editor, [Enum.Parse(page.GetParameters()[0].ParameterType, "Bridges")]);
        tool.Invoke(editor, [Enum.Parse(tool.GetParameters()[0].ParameterType, "Look")]);
        foreach (var step in Round("3"))
            yield return step;

        // Painted: grass, half way along its deck and on to the ground at its end.
        tool.Invoke(editor, [Enum.Parse(tool.GetParameters()[0].ParameterType, "Cover")]);
        void Put(string field, object value) => typeof(EditorScreen).GetField(field, Any)!.SetValue(editor, value);
        Put("_coverSize", 9f);
        Put("_coverStrength", 1f);
        Put("_coverPaint", true);
        // (The editor remembers the layer last painted.)
        Put("_coverLayer", Enum.Parse(typeof(EditorScreen).GetField("_coverLayer", Any)!.FieldType, "Ground"));
        foreach (var step in Look("4-aim", At(half + 5, 40), 35, At(half - 6, 4), 5))
            yield return step;
        Put("_groundMaterial", "Grass");
        var top = Deck().Height(corners[1].X, corners[1].Z);
        Input.Front();
        Point(At(half - 20, 9), top);
        yield return Step.For(0.3);
        Input.Down();
        for (var s = half - 20; s < half + 16; s += 1.0)
        {
            Point(At(s, 9), top);
            yield return Step.For(0.06);
        }

        Input.Up();
        yield return Step.For(0.7);
        run.Shot("5-painted");
        var paint = Laid().Look.Paint;
        var spot = At(half - 12, 9);
        run.Check(paint?.At((int)Math.Round(spot.X), (int)Math.Round(spot.Z)).Total > 200, $"the deck's painted {paint?.At((int)Math.Round(spot.X), (int)Math.Round(spot.Z)).Total}");
        tool.Invoke(editor, [Enum.Parse(tool.GetParameters()[0].ParameterType, "Look")]);
        foreach (var step in Look("6-painted-low", At(half + 14, 14), 4, At(half - 10, 6), 6))
            yield return step;

        // Read back from its file as it was laid.
        var again = new OutlineNetwork(copy, world.Regions);
        yield return Step.For(1.0);
        again.Open();
        again.EnsureLoaded(Laid().Tile);
        var read = again.Items.Values.SingleOrDefault()?.Look;
        run.Check(read is not null && read.Corners.SequenceEqual(Laid().Look.Corners) && read.Ends.SequenceEqual(Laid().Look.Ends) &&
            (read.Paint?.Cells.AsSpan().SequenceEqual(Laid().Look.Paint!.Cells) ?? false), "its file reads back the same, paint and all");

        // An edge clicked turns from a side to an end and back.
        tool.Invoke(editor, [Enum.Parse(tool.GetParameters()[0].ParameterType, "Structures")]);
        Verb("Move");
        foreach (var step in Look("7-aim", At(-20, -45), 60, At(0, 0), 5))
            yield return step;
        Input.Front();
        (double X, double Z) Mid(int k) => ((corners[k].X + corners[(k + 1) % 4].X) / 2, (corners[k].Z + corners[(k + 1) % 4].Z) / 2);
        foreach (var step in Click(At(-6, 9), Deck().Height(At(-6, 9).X, At(-6, 9).Z)))
            yield return step;
        run.Check(Peek.Field<int?>(editor, "_outlinePicked") is not null, "a click on its deck picks it");
        run.Shot("8-picked");
        foreach (var expected in new[] { "1101", "0101" })
        {
            foreach (var step in Click(Mid(0), Deck().Height(Mid(0).X, Mid(0).Z)))
                yield return step;
            run.Check(string.Concat(Laid().Look.Ends.Select(e => e ? 1 : 0)) == expected, $"a click on a side: ends {string.Concat(Laid().Look.Ends.Select(e => e ? 1 : 0))}, meant {expected}");
        }

        // A corner dragged: nothing built till it's let go.
        var stamp = Deck().Stamp;
        var held = Laid().Look.Corners[0];
        Point(held, Deck().Height(held.X, held.Z));
        yield return Step.For(0.3);
        Input.Down();
        yield return Step.For(0.2);
        var wanted = At(-half - 3, -8);
        Point(((held.X + wanted.X) / 2, (held.Z + wanted.Z) / 2), Deck().Height(held.X, held.Z));
        yield return Step.For(0.3);
        Point(wanted, Deck().Height(held.X, held.Z));
        yield return Step.For(0.4);
        run.Check(Deck().Stamp == stamp, "nothing's built again while a corner's dragged");
        run.Shot("9-dragging");
        Input.Up();
        yield return Step.For(0.5);
        var off = Math.Abs(Laid().Look.Corners[0].X - wanted.X) + Math.Abs(Laid().Look.Corners[0].Z - wanted.Z);
        run.Check(off < 1.0, $"the corner {off:0.00} m from where it was dropped");
        foreach (var step in Settled())
            yield return step;
        foreach (var step in Round("10"))
            yield return step;

        // All of it undone: the found bridge back, the ground as it was; then laid again by redo, and undone.
        var undo = typeof(EditorScreen).GetMethod("Undo", Any)!;
        var redo = typeof(EditorScreen).GetMethod("Redo", Any)!;
        var steps = 0;
        while (world.Outlines.Items.Count > 0 && steps++ < 12)
            undo.Invoke(editor, null);
        run.Check(world.Outlines.Items.Count == 0, $"undone in {steps} steps");
        foreach (var step in Settled())
            yield return step;
        var after = Enumerable.Range(-30, 61).Select(s => Under(At(s, 12))).ToArray();
        run.Check(before.Zip(after).Max(p => Math.Abs(p.First - p.Second)) < 0.01, $"the ground's {before.Zip(after).Max(p => Math.Abs(p.First - p.Second)):0.000} m from what it was");
        run.Check(world.Decks.Count == 0 && world.Track.Decks.Count == 0, "no deck left");
        foreach (var step in Look("11-undone", At(0, 60), 12, At(0, 0), 5))
            yield return step;
        for (var k = 0; k < steps; k++)
            redo.Invoke(editor, null);
        yield return Step.For(1.0);
        run.Check(world.Outlines.Items.Count == 1 && Laid().Look.Paint is not null, "laid again by redo, with its paint");
        while (world.Outlines.Items.Count > 0 && steps-- > 0)
            undo.Invoke(editor, null);
        yield return Step.For(1.5);
    }
}
