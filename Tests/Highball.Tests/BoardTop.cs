using Brutal.ImGuiApi;
using Highball.App;
using Highball.Screens;
using Highball.World;

namespace Highball.Tests;

/// TMDS opened: its top and bottom pictured, its scroll bar dragged, its User Profile opened, its System windows shown by their names on
/// the menu bar, and the window dragged by its title.
public sealed class BoardTop : ITest
{
    public string Name => "board-top";
    public TimeSpan Longest => TimeSpan.FromMinutes(6);

    public IEnumerable<Step> Run(Run run)
    {
        yield return Step.Until(() => Game.Instance?.Top is MainMenuScreen, 60, "the main menu");
        Game.Instance.Push(new GameScreen(GameRole.Alone, TileFiles.Route));
        yield return Step.Until(() => Game.Instance.Top is GameScreen, 10, "the game screen");
        var screen = (GameScreen)Game.Instance.Top!;
        var world = Peek.Field<RouteWorld?>(screen, "_world")!;
        var loading = Peek.Field<LoadingScreen>(screen, "_loading");
        yield return Step.Until(() => world.Ready && !loading.Holding, 240, "the route to load");
        Input.Front();
        var board = Peek.Field<DispatchBoard>(screen, "_board");
        Input.Press(ImGuiKey.F3);
        yield return Step.Until(() => board.Pages.Count > 0, 120, "the board to open");
        yield return Step.For(2.0);
        (float X, float Y, float W, float H) Of(string name) => ImGui.Internal.FindWindowByName(name) is var w && w.IsNull() || !w.Active ? default : (w.Pos.X, w.Pos.Y, w.Size.X, w.Size.Y);
        var at = Of("TMDS###dispatchboard");
        var s = RailWerkz.UI.Style.S(1f);
        run.Note($"TMDS at {at}, scale {s}");
        run.Check(Of("SYSTEM SUMMARY###systemsummary").W == 0f && Of("SYSTEM LOGS###systemlogs").W == 0f, "The System windows start closed");
        run.Shot("1-open");
        Input.Point(at.X + at.W * 0.5f, at.Y + at.H * 0.5f);
        yield return Step.For(0.3);
        for (var k = 0; k < 4; k++)
        {
            Input.Wheel(1f);
            yield return Step.For(0.1);
        }

        run.Shot("1-zoomed");
        Input.Point(at.X + at.W * 0.5f, at.Y + at.H - 33f * s);
        yield return Step.For(0.3);
        Input.Down();
        yield return Step.For(0.2);
        Input.Point(at.X + at.W * 0.3f, at.Y + at.H - 33f * s);
        yield return Step.For(0.3);
        Input.Up();
        run.Shot("2-scrolled");
        yield return Step.For(0.3);
        for (var x = 60f; x < 700f && Of("User Profile###userprofile").W == 0f; x += 30f)
        {
            Input.Point(at.X + x * s, at.Y + at.H - 13f * s);
            yield return Step.For(0.15);
            Input.Click();
            yield return Step.For(0.15);
        }

        yield return Step.For(0.5);
        run.Check(Of("User Profile###userprofile").W > 0f, "Edit User Profile opens it");
        run.Shot("3-profile");
        foreach (var x in (float[])[60f, 180f])
        {
            Input.Point(at.X + x * s, at.Y + 30f * s);
            yield return Step.For(0.3);
            Input.Click();
            yield return Step.For(0.4);
        }

        run.Check(Of("SYSTEM SUMMARY###systemsummary").W > 0f, "SYSTEM SUMMARY opens it");
        run.Check(Of("SYSTEM LOGS###systemlogs").W > 0f, "SYSTEM LOG opens it");
        run.Shot("4-windows");
        Input.Point(at.X + 400f * s, at.Y + 8f * s);
        yield return Step.For(0.3);
        Input.Down();
        yield return Step.For(0.2);
        for (var k = 1; k <= 20; k++)
        {
            Input.Point(at.X + (400f + 3f * k) * s, at.Y + (8f + 2f * k) * s);
            yield return Step.Next;
        }

        yield return Step.For(0.3);
        run.Shot("5-dragged");
        Input.Up();
        yield return Step.For(0.3);
    }
}
