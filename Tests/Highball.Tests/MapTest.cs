using Brutal.Numerics;
using Highball.App;
using Highball.Editor;
using Highball.Screens;
using Highball.World;

namespace Highball.Tests;

/// The Map window, in the editor and then in a game: opened, shot near and far off, zoomed with the wheel and dragged with the mouse.
public sealed class MapTest : ITest
{
    public string Name => "map";
    public TimeSpan Longest => TimeSpan.FromMinutes(12);

    public IEnumerable<Step> Run(Run run)
    {
        yield return Step.Until(() => Game.Instance?.Top is MainMenuScreen, 60, "the main menu");
        Game.Instance.Push(new EditorScreen());
        yield return Step.Until(() => Game.Instance.Top is EditorScreen, 10, "the editor");
        var editor = (EditorScreen)Game.Instance.Top!;
        var loading = Peek.Field<LoadingScreen>(editor, "_loading");
        yield return Step.For(1.0);
        yield return Step.Until(() => !loading.Holding, 240, "the editor to load");
        foreach (var step in Look(run, "editor", Peek.Field<RouteMap>(editor, "_map")))
            yield return step;

        Game.Instance.Push(new GameScreen(GameRole.Alone, TileFiles.Route));
        yield return Step.Until(() => Game.Instance.Top is GameScreen, 10, "the game screen");
        var screen = (GameScreen)Game.Instance.Top!;
        var held = Peek.Field<LoadingScreen>(screen, "_loading");
        yield return Step.For(1.0);
        yield return Step.Until(() => Peek.Field<RouteWorld?>(screen, "_world")?.Ready == true && !held.Holding, 240, "the route to load");
        foreach (var step in Look(run, "game", Peek.Field<RouteMap>(screen, "_map")))
            yield return step;
    }

    private static IEnumerable<Step> Look(Run run, string where, RouteMap map)
    {
        Input.Front();
        map.Shown = true;
        yield return Step.For(1.0);
        // (Over the Plymouth diamond.)
        Peek.Set(map, "_x", 1025035.0);
        Peek.Set(map, "_z", -444300.0);
        Peek.Set(map, "_metres", 2.0);
        yield return Step.Until(() => Tiles(map) > 0 && Peek.Field<Task?>(map, "_reading") is not { IsCompleted: false }, 60, "the map's tiles");
        yield return Step.For(1.0);
        run.Shot($"{where}-near");
        var io = Brutal.ImGuiApi.ImGui.GetIO();
        Input.Point(io.DisplaySize.X * 0.5f, io.DisplaySize.Y * 0.5f);
        yield return Step.For(0.5);
        var metres = Peek.Field<double>(map, "_metres");
        Input.Wheel(-1f);
        yield return Step.For(0.3);
        run.Check(Peek.Field<double>(map, "_metres") > metres, "The wheel zooms out");
        var x = Peek.Field<double>(map, "_x");
        Input.Down();
        yield return Step.For(0.2);
        Input.Point(io.DisplaySize.X * 0.5f + 120f, io.DisplaySize.Y * 0.5f);
        yield return Step.For(0.2);
        Input.Up();
        yield return Step.For(0.3);
        run.Check(Peek.Field<double>(map, "_x") < x, "Dragged right, it looks further west");
        Peek.Set(map, "_x", 1027800.0);
        Peek.Set(map, "_z", -442500.0);
        Peek.Set(map, "_metres", 16.0);
        yield return Step.For(1.5);
        run.Shot($"{where}-far");
        Peek.Set(map, "_metres", 60.0);
        yield return Step.For(1.0);
        run.Shot($"{where}-furthest");
        run.Check(Tiles(map) > 5, $"The route's tiles on it ({Tiles(map)})");
        map.Shown = false;
        yield return Step.For(0.5);
    }

    private static int Tiles(RouteMap map) => Peek.Field<Dictionary<Tile, TrackSketch>>(map, "_tiles").Count;
}
