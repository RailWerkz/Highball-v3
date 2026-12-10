using Brutal.ImGuiApi;
using Brutal.Numerics;
using Highball.App;
using Highball.Screens;

namespace Highball.Tests;

/// A window (Keybinds, over the main menu) dragged by its title out of the game's window, the game's window moved, the window dragged
/// back in, and out again as the game quits.
public sealed class PopOutTest : ITest
{
    public string Name => "popout";
    public TimeSpan Longest => TimeSpan.FromMinutes(1.5);

    private sealed class Page : Screen
    {
        public readonly KeybindsWindow Keys = new();
        public float2 At, Size;
        public bool Out;

        public override bool IsOverlay => true;
        public override void Update(float dt) { }

        public override void Draw(ImDrawListPtr draw, float2 size)
        {
            Keys.Draw();
            ImGui.Begin("Keybinds");
            (At, Size, Out) = (ImGui.GetWindowPos(), ImGui.GetWindowSize(), ImGui.GetWindowViewport().ID != ImGui.GetMainViewport().ID);
            ImGui.End();
        }
    }

    public IEnumerable<Step> Run(Run run)
    {
        yield return Step.Until(() => Game.Instance?.Top is MainMenuScreen, 40, "the main menu");
        yield return Step.For(2.0);
        if (Environment.GetEnvironmentVariable("POPOUT_STAGE") == "0")
        {
            yield return Step.For(20.0);
            yield break;
        }

        Window.GetCursorPos(out var cursor);
        var main = Window.Find();
        // (A window of 1100 by 800 on the desktop, whatever the settings have.)
        Window.ShowWindow(main, 9);
        Window.SetWindowPos(main, 0, 150, 120, 1100, 800, 0x4);
        var page = new Page();
        page.Keys.Shown = true;
        Game.Instance.Push(page);
        Highball.Tests.Input.Front();
        yield return Step.For(1.0);
        var (client, width, height) = Window.Client(main);
        run.Note($"The game's window: {client.X}, {client.Y}, {width} x {height}; Keybinds at {page.At.X:0}, {page.At.Y:0}, {page.Size.X:0} x {page.Size.Y:0}");
        if (Environment.GetEnvironmentVariable("POPOUT_STAGE") == "1")
            yield break;
        run.Check(!page.Out && Window.FindOut() == 0, "It starts inside the game's window");
        run.Shot("1-in");

        foreach (var step in Drag(page, width + 200f, 200f))
            yield return step;
        var other = Window.FindOut();
        run.Check(page.Out && other != 0, "Dragged out, it's a window of its own");
        Window.GetWindowRect(other, out var rect);
        run.Note($"Keybinds at {page.At.X:0}, {page.At.Y:0}; its own window at {rect.Left}, {rect.Top}, {rect.Right - rect.Left} x {rect.Bottom - rect.Top}");
        run.Check(Math.Abs(rect.Left - client.X - page.At.X) < 2f && Math.Abs(rect.Top - client.Y - page.At.Y) < 2f && page.At.X > width, "It's where it was dragged to");
        run.Shot("2-out", other);
        run.Shot("2-game", main);

        // The pointer read in it, as in the game's window.
        Window.SetCursorPos((int)(client.X + page.At.X + page.Size.X * 0.5f), (int)(client.Y + page.At.Y + 12f));
        yield return Step.For(0.3);
        run.Check(ImGui.GetIO().WantCaptureMouse, "The pointer's read over it");

        Window.SetWindowPos(main, 0, 110, 90, 0, 0, 0x5);
        yield return Step.For(0.5);
        (client, _, _) = Window.Client(main);
        Window.GetWindowRect(other, out var now);
        run.Check(now.Left == rect.Left && now.Top == rect.Top, "The game's window moved, it stays where it was");
        run.Check(Math.Abs(now.Left - client.X - page.At.X) < 2f && Math.Abs(now.Top - client.Y - page.At.Y) < 2f, "and the game knows where it is");

        var began = Game.FrameStamp;
        var frames = 0;
        for (; frames < 120; frames++)
            yield return Step.Next;
        run.Note($"{(Game.FrameStamp - began) * 1000.0 / System.Diagnostics.Stopwatch.Frequency / frames:0.0} ms a frame with it out");

        foreach (var step in Drag(page, 60f, 60f))
            yield return step;
        run.Check(!page.Out && Window.FindOut() == 0, "Dragged back in, it's in the game's window again");
        run.Shot("3-back");

        if (Environment.GetEnvironmentVariable("POPOUT_QUIT_IN") is null)
        {
            foreach (var step in Drag(page, width + 150f, 150f))
                yield return step;
            run.Check(page.Out, "Out again, as the game quits");
        }

        Window.SetCursorPos(cursor.X, cursor.Y);
    }

    /// Dragged by its title to this place in the game's window (or out of it), with the mouse's own button (so Windows keeps the pointer
    /// with the window it's pressed in), and only where the pointer's over a window of the game's.
    private static IEnumerable<Step> Drag(Page page, float x, float y)
    {
        var (fromX, fromY) = (page.At.X, page.At.Y);
        var (at, _, _) = Window.Client(Window.Find());
        void Put(float px, float py) => Window.SetCursorPos((int)(at.X + px), (int)(at.Y + py));
        Highball.Tests.Input.Front();
        Put(fromX + 90f, fromY + 10f);
        yield return Step.For(0.4);
        if (!Window.OursUnder((int)(at.X + fromX + 90f), (int)(at.Y + fromY + 10f)))
            throw new InvalidOperationException("The pointer isn't over the game");
        Window.MouseEvent(2, 0, 0, 0, 0);
        yield return Step.For(0.2);
        for (var i = 1; i <= 30; i++)
        {
            Put(fromX + 90f + (x - fromX) * i / 30f, fromY + 10f + (y - fromY) * i / 30f);
            yield return Step.For(0.015);
        }

        yield return Step.For(0.5);
        Window.MouseEvent(4, 0, 0, 0, 0);
        yield return Step.For(0.5);
    }
}
