using System.Reflection;
using Brutal.ImGuiApi;
using Highball.App;
using Highball.Editor;
using Highball.Screens;
using Highball.World;

namespace Highball.Tests;

/// The windows the editor and the main menu share with the game, pictured there: Settings' Keybinds page; then EDITOR_V4 on a copy of a
/// route (HIGHBALL_TEST_ROUTE), its Time & Weather, Map, Keybinds and Schedule.
public sealed class EditorWindows : ITest
{
    public string Name => "editor-windows";
    public TimeSpan Longest => TimeSpan.FromMinutes(5);
    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;

    public IEnumerable<Step> Run(Run run)
    {
        var copy = Environment.GetEnvironmentVariable("HIGHBALL_TEST_ROUTE");
        if (copy is null || !Directory.Exists(copy) || Path.GetFullPath(copy).StartsWith(Path.GetFullPath(RailWerkz.Core.IO.ContentPath.SourceRoot), StringComparison.OrdinalIgnoreCase))
        {
            run.Fail("HIGHBALL_TEST_ROUTE isn't a copy of a route");
            yield break;
        }

        yield return Step.Until(() => Game.Instance?.Top is MainMenuScreen, 60, "the main menu");
        var settings = new SettingsScreen();
        Game.Instance.Push(settings);
        yield return Step.For(1.0);
        Peek.Set(settings, "_tab", 4);
        yield return Step.For(1.0);
        run.Shot("1-settings-keybinds");
        Game.Instance.Pop();
        yield return Step.For(1.0);

        typeof(TileFiles).GetMethod("Use", Any)!.Invoke(null, [copy]);
        if (!Path.GetFullPath(TileFiles.RouteFolder).Equals(Path.GetFullPath(copy), StringComparison.OrdinalIgnoreCase))
        {
            run.Fail($"The route's {TileFiles.RouteFolder}");
            yield break;
        }

        Game.Instance.Push(new EditorScreen(true));
        yield return Step.Until(() => Game.Instance.Top is EditorScreen, 10, "the editor");
        var editor = (EditorScreen)Game.Instance.Top!;
        yield return Step.For(12.0);
        Input.Front();
        var weather = Peek.Field<TimeWeatherWindow>(editor, "_weather");
        weather.Shown = true;
        yield return Step.For(2.0);
        run.Shot("2-weather");
        weather.Shown = false;
        yield return Step.For(0.6);
        var map = Peek.Field<RouteMap>(editor, "_map");
        map.Shown = true;
        yield return Step.For(2.5);
        run.Shot("3-map");
        map.Shown = false;
        var keys = Peek.Field<KeybindsWindow>(editor, "_keybinds");
        keys.Shown = true;
        yield return Step.For(1.0);
        run.Shot("4-keybinds");
        keys.Shown = false;

        var type = typeof(EditorScreen);
        type.GetField("_showLines", Any)!.SetValue(editor, true);
        type.GetField("_linesPage", Any)!.SetValue(editor, Enum.Parse(type.GetNestedType("LinesPage", Any)!, "Schedule"));
        type.GetMethod("ShowBottom", Any)!.Invoke(editor, [Enum.Parse(type.GetNestedType("BottomTab", Any)!, "Table")]);
        yield return Step.For(1.0);
        var lines = (LineData)type.GetProperty("Lines", Any)!.GetValue(editor)!;
        if (lines.Schedule.Count > 0)
            Peek.Set(Peek.Field<ScheduleForm>(editor, "_scheduleForm"), "_schedulePicked", lines.Schedule[0].Id);
        yield return Step.For(1.0);
        run.Shot("5-schedule");
        run.Pass("Done");
    }
}
