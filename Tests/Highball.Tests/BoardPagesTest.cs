using System.Reflection;
using Brutal.Numerics;
using Brutal.ImGuiApi;
using Highball.App;
using Highball.Editor;
using Highball.Screens;
using Highball.World;
using static RailWerkz.UI.Style;

namespace Highball.Tests;

/// The board's pages drawn by hand: in the editor's Board tool a page drafted from the Saginaw Subdivision (as its Draft button does),
/// saved and read back; its signal clicked and a track dragged with the mouse on the page, moved on its grid and saved; Ctrl+Z puts it
/// back. Then the game's board (F3) shows that page. The route's own pages (if it had any) are put back after, whatever happens.
public sealed class BoardPagesTest : ITest
{
    public string Name => "boardpages";
    public TimeSpan Longest => TimeSpan.FromMinutes(12);

    private const string Line = "Saginaw Subdivision";

    public IEnumerable<Step> Run(Run run)
    {
        using (new BoardFiles())
            foreach (var step in Steps(run))
                yield return step;
        run.Note("      The route's pages and subdivisions put back as they were");
    }

    /// The frame a press last sounded (Sfx).
    private static int Sounded => (int)typeof(RailWerkz.UI.Sfx).GetField("_pressedFrame", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;

    private static readonly BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

    private IEnumerable<Step> Steps(Run run)
    {
        yield return Step.Until(() => Game.Instance?.Top is MainMenuScreen, 60, "the main menu");
        Game.Instance.Push(new EditorScreen());
        yield return Step.Until(() => Game.Instance.Top is EditorScreen, 10, "the editor");
        var editor = (EditorScreen)Game.Instance.Top!;
        var world = Peek.Field<RouteWorld>(editor, "_world");
        // (Left in 2D last time: the 3D button.)
        yield return Step.For(1.0);
        if (!Peek.Field<bool>(editor, "_world3D"))
            typeof(EditorScreen).GetMethod("SetWorld3D", Any)!.Invoke(editor, [true]);
        yield return Step.Until(() => world.Terrain is not null, 240, "the editor's 3D view");
        Input.Front();
        var source = world.Terrain!.Source;
        var camera = Peek.Field<Camera>(editor, "_camera");
        var middle = source.FromRoute((1027500.0, -440800.0));
        (camera.X, camera.Y, camera.Z) = (middle.X, 1500.0, middle.Z);
        Peek.Field<FlyCamera>(editor, "_fly").Stop();
        yield return Step.Until(() => world.Ready && world.Track.Signals.ContainsKey(192), 240, "the route round CP 137 to be read in");

        // (The Board tool on, as its button on the rail does.)
        var tool = typeof(EditorScreen).GetField("_tool", Any)!;
        tool.SetValue(editor, Enum.Parse(tool.FieldType, "Board"));
        yield return Step.Until(() => Peek.Field<Task?>(editor, "_boardCopy") is { IsCompleted: true }, 180, "the route read whole for drafts");
        var task = Peek.Field<Task>(editor, "_boardCopy");
        var (copy, layout) = ((TrackNetwork, BoardLayout))task.GetType().GetProperty("Result")!.GetValue(task)!;

        // (With no page yet, the board's background clicked: no sound. A button clicked: one.)
        var (min, max) = Peek.Field<(float2, float2)>(editor, "_viewport");
        Peek.Field<List<BoardPage>?>(editor, "_boardPages")?.Clear();
        yield return Step.For(1.0);
        Input.Point(min.X + S(300f), max.Y - S(80f));
        yield return Step.For(0.5);
        var heard = Sounded;
        Input.Click();
        yield return Step.For(0.5);
        run.Check(Sounded == heard, "The background clicked with no page makes no sound");

        // (Drafted as the Draft page button does: the subdivision's page added as one change, saved.)
        // (The subdivision filled in, as its boxes do (test values: the route's own put back after); then drafted with them.)
        var fill = typeof(EditorScreen).GetMethod("ChangeSubdivision", Any)!;
        fill.Invoke(editor, [new SubdivisionInfo(Line, "Test Railroad", "Test Division", "TS")]);
        var table = Subdivisions.Load(TileFiles.RouteFolder);
        run.Check(table.TryGetValue(Line, out var info) && info is { Railroad: "Test Railroad", Division: "Test Division", Prefix: "TS" },
            "The subdivision's railroad, division and milepost letters saved and read back");
        run.Check(layout.Lines.Any(l => l.Name == Line), $"A page for each subdivision: {string.Join(", ", layout.Lines.Select(l => l.Name))}");
        var whole = Line;
        var drafted = layout.Pages(copy, whole, table);
        var mileposts = drafted.SelectMany(p => p.Items).Where(i => i is { Kind: BoardItemKind.Label, Style: BoardLabelStyle.Milepost }).Select(i => i.Text).ToList();
        run.Check(mileposts.Exists(m => m.StartsWith("TS ")), $"Mileposts carry its letters: {string.Join(", ", mileposts)}");
        run.Check(drafted.All(p => p.Subdivision == Line), "The drafted page is filed under its subdivision");
        var bars = drafted[0].Items.Where(i => i.Kind == BoardItemKind.Track).ToList();
        var split = 0;
        for (var a = 0; a < bars.Count; a++)
            for (var b = a + 1; b < bars.Count; b++)
                if (copy.CircuitOf(copy.Segments[bars[a].Segments[0]]).Key == copy.CircuitOf(copy.Segments[bars[b].Segments[0]]).Key && bars[a].Y0 == bars[a].Y1 && bars[b].Y0 == bars[b].Y1 &&
                    bars[a].Junction < 0 && bars[b].Junction < 0 && bars[a].Y0 == bars[b].Y0 && Math.Max(bars[a].X0, bars[b].X0) <= Math.Min(bars[a].X1, bars[b].X1))
                {
                    split++;
                    run.Note($"        split: {bars[a].X0}..{bars[a].X1} and {bars[b].X0}..{bars[b].X1} at {bars[a].Y0}");
                }

        run.Check(split == 0, $"Each circuit's straight run is one piece ({bars.Count} pieces of track, {split} still split)");
        run.Check(bars.All(b => b.X0 * 4f % 1f == 0f && b.Y0 * 4f % 1f == 0f && b.X1 * 4f % 1f == 0f && b.Y1 * 4f % 1f == 0f), "All of it on the grid");
        var lineMarks = layout.Switches.Where(m => drafted[0].Items.Any(i => i.Segments.Intersect(m.Ways.Select(w => w.Segment)).Any())).Select(m => m.Junction).ToHashSet();
        foreach (var j in lineMarks.Where(j => !bars.Exists(b => b.Junction == j)))
            foreach (var m in layout.Switches.Where(m => m.Junction == j))
                run.Note($"        no way shown for switch {j} at {m.X:0.##},{m.Lane}: {string.Join("; ", m.Ways.Select(w => $"{w.Segment} {copy.Segments[w.Segment].TrackType} route {w.Route} {string.Join(" ", layout.BySegment.TryGetValue(w.Segment, out var pc) ? pc.Points.Select(q => $"({q.X:0.##},{q.Y:0.##})") : [])}"))}");
        run.Check(drafted.Count == 1 && drafted[0].Items.Count > 0, $"A page drafted from the {Line}: {drafted.FirstOrDefault()?.Items.Count ?? 0} items");
        var change = typeof(EditorScreen).GetMethod("ChangeBoard", Any)!;
        change.Invoke(editor, [(Action<List<BoardPage>>)(p => p.AddRange(drafted)), null]);
        var pages = Peek.Field<List<BoardPage>>(editor, "_boardPages");
        Peek.Set(editor, "_boardPage", pages.Count - 1);
        var page = pages[^1];
        var saved = BoardPages.Load(TileFiles.RouteFolder);
        run.Check(saved.Count == pages.Count && saved[^1].Items.Count == page.Items.Count && saved[^1].Name == drafted[0].Name,
            $"Saved and read back: {saved.Count} page(s), {saved.LastOrDefault()?.Items.Count ?? 0} items, \"{saved.LastOrDefault()?.Name}\"");
        run.Check(saved[^1].Items.Zip(page.Items).All(z => z.First.Kind == z.Second.Kind && z.First.Segments.SequenceEqual(z.Second.Segments) &&
                                                           Math.Abs(z.First.X0 - z.Second.X0) < 0.01f && z.First.Signal == z.Second.Signal),
            "Every item read back as it was written");
        yield return Step.For(2.0);
        run.Shot("editor-page");

        // (On the page with the mouse: where its grid is on screen, from the page window's place (the editor puts it there; no layout's kept).)
        var view = Peek.Field<BoardView>(editor, "_boardView");
        var style = ImGui.GetStyle();
        // (The window in the middle of the view, as big as the page in it and what's round that.)
        var canvas = Peek.Field<float2>(editor, "_boardArea");
        var (wide, tall) = (Math.Min(S(1210f), max.X - min.X - S(16f)), Math.Min(S(720f), max.Y - min.Y - S(16f)));
        var side = new float2(min.X + (max.X - min.X - wide) * 0.5f + style.WindowPadding.X, (min.Y + max.Y + tall) * 0.5f - style.WindowPadding.Y - canvas.Y);
        var origin = side;
        var column = origin.X + canvas.X;
        // (A signal clicked: picked.)
        bool OnScreen(float x, float y) => BoardCanvas.ToScreen(view, origin, x, y) is var q && q.Y > origin.Y + S(10f) && q.Y < max.Y - S(30f) &&
                                           q.X > origin.X + S(20f) && q.X < column - S(40f);
        // (Its background clicked: no sound.)
        var empty = new float2(origin.X + S(60f), origin.Y + canvas.Y - S(40f));
        Input.Point(empty.X, empty.Y);
        yield return Step.For(0.4);
        heard = Sounded;
        Input.Click();
        yield return Step.For(0.5);
        run.Check(Sounded == heard, "The page's background clicked makes no sound");
        Input.Point(origin.X + S(30f), origin.Y - S(16f));
        yield return Step.For(0.4);
        Input.Click();
        yield return Step.For(0.5);
        run.Check(Sounded > heard, "A button clicked still does");
        Input.Ctrl(ImGuiKey.Z);
        yield return Step.For(0.5);
        Peek.Set(editor, "_boardPage", 0);
        page = Peek.Field<List<BoardPage>>(editor, "_boardPages")[^1];
        yield return Step.For(1.0);
        var signalAt = page.Items.FindIndex(i => i.Kind == BoardItemKind.Signal && OnScreen(i.X0, i.Y0));
        if (signalAt >= 0)
        {
            var s = page.Items[signalAt];
            var head = BoardCanvas.ToScreen(view, origin, s.X0, s.Y0) + new float2((s.Flip ? -1f : 1f) * BoardCanvas.Unit(view) * 0.32f, 0f);
            Input.Point(head.X, head.Y);
            yield return Step.For(0.3);
            Input.Click();
            yield return Step.For(0.5);
        }

        run.Check(signalAt >= 0 && Peek.Field<int>(editor, "_boardItem") == signalAt, $"A signal clicked on the page is picked (item {Peek.Field<int>(editor, "_boardItem")}, wanted {signalAt})");

        // (A plain track dragged two squares right: moved on the grid, saved; Ctrl+Z puts it back.)
        var trackAt = page.Items.FindIndex(i => i.Kind == BoardItemKind.Track && i.Junction < 0 && Math.Abs(i.X1 - i.X0) >= 1f && i.Y0 == i.Y1 &&
                                               OnScreen(i.X0, i.Y0) && OnScreen(i.X1 + 2f, i.Y1));
        run.Check(trackAt >= 0, "A plain track on screen to drag");
        if (trackAt < 0)
            yield break;
        var was = page.Items[trackAt];
        var from = BoardCanvas.ToScreen(view, origin, (was.X0 + was.X1) * 0.5f, was.Y0);
        Input.Point(from.X, from.Y);
        yield return Step.For(0.3);
        Input.Down();
        yield return Step.For(0.3);
        var unit = BoardCanvas.Unit(view);
        for (var k = 1; k <= 8; k++)
        {
            Input.Point(from.X + unit * 2f * k / 8f, from.Y);
            yield return Step.For(0.05);
        }

        yield return Step.For(0.3);
        Input.Up();
        yield return Step.For(0.5);
        var moved = Peek.Field<List<BoardPage>>(editor, "_boardPages")[^1].Items[trackAt];
        run.Check(Math.Abs(moved.X0 - (was.X0 + 2f)) < 0.01f && Math.Abs(moved.Y0 - was.Y0) < 0.01f,
            $"The track dragged two squares right: {was.X0:0.##},{was.Y0:0.##} to {moved.X0:0.##},{moved.Y0:0.##}");
        var after = Peek.Field<List<BoardPage>>(editor, "_boardPages")[^1].Items;
        run.Check(after.Any(i => i.Kind == BoardItemKind.Track && !ReferenceEquals(i, after[trackAt]) && ((Math.Abs(i.X1 - moved.X0) < 0.01f && Math.Abs(i.Y1 - moved.Y0) < 0.01f) ||
                                                                 (Math.Abs(i.X0 - moved.X1) < 0.01f && Math.Abs(i.Y0 - moved.Y1) < 0.01f))), "The track joined to it followed");
        var reread = BoardPages.Load(TileFiles.RouteFolder)[^1].Items[trackAt];
        run.Check(Math.Abs(reread.X0 - moved.X0) < 0.01f, "The move saved");
        // (The page opened in the Outliner, and its track.)
        var row = ImGui.GetFontSize() + S(6f);
        foreach (var n in (int[])[1, 2])
        {
            Input.Point(column + S(130f) - (n == 1 ? S(20f) : 0f), side.Y + S(36f) + row * (n + 0.5f));
            yield return Step.For(0.3);
            Input.Click();
            yield return Step.For(0.12);
            if (n == 1)
                Input.Click();
            yield return Step.For(0.5);
        }

        run.Shot("editor-moved");
        Input.Point(min.X + (max.X - min.X) * 0.5f, min.Y + S(60f));
        yield return Step.For(0.3);
        Input.Ctrl(ImGuiKey.Z);
        yield return Step.For(0.5);
        var undone = Peek.Field<List<BoardPage>>(editor, "_boardPages")[^1].Items[trackAt];
        run.Check(Math.Abs(undone.X0 - was.X0) < 0.01f, $"Ctrl+Z puts it back: {undone.X0:0.##}");
        run.Check(Math.Abs(BoardPages.Load(TileFiles.RouteFolder)[^1].Items[trackAt].X0 - was.X0) < 0.01f, "The undo saved");

        // (The page closed again in the Outliner.)
        Input.Point(column + S(110f), side.Y + S(36f) + row * 1.5f);
        yield return Step.For(0.5);
        Input.Click();
        yield return Step.For(0.12);
        Input.Click();
        yield return Step.For(0.5);

        // (Something dragged off the list onto the page; thrown away with Delete.)
        var listed = false;
        var listAt = new float2(column + S(110f), side.Y);
        for (var y = side.Y + S(40f); y < side.Y + (max.Y - side.Y) * 0.45f && !listed; y += S(8f))
        {
            listAt.Y = y;
            Input.Point(listAt.X, y);
            yield return Step.For(0.15);
            listed = typeof(EditorScreen).GetField("_boardHoverEntry", Any)!.GetValue(editor) is not null;
        }

        run.Check(listed, "The list of what's on no page has something in it");
        var count = Peek.Field<List<BoardPage>>(editor, "_boardPages")[^1].Items.Count;
        Input.Down();
        yield return Step.For(0.2);
        var spot = BoardCanvas.ToScreen(view, origin, MathF.Floor(view.Pan.X) + 6f, MathF.Floor(view.Pan.Y) + 2f);
        for (var k = 1; k <= 6; k++)
        {
            Input.Point(listAt.X + (spot.X - listAt.X) * k / 6f, listAt.Y + (spot.Y - listAt.Y) * k / 6f);
            yield return Step.For(0.08);
        }

        run.Shot("editor-carried");
        yield return Step.For(0.3);
        Input.Up();
        yield return Step.For(0.5);
        var placed = Peek.Field<List<BoardPage>>(editor, "_boardPages")[^1].Items.Count;
        run.Check(placed > count, $"Dragged from the list onto the page: {count} items, then {placed}");
        Input.Press(ImGuiKey.Delete);
        yield return Step.For(0.5);
        run.Check(Peek.Field<List<BoardPage>>(editor, "_boardPages")[^1].Items.Count == count, "Delete throws it away");

        // (The game's board shows the page.)
        Game.Instance.Pop();
        yield return Step.Until(() => Game.Instance.Top is MainMenuScreen, 30, "back to the main menu");
        yield return Step.For(2.0);
        Game.Instance.Push(new GameScreen(GameRole.Alone, TileFiles.Route));
        yield return Step.Until(() => Game.Instance.Top is GameScreen, 10, "the game screen");
        var screen = (GameScreen)Game.Instance.Top!;
        var game = Peek.Field<RouteWorld?>(screen, "_world")!;
        var loading = Peek.Field<LoadingScreen>(screen, "_loading");
        yield return Step.Until(() => game.Ready && !loading.Holding, 240, "the route to load");
        Input.Front();
        var board = Peek.Field<DispatchBoard>(screen, "_board");
        yield return Step.For(1.0);
        Input.Press(ImGuiKey.F3);
        yield return Step.Until(() => board.Shown, 5, "the board to open on F3");
        yield return Step.Until(() => board.Pages.Count > 0, 120, "the board's pages");
        run.Check(board.Pages.Any(p => p.Name == drafted[0].Name && p.Items.Count == page.Items.Count), $"The game's board shows the page drawn: {string.Join(", ", board.Pages.Select(p => $"{p.Name} ({p.Items.Count})"))}");
        var groups = Peek.Field<List<(string Heading, List<int> Pages)>>(board, "_regions");
        run.Check(groups.Any(g => g.Heading == "Test Railroad · Test Division" && g.Pages.Any(k => board.Pages[k].Name == drafted[0].Name)),
            $"Filed under its railroad and division: {string.Join(", ", groups.Select(g => $"{g.Heading} ({g.Pages.Count})"))}");
        yield return Step.For(2.0);
        var screenSize = ImGui.GetIO().DisplaySize;
        Input.Point(screenSize.X * 0.3f, screenSize.Y * 0.65f);
        yield return Step.For(0.4);
        heard = Sounded;
        Input.Click();
        yield return Step.For(0.4);
        Input.Down();
        yield return Step.For(0.2);
        Input.Point(screenSize.X * 0.35f, screenSize.Y * 0.6f);
        yield return Step.For(0.3);
        Input.Up();
        yield return Step.For(0.4);
        run.Check(Sounded == heard, "The board's background clicked and dragged in the game makes no sound");
        run.Shot("game-page");
        run.Pass("Board pages");
    }
}
