using System.Reflection;
using Brutal.ImGuiApi;
using Highball.App;
using Highball.Editor;
using Highball.Screens;
using Highball.World;

namespace Highball.Tests;

/// EDITOR_V4 on a copy of a route (its folder in HIGHBALL_TEST_ROUTE; never the route itself): each subject's plate clicked, every
/// one of its tools taken up, the search typed in, something of each kind selected, the bottom's tabs, the windows, then each theme, each shot.
public sealed class EditorV4Look : ITest
{
    public string Name => "editor-v4";
    public TimeSpan Longest => TimeSpan.FromMinutes(6);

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
        typeof(TileFiles).GetMethod("Use", Any)!.Invoke(null, [copy]);
        if (!Path.GetFullPath(TileFiles.RouteFolder).Equals(Path.GetFullPath(copy), StringComparison.OrdinalIgnoreCase))
        {
            run.Fail($"The route's {TileFiles.RouteFolder}");
            yield break;
        }

        Game.Instance.Push(new EditorScreen(true));
        yield return Step.Until(() => Game.Instance.Top is EditorScreen, 10, "the editor");
        var editor = (EditorScreen)Game.Instance.Top!;
        var world = Peek.Field<RouteWorld>(editor, "_world");
        object? Call(string name, params object?[] args) => typeof(EditorScreen).GetMethod(name, Any)!.Invoke(editor, args);
        string Now(string name) => $"{typeof(EditorScreen).GetField(name, Any)!.GetValue(editor)}";
        yield return Step.For(1.0);
        if (!Peek.Field<bool>(editor, "_world3D"))
            Call("SetWorld3D", true);
        yield return Step.Until(() => world.Terrain is not null, 120, "the editor's 3D view");
        var network = world.Track;
        network.ReadAll();
        var busiest = network.TileSegments.MaxBy(t => t.Value.Count).Value;
        var near = busiest.OrderBy(s => s.Id).ElementAt(busiest.Count / 2);
        var target = world.Terrain!.Source.FromRoute(near.Part.At(0.5));
        var camera = Peek.Field<Camera>(editor, "_camera");
        camera.Pitch = -0.8f;
        (camera.X, camera.Y, camera.Z) = (target.X, 500.0, target.Z);
        yield return Step.Until(() => world.Ready, 120, "the route round it");
        var ground = world.Terrain!.Source.HeightAt(target.X, target.Z);
        (camera.X, camera.Y, camera.Z) = (target.X, ground + 120.0, target.Z + 120.0);
        yield return Step.For(8.0);
        Input.Front();

        var size = ImGui.GetIO().DisplaySize;
        var s = Math.Max(size.Y / 1080f, Math.Min(0.9f, size.X / 1100f));
        run.Note($"NOTE  Window {size.X:0} x {size.Y:0}");
        IEnumerable<Step> ClickAt(float x, float y)
        {
            Input.Point(x, y);
            yield return Step.For(0.25);
            Input.Click();
            yield return Step.For(0.5);
            Input.Point(size.X * 0.4f, size.Y * 0.45f);
            yield return Step.For(0.5);
        }

        var type = typeof(EditorScreen);
        run.Shot("01-start");
        var subjects = Enum.GetNames(type.GetNestedType("Workspace", Any)!);
        var names = (string[])type.GetField("WorkspaceNames", Any)!.GetValue(null)!;
        var font = (float)type.GetMethod("HeadSize", Any)!.Invoke(null, [15.5f])!;
        var face = (ImFontPtr)typeof(RailWerkz.UI.Style).GetProperty("PlateFont", Any)!.GetValue(null)!;
        var tools = (Array)type.GetProperty("Tools", Any)!.GetValue(editor)!;
        var x = 10f * s;
        for (var k = 0; k < subjects.Length; k++)
        {
            var width = RailWerkz.UI.Canvas.TextSize(face, font, names[k]).X + 26f * s;
            foreach (var step in ClickAt(x + width * 0.5f, 45f * s))
                yield return step;
            x += width + 3f * s;
            run.Check(Now("_workspace") == subjects[k], $"Clicking {subjects[k]} turns to it ({Now("_workspace")}, {Now("_tool")})");
            foreach (var group in (Array)tools.GetValue(k)!)
                foreach (var tool in (Array)group)
                {
                    object Of(string name) => tool.GetType().GetProperty(name)!.GetValue(tool)!;
                    // (Windows are shot on their own.)
                    if (!(bool)Of("Mode"))
                        continue;
                    ((Action)Of("Pick"))();
                    yield return Step.For(0.5);
                    run.Check(((Func<bool>)Of("On"))(), $"{Of("Name")} is on once it's picked");
                    run.Shot($"02-{subjects[k]}-{Of("Name")}");
                }
        }

        Call("SetWorld3D", true);
        yield return Step.For(1.0);

