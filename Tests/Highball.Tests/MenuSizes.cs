using Brutal.ImGuiApi;
using Highball.App;
using Highball.Net;
using Highball.Screens;

namespace Highball.Tests;

/// The menus' pictures at 3440x1440 and 1920x1080, whatever the monitor (its own size, or none on): the game's window made that size,
/// past the screen's edges if it's smaller. By the keys only, so it needs neither the pointer nor the focus.
public sealed class MenuSizes : ITest
{
    public string Name => "menu-sizes";
    public TimeSpan Longest => TimeSpan.FromMinutes(5);

    public IEnumerable<Step> Run(Run run)
    {
        yield return Step.Until(() => Game.Instance?.Top is MainMenuScreen, 60, "the main menu");
        yield return Step.For(1.0);
        var main = Game.Instance.Top!;
        foreach (var (width, height) in new[] { (3440, 1440), (1920, 1080) })
        {
            // (Moved nowhere, brought in front of nothing.)
            Window.SetWindowPos(Window.Find(), 0, 0, 0, width, height, 0x14);
            yield return Step.For(2.0);
            var size = ImGui.GetIO().DisplaySize;
            if (!run.Check((int)size.X == width && (int)size.Y == height, $"Drawn at {width}x{height} ({size.X}x{size.Y})"))
                yield break;
            run.Shot($"{height}-01-main");

            foreach (var s in MenuScreens.Use("##choice9")) yield return s;
            run.Shot($"{height}-02-quit");
            foreach (var s in Key(ImGuiKey.Escape)) yield return s;

            foreach (var s in Page(run, main, 0, $"{height}-03-scenario", 5)) yield return s;
            foreach (var s in Page(run, main, 1, $"{height}-04-join", 1)) yield return s;
            foreach (var s in Page(run, main, 6, $"{height}-05-settings", 5)) yield return s;
            foreach (var s in Page(run, main, 7, $"{height}-06-versions", 1)) yield return s;
            foreach (var s in Page(run, main, 8, $"{height}-07-credits", 1)) yield return s;
            foreach (var s in Page(run, main, 5, $"{height}-08-models", 1)) yield return s;
        }

        Window.SetWindowPos(Window.Find(), 0, 0, 0, 3440, 1440, 0x14);
        yield return Step.For(1.0);
        Game.Instance.Push(new GameScreen(GameRole.Alone, World.TileFiles.Route));
        yield return Step.Until(() => Game.Instance.Top is GameScreen, 10, "the game to open");
        yield return Step.For(2.0);
        run.Shot("1440-09-loading");
        run.Pass("Done");
    }

    /// A page opened from the main menu, each of its tabs taken in turn, and left.
    private static IEnumerable<Step> Page(Run run, object main, int item, string name, int tabs)
    {
        foreach (var s in MenuScreens.Use($"##choice{item}")) yield return s;
        run.Check(Game.Instance.Top != main, $"{name} opened");
        for (var i = 0; i < tabs; i++)
        {
            yield return Step.For(1.0);
            run.Shot(tabs > 1 ? $"{name}-{i + 1}" : name);
            if (tabs > 1)
                foreach (var s in Key(ImGuiKey.Tab)) yield return s;
        }

        foreach (var s in Key(ImGuiKey.Escape)) yield return s;
        run.Check(Game.Instance.Top == main, $"{name} left");
    }

    private static IEnumerable<Step> Key(ImGuiKey key)
    {
        Input.Press(key);
        yield return Step.For(0.5);
    }
}
