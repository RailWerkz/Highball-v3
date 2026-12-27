using System.Reflection;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using Highball.App;
using Highball.Editor;
using Highball.Screens;
using Highball.World;

namespace Highball.Tests;

/// EDITOR_V5 on a copy of a route (its folder in HIGHBALL_TEST_ROUTE; never the route itself): every tool in the row along the top clicked, the
/// search, each kind of thing selected and each of its pages, the bottom's tabs, the panels put away and back, the themes, the menus.
public sealed class EditorV5Look : ITest
{
    public string Name => "editor-v5";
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

        Game.Instance.Push(new EditorScreen(v5: true));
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
        run.Check(RailWerkz.UI.Theme.Current.Name == RailWerkz.Core.Settings.Settings.Current.EditorTheme, $"It's in its own theme ({RailWerkz.UI.Theme.Current.Name})");
        object? Prop(string name) => type.GetProperty(name, Any)!.GetValue(editor);
        float F(string name) => (float)type.GetProperty(name, Any)!.GetValue(null)!;

        // Every tool, clicked where it is in the row along the top.
        var groups = (Array)Prop("StripGroups")!;
        var (places, rows) = ((float2[], int))type.GetMethod("StripPlaces", Any)!.Invoke(editor, [size.X])!;
        var button = (float2)type.GetProperty("StripButton", Any)!.GetValue(null)!;
        run.Note($"NOTE  The tools take {rows} row(s)");
        for (var w = 1; w < places.Length; w++)
        {
            var group = (System.Runtime.CompilerServices.ITuple)groups.GetValue(w)!;
            var subject = (string)group[0]!;
            var k = 0;
            foreach (System.Runtime.CompilerServices.ITuple entry in (Array)group[1]!)
            {
                var tool = entry[0]!;
                object Of(string name) => tool.GetType().GetProperty(name)!.GetValue(tool)!;
                var (x, down) = (places[w].X + F("StripPad") + (k + 0.5f) * button.X, places[w].Y + 2f * s + button.Y * 0.5f);
                k++;
                run.Check(x + button.X * 0.5f <= size.X, $"{subject}: {Of("Name")} is inside the window");
                // (The map's own windows, and what takes the whole view, on their own.)
                if ((string)Of("Name") is "Route map" or "Dispatcher board")
                    continue;
                foreach (var step in ClickAt(x, down))
                    yield return step;
                run.Check(((Func<bool>)Of("On"))(), $"{subject}: {Of("Name")} is on once it's clicked");
                if ((bool)Of("Mode") || subject is "ROUTE" or "TOOLS")
                    run.Shot($"02-{subject}-{Of("Name")}");
                if ((string)Of("Name") is not ("Test signals" or "Download map"))
                    continue;
                // (Clicked again, it's off; the map with it.)
                foreach (var step in ClickAt(x, down))
                    yield return step;
                run.Check(!((Func<bool>)Of("On"))(), $"{subject}: {Of("Name")} is off clicked again");
            }
        }

        Input.Point(places[0].X + F("StripPad") + button.X * 0.5f, places[0].Y + 2f * s + button.Y * 0.5f);
        yield return Step.For(1.2);
        run.Shot("03-tip");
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
        run.Check(Now("_tool") == "Roads", $"Enter on \"crossing\" takes up the tool ({Now("_tool")})");

        // The bottom's tabs, clicked; then each of the route's tables.
        void Verb(string verb) => Call("SetVerb", Enum.Parse(type.GetNestedType("Verb", Any)!, verb));
        Verb("Select");
        yield return Step.For(0.4);
        var bottom = Peek.Field<(float2 Min, float2 Max)>(editor, "_bottomBox");
        float[] tabs = [60f, 155f, 240f, 345f];
        string[] names = ["Problems", "Console", "Profile", "Table"];
        for (var k = 0; k < tabs.Length; k++)
        {
            foreach (var step in ClickAt(bottom.Min.X + tabs[k] * s, bottom.Min.Y + 13f * s))
                yield return step;
            run.Check(Now("_bottomTab") == names[k], $"The {names[k]} tab comes up ({Now("_bottomTab")})");
            run.Shot($"05-{names[k]}");
        }

        foreach (var page in Enum.GetNames(type.GetNestedType("LinesPage", Any)!))
        {
            Call("ShowLinesPage", Enum.Parse(type.GetNestedType("LinesPage", Any)!, page));
            yield return Step.For(0.5);
            run.Shot($"06-{page}");
        }

        Call("ShowBottom", Enum.Parse(type.GetNestedType("BottomTab", Any)!, "Problems"));