        // The search.
        Input.Ctrl(ImGuiKey.K);
        yield return Step.For(0.5);
        ImGui.GetIO().AddInputCharactersUTF8("sig"u8);
        yield return Step.For(0.7);
        run.Shot("04-search");
        Input.Press(ImGuiKey.Escape);
        yield return Step.For(0.5);
        run.Check(Now("_searchOpen") == "False", "Esc puts the search away");
        Input.Ctrl(ImGuiKey.K);
        yield return Step.For(0.5);
        ImGui.GetIO().AddInputCharactersUTF8("crossing"u8);
        yield return Step.For(0.5);
        Input.Press(ImGuiKey.Enter);
        yield return Step.For(0.7);
        run.Shot("05-search-enter");
        run.Check(Now("_workspace") == "Roads", $"Enter on \"crossing\" takes up the tool ({Now("_workspace")}, {Now("_tool")})");

        // Something selected, and the bottom's tabs.
        void Verb(string verb) => Call("SetVerb", Enum.Parse(type.GetNestedType("Verb", Any)!, verb));
        void Bottom(string tab) => Call("ShowBottom", Enum.Parse(type.GetNestedType("BottomTab", Any)!, tab));
        Verb("Select");
        Input.PointAtMiddle();
        yield return Step.For(0.3);
        Input.Click();
        yield return Step.For(1.0);
        run.Note($"NOTE  Selected: {type.GetProperty("Selected", Any)?.GetValue(editor)}");
        run.Shot("06-selected");
        Bottom("Console");
        yield return Step.For(0.6);
        run.Shot("09-console");
        Peek.Set(editor, "_showStats", true);
        yield return Step.For(1.0);
        run.Shot("09-statistics");
        Peek.Set(editor, "_showStats", false);

        foreach (var page in (string[])["Mileposts", "Locations", "Industries", "Yards", "Detectors", "Signalling", "Symbols", "Schedule"])
        {
            Call("ShowLinesPage", Enum.Parse(typeof(EditorScreen).GetNestedType("LinesPage", Any)!, page));
            yield return Step.For(0.6);
            run.Shot($"21-{page}");
        }

        // The windows that float.
        Peek.Set(editor, "_showLines", false);
        foreach (var name in (string[])["_showProfile", "_showLighting", "_showWireframe", "_showFrameStats", "_showGpuTimings", "_showThreads", "_showAudit", "_showLayers"])
        {
            Peek.Set(editor, name, true);
            yield return Step.For(0.8);
            run.Shot($"22-{name[5..]}");
            Peek.Set(editor, name, false);
        }

        // Each kind selected: a run, a junction, a signal, an object; Move's handles on the last.
        var run_ = near.Id;
        var junction = network.Junctions.Values.MinBy(j => Math.Abs(j.At.X - near.Part.At(0.5).X) + Math.Abs(j.At.Z - near.Part.At(0.5).Z))!.Id;
        foreach (var typed in (string[])[$"segment {run_}", $"junction {junction}", $"signal {network.Signals.Keys.First()}", $"object {network.Objects.Keys.First()}"])
        {
            Input.Ctrl(ImGuiKey.K);
            yield return Step.For(0.4);
            ImGui.GetIO().AddInputCharactersUTF8(System.Text.Encoding.UTF8.GetBytes(typed));
            yield return Step.For(0.4);
            Input.Press(ImGuiKey.Enter);
            yield return Step.For(5.0);
            run.Shot($"12-{typed.Split(' ')[0]}");
            run.Note($"NOTE  {typed}: {typeof(EditorScreen).GetProperty("Selected", Any)?.GetValue(editor)}");
        }

        Verb("Move");
        yield return Step.For(0.5);
        run.Shot("13-move");
        Input.Press(ImGuiKey.Escape);

        // Each theme put on as View puts it on, a signal selected and laying up; then the one that was.
        var was = RailWerkz.Core.Settings.Settings.Current.Theme;
        foreach (var theme in RailWerkz.UI.Theme.Names().Append(was))
        {
            Peek.Set(editor, "_themePicked", theme);
            yield return Step.For(1.0);
            run.Check(RailWerkz.UI.Theme.Current.Name == theme, $"{theme} is on once it's picked ({RailWerkz.UI.Theme.Current.Name})");
            run.Shot($"30-{theme}");
        }

        // The menus.
        float[] menus = [24f, 82f, 143f, 213f, 296f];
        for (var k = 0; k < menus.Length; k++)
        {
            foreach (var step in ClickAt(s * menus[k], s * 14f))
                yield return step;
            run.Shot($"10-menu{k}");
            run.Check(ImGui.IsPopupOpen("", ImGuiPopupFlags.AnyPopup), $"Menu {k} opens with a click");
            Input.Press(ImGuiKey.Escape);
            yield return Step.For(0.4);
            var confirm = type.GetField("_confirm", Any)!.GetValue(editor)!;
            run.Check(!(bool)confirm.GetType().GetProperty("Open")!.GetValue(confirm)!, $"Esc shuts menu {k} and asks nothing");
            run.Check(!ImGui.IsPopupOpen("", ImGuiPopupFlags.AnyPopup), $"Menu {k} is shut");
        }

        // The old editor, as it was.
        Game.Instance.Push(new EditorScreen());
        yield return Step.For(1.0);
        var old = (EditorScreen)Game.Instance.Top!;
        var held = Peek.Field<LoadingScreen>(old, "_loading");
        yield return Step.Until(() => !held.Holding, 60, "the old editor");
        yield return Step.For(2.0);
        run.Shot("11-old-editor");
    }
}