        // Each kind selected, and each of its pages.
        int First(params string[] kinds) => network.Objects.Values.First(o => kinds.Contains(o.Kind.ToString())).Id;
        var junction = network.Junctions.Values.MinBy(j => Math.Abs(j.At.X - near.Part.At(0.5).X) + Math.Abs(j.At.Z - near.Part.At(0.5).Z))!.Id;
        foreach (var typed in (string[])[$"segment {near.Id}", $"junction {junction}", $"signal {network.Signals.Keys.First()}", $"node {near.From.Id}", $"object {First("Sign")}", $"object {First("Crossing")}", $"object {First("Light", "Pole")}"])
        {
            Input.Ctrl(ImGuiKey.K);
            yield return Step.For(0.4);
            ImGui.GetIO().AddInputCharactersUTF8(System.Text.Encoding.UTF8.GetBytes(typed));
            yield return Step.For(0.4);
            Input.Press(ImGuiKey.Enter);
            yield return Step.For(4.0);
            run.Note($"NOTE  {typed}: {Prop("Selected")}");
            var kind = typed.Split(' ')[0] + (typed.StartsWith("object") ? typed.Split(' ')[1] : "");
            foreach (var page in Enum.GetNames(type.GetNestedType("FormPage", Any)!))
            {
                Peek.Set(editor, "_formPage", Enum.Parse(type.GetNestedType("FormPage", Any)!, page));
                yield return Step.For(0.5);
                var pages = (System.Collections.IList)Call("FormPages")!;
                if (pages.Cast<System.Runtime.CompilerServices.ITuple>().Any(p => $"{p[0]}" == page))
                    run.Shot($"10-{kind}-{page}");
            }

            Peek.Set(editor, "_formPage", Enum.Parse(type.GetNestedType("FormPage", Any)!, "Main"));
        }

        // A road and a circuit, by their own fields; the profile of the track.
        Call("ClearSelection");
        if (world.Roads.Segments.Values.FirstOrDefault() is { } road)
        {
            Peek.Set(editor, "_selectedRoad", road);
            yield return Step.For(0.6);
            run.Shot("11-road");
            Call("ClearSelection");
        }

        Peek.Set(editor, "_selectedCircuit", near);
        yield return Step.For(0.6);
        run.Shot("12-circuit");
        Call("ClearSelection");
        Peek.Set(editor, "_selectedRun", new List<TrackSegment> { near });
        Peek.Set(editor, "_showProfile", true);
        yield return Step.For(1.0);
        run.Check(Now("_bottomTab") == "Profile", "The grade profile comes up along the bottom");
        run.Shot("13-profile");
        Verb("Move");
        yield return Step.For(0.5);
        run.Shot("14-move");
        Verb("Select");

        // The hierarchy: one kind, opened.
        Peek.Set(editor, "_outlineKind", 0);
        yield return Step.For(0.8);
        run.Shot("15-tracks");
        Peek.Set(editor, "_outlineKind", -1);

        // The panels put away, and back.
        foreach (var name in (string[])["_showOutliner", "_showInspector", "_bottomShown"])
            Peek.Set(editor, name, false);
        yield return Step.For(1.0);
        run.Shot("16-view-alone");
        foreach (var name in (string[])["_showOutliner", "_showInspector", "_bottomShown"])
            Peek.Set(editor, name, true);
        yield return Step.For(0.5);

        foreach (var name in (string[])["_showLighting", "_showFrameStats", "_showAudit", "_showLayers"])
        {
            Peek.Set(editor, name, true);
            yield return Step.For(0.8);
            run.Shot($"22-{name[5..]}");
            Peek.Set(editor, name, false);
        }

        // Each theme put on as View puts it on; then the one that was. The game's own is left alone.
        var (was, game) = (RailWerkz.Core.Settings.Settings.Current.EditorTheme, RailWerkz.Core.Settings.Settings.Current.Theme);
        foreach (var theme in RailWerkz.UI.Theme.Names().Append(was))
        {
            Peek.Set(editor, "_themePicked", theme);
            yield return Step.For(1.0);
            run.Check(RailWerkz.UI.Theme.Current.Name == theme, $"{theme} is on once it's picked ({RailWerkz.UI.Theme.Current.Name})");
            run.Shot($"30-{theme}");
        }

        run.Check(RailWerkz.Core.Settings.Settings.Current.Theme == game, "The game's own theme is as it was");

        // The menus.
        float[] menus = [131f, 191f, 253f, 328f, 417f];
        for (var k = 0; k < menus.Length; k++)
        {
            foreach (var step in ClickAt(s * menus[k], s * 14f))
                yield return step;
            run.Shot($"40-menu{k}");
            run.Check(ImGui.IsPopupOpen("", ImGuiPopupFlags.AnyPopup), $"Menu {k} opens with a click");
            Input.Press(ImGuiKey.Escape);
            yield return Step.For(0.4);
            run.Check(!ImGui.IsPopupOpen("", ImGuiPopupFlags.AnyPopup), $"Esc shuts menu {k}");
        }

        Game.Instance.Pop();
        yield return Step.For(1.5);
        run.Check(Game.Instance.Top is MainMenuScreen, "Leaving it goes back to the main menu");
        run.Check(RailWerkz.UI.Theme.Current.Name == game && !RailWerkz.UI.Style.Flat, $"The menu is in the game's own look ({RailWerkz.UI.Theme.Current.Name})");
        run.Shot("50-menu-after");
    }
}
