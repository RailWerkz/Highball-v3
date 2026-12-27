using System.Reflection;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using Highball.App;
using Highball.Options;
using Highball.Screens;
using Highball.Sim;
using Highball.World;
using RailWerkz.Core.Settings;
using RailWerkz.UI;

namespace Highball.Tests;

/// The menus: the main menu, the question Quit asks, the scenario page's tabs, Join a game, each Settings page, Versions,
/// Credits and the Model Viewer, each gone to by clicks and keys as a player goes, pictured, and what's on it used; then a game gone into
/// for its loading screen. The settings changed are put back.
public sealed class MenuScreens : ITest
{
    public string Name => "menu-screens";
    public TimeSpan Longest => TimeSpan.FromMinutes(5);

    private static float Wide => ImGui.GetIO().DisplaySize.X;
    private static float Tall => ImGui.GetIO().DisplaySize.Y;

    /// How many times their size the frame, and what's in a page, are drawn (MenuParts).
    private static float F => MathF.Min(Style.S(1f), MathF.Min(Wide / 1920f, Tall / 1080f));
    private static float K => MathF.Min(Style.S(0.78f), Wide / 2110f);

    internal static IEnumerable<Step> Click(float x, float y)
    {
        Input.Point(x, y);
        yield return Step.For(0.15);
        Input.Click();
        yield return Step.For(0.5);
    }

    /// The pointer put somewhere and stayed there: nudged till Windows and the interface both have it there, some frames running.
    private static IEnumerable<Step> Rest(float x, float y)
    {
        for (var (tried, still) = (0, 0); tried < 200 && still < 15; tried++)
        {
            if (still == 0)
                Input.Point(x + tried % 3, y);
            else if (still == 1)
                Input.Point(x, y);
            yield return Step.For(0.01);
            var io = ImGui.GetIO();
            still = MathF.Abs(io.MousePos.X - MathF.Floor(x)) < 3f && MathF.Abs(io.MousePos.Y - MathF.Floor(y)) < 3f && (still < 2 || io.MouseDelta.X == 0f && io.MouseDelta.Y == 0f) ? still + 1 : 0;
        }
    }

    /// A key along the screen's foot pressed by its name: the pointer can't be put there where Windows' taskbar lies over it.
    internal static IEnumerable<Step> Use(string id)
    {
        PlayWindows.Use(PlayWindows.Window("##deck"), id);
        yield return Step.For(0.6);
    }

    internal static IEnumerable<Step> Choose(int item) => Use($"##choice{item}");

    /// A place in a page's window, so far across and down it at 1080 lines (from its right, or its foot, where that's less than nought).
    internal static (float X, float Y) In(float x, float y, float wide = 1820f)
    {
        var box = new float2(MathF.Min(wide * F, Wide - 100f * F), Tall - 80f * F);
        var min = new float2((Wide - box.X) * 0.5f, (Tall - box.Y) * 0.5f);
        return (min.X + (x < 0f ? box.X + x * F : x * F), min.Y + (y < 0f ? box.Y + y * F : y * F));
    }

    internal static IEnumerable<Step> Set(float x, float y) => Click(In(x, y).X, In(x, y).Y);
    internal static IEnumerable<Step> Tab(int tab) => Set(336f + 204f * tab + 100f, 51f);

    /// A place in what's in a page, so far across and down its panel (K times).
    private static IEnumerable<Step> Page(float x, float y) => Click(In(36f, 90f).X + x * K, In(36f, 90f).Y + y * K);

    private static IEnumerable<Step> Cross(float wide = 1820f) => Click(In(-46f, 50f, wide).X, In(-46f, 50f, wide).Y);

    /// Whether a page's own key can be pressed.
    private static bool Ready(MenuScreen page) =>
        (bool)typeof(MenuScreen).GetProperty("PrimaryEnabled", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page)!;

    private static IEnumerable<Step> Key(ImGuiKey key)
    {
        Input.Press(key);
        yield return Step.For(0.25);
    }

    public IEnumerable<Step> Run(Run run)
    {
        yield return Step.Until(() => Game.Instance?.Top is MainMenuScreen, 60, "the main menu");
        Input.Front();
        yield return Step.For(3.0);
        run.Shot("01-main");
        var main = (MainMenuScreen)Game.Instance.Top!;
        var confirm = Peek.Field<ExitConfirm>(main, "_confirm");
        foreach (var s in Choose(9)) yield return s;
        run.Check(confirm.Open, "Quit asks first");
        run.Shot("02-quit");
        foreach (var s in Key(ImGuiKey.Escape)) yield return s;
        run.Check(!confirm.Open && Game.Instance.Top == main, "Escape puts the question away");
        foreach (var s in Key(ImGuiKey.Escape)) yield return s;
        run.Check(confirm.Open, "Escape asks too");
        foreach (var s in Click(Wide * 0.5f - 15f * K, Tall * 0.5f + 21f * K)) yield return s;
        run.Check(!confirm.Open && Game.Instance.Top == main, "Cancel puts it away");
        // (The pointer off the keys, over the picture: moved, it would have the choice.)
        foreach (var s in Rest(Wide * 0.5f, Tall * 0.2f)) yield return s;
        Input.LetGo();
        yield return Step.For(0.3);
        foreach (var s in Key(ImGuiKey.DownArrow)) yield return s;
        run.Check(Peek.Field<int>(main, "_at") == 0, $"The arrows start at Play ({Peek.Field<int>(main, "_at")})");
        foreach (var s in Key(ImGuiKey.DownArrow)) yield return s;
        run.Check(Peek.Field<int>(main, "_at") == 1, "Down goes to Join a game");
        foreach (var s in Key(ImGuiKey.RightArrow)) yield return s;
        run.Check(Peek.Field<int>(main, "_at") is 3 or 4, $"Right goes to the editors ({Peek.Field<int>(main, "_at")})");
        foreach (var s in Key(ImGuiKey.LeftArrow)) yield return s;
        foreach (var s in Key(ImGuiKey.UpArrow)) yield return s;
        run.Check(Peek.Field<int>(main, "_at") == 0, "and back to Play");
        run.Shot("03-main-play");
        foreach (var s in Key(ImGuiKey.Enter)) yield return s;
        if (!run.Check(Game.Instance.Top is ScenarioScreen, "Enter opens the scenario page"))
            yield break;
        var scenario = (ScenarioScreen)Game.Instance.Top!;
        yield return Step.For(1.5);
        var saved = ConsistFiles.All().Count;
        var trains = TrainFiles.All(Highball.World.TileFiles.Route).Count;
        run.Check(Peek.Field<int>(scenario, "_tab") == 0 && Ready(scenario), "It opens at the Extra Board, to be launched from where the player last was");
        run.Shot("04-opened");
        if (Peek.Field<ExtraBoard>(scenario, "_board").Places.Count > 0)
        {
            foreach (var s in Set(200f, 90f + 34f + 42f + 21f)) yield return s;
            run.Check(Peek.Field<int>(scenario, "_place") == 1, "A click picks a place on it");
            foreach (var s in Key(ImGuiKey.UpArrow)) yield return s;
            run.Check(Peek.Field<int>(scenario, "_place") == 0, "The arrow goes back up to the last position");
        }

        foreach (var s in Tab(1)) yield return s;
        run.Check(Peek.Field<int>(scenario, "_tab") == 1 && Ready(scenario) == trains > 0, "Trains opened, to be launched if there's one");
        run.Shot("04a-trains");
        foreach (var s in Tab(2)) yield return s;
        run.Check(Peek.Field<int>(scenario, "_tab") == 2 && Ready(scenario) == saved > 0, "Consists opened, to be launched if there's one");
        run.Shot("04b-consists");
        if (saved > 1)
        {
            foreach (var s in Set(200f, 90f + 34f + 42f + 21f)) yield return s;
            run.Check(Peek.Field<int>(scenario, "_consist") == 1, "A click picks the second consist");
            yield return Step.For(1.0);
            var strip = In(400f, -190f);
            Input.Point(strip.X, strip.Y);
            for (var i = 0; i < 40; i++)
            {
                ImGui.GetIO().AddMouseWheelEvent(0f, -1f);
                yield return Step.For(0.03);
            }

            yield return Step.For(1.0);
            run.Shot("05-consist-along");
            foreach (var s in Key(ImGuiKey.UpArrow)) yield return s;
            run.Check(Peek.Field<int>(scenario, "_consist") == 0, "The arrow goes back up to the first");
        }

        if (saved > 0 && Peek.Field<ExtraBoard>(scenario, "_board").Places.Count > 0)
        {
            foreach (var s in Set(1400f, 90f + 66f + 42f + 21f)) yield return s;
            run.Check(Peek.Field<int>(scenario, "_place") == 1, "A click picks an Extra Board place to start at");
        }

        yield return Step.For(1.0);
        run.Shot("06-extra-board");
        foreach (var s in Tab(3)) yield return s;
        yield return Step.For(0.5);
        run.Shot("06a-world");
        foreach (var s in Key(ImGuiKey.Tab)) yield return s;
        run.Check(Peek.Field<int>(scenario, "_tab") == 4, "Tab goes on to Autosave");
        yield return Step.For(1.0);
        run.Shot("06b-autosave");
        run.Check(!Peek.Field<bool>(scenario, "_open"), "Others can't join to begin with");
        foreach (var s in Use("##open")) yield return s;
        run.Check(Peek.Field<bool>(scenario, "_open"), "Can join pressed");
        run.Shot("06c-open");
        foreach (var s in Use("##alone")) yield return s;
        run.Check(!Peek.Field<bool>(scenario, "_open"), "and Not allowed");
        foreach (var s in Cross()) yield return s;
        run.Check(Game.Instance.Top == main, "The cross goes back to the main menu");
        Input.Point(Wide * 0.5f, Tall * 0.2f);
        yield return Step.For(0.3);
        run.Check(Peek.Field<int>(main, "_at") == -1, "Nothing's picked with the pointer off the keys");
        foreach (var name in new[] { "Daylight", "Depot" })
        {
            RailWerkz.UI.Theme.Use(name);
            yield return Step.For(0.5);
            run.Shot($"07-main-{name.ToLowerInvariant()}");
        }

        Game.Instance.ApplyTheme();
        yield return Step.For(0.3);

        foreach (var s in Choose(1)) yield return s;
        yield return Step.For(1.0);
        var join = Game.Instance.Top as JoinScreen;
        if (!run.Check(join is not null, "Join a game opened"))
            yield break;
        run.Check(!Ready(join!), "Nothing to join without an address");
        foreach (var s in Set(36f + 694f + 28f + 250f, 90f + 24f + 38f + 19f)) yield return s;
        foreach (var c in "192.168.1.20")
            ImGui.GetIO().AddInputCharacter(c);
        yield return Step.For(0.5);
        run.Check(Ready(join!), "An address typed can be joined");
        foreach (var s in Key(ImGuiKey.Escape)) yield return s;
        run.Check(Game.Instance.Top == join, "Escape while typing stays on the page");
        if (saved > 0)
        {
            foreach (var s in Set(1400f, 90f + 62f + 42f + 21f)) yield return s;
            run.Check(Peek.Field<int>(join!, "_train") == 1, "A click picks a train to bring");
            yield return Step.For(1.0);
        }

        run.Shot("07-join");
        foreach (var s in Key(ImGuiKey.Escape)) yield return s;
        run.Check(Game.Instance.Top == main, "Escape goes back to the main menu");

        foreach (var s in Choose(6)) yield return s;
        yield return Step.For(1.0);
        var settings = Game.Instance.Top as SettingsScreen;
        if (!run.Check(settings is not null, "Settings opened"))
            yield break;
        run.Shot("08-general");
        var units = Settings.Current.Units;
        foreach (var s in Key(ImGuiKey.DownArrow)) yield return s;
        foreach (var s in Key(ImGuiKey.RightArrow)) yield return s;
        run.Check(Settings.Current.Units != units, "The arrows change the units");
        run.Shot("09-general-metric");
        foreach (var s in Key(ImGuiKey.LeftArrow)) yield return s;
        run.Check(Settings.Current.Units == units, "and back");
        var other = units == UnitSystem.Imperial ? 460f : 330f;
        foreach (var s in Page(other, 28f + 36f + 17f)) yield return s;
        run.Check(Settings.Current.Units != units, "A key pressed changes them");
        Settings.Current.Units = units;
        foreach (var s in Page(420f, 28f + 36f + 80f + 17f)) yield return s;
        run.Check(ImGui.IsPopupOpen("", ImGuiPopupFlags.AnyPopup), "The themes' list opens");
        run.Shot("10-themes");
        foreach (var s in Key(ImGuiKey.Escape)) yield return s;
        run.Check(Game.Instance.Top == settings && !ImGui.IsPopupOpen("", ImGuiPopupFlags.AnyPopup), "Escape closes the list, not the page");
        foreach (var name in new[] { "11-display", "12-graphics", "13-audio" })
        {
            foreach (var s in Key(ImGuiKey.Tab)) yield return s;
            yield return Step.For(0.5);
            run.Shot(name);
        }

        // (The display's question, as a change waiting to be kept puts it: another monitor mode isn't really gone to.)
        SettingMenus.DropDisplay();
        foreach (var s in Key(ImGuiKey.Tab)) yield return s;
        Peek.Set(settings!, "_tab", 1);
        typeof(SettingMenus).GetField("_kept", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, Settings.Current.Clone());
        typeof(SettingMenus).GetField("_revertAt", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, RailWerkz.UI.Anim.Tween.Now + 12.0);
        yield return Step.For(0.5);
        run.Shot("11b-display-keep");
        run.Check(SettingMenus.DisplayWaiting, "A display change waits to be kept");
        yield return Step.Until(() => !SettingMenus.DisplayWaiting, 14, "it to be put back");
        run.Check(!SettingMenus.DisplayWaiting, "Not kept, it's put back");
        Peek.Set(settings!, "_tab", 3);
        yield return Step.For(0.3);
        var volume = Settings.Current.VoiceVolume;
        var slot = (From: 32f + 216f + 7f, To: 32f + 660f - 77f);
        foreach (var s in Rest(In(36f, 90f).X + (slot.From + (slot.To - slot.From) * 0.5f) * K, In(36f, 90f).Y + (28f + 36f + 120f + 17f) * K)) yield return s;
        Input.Down();
        yield return Step.For(0.2);
        // (Where the interface has the pointer: without the focus, Windows doesn't always let it be put just where it's wanted.)
        var along = (ImGui.GetIO().MousePos.X - In(36f, 90f).X - slot.From * K) / ((slot.To - slot.From) * K);
        Input.Up();
        yield return Step.For(0.3);
        run.Check(along is > 0.3f and < 0.7f && MathF.Abs(Settings.Current.VoiceVolume - along) < 0.03f, $"The voice's slider goes where it's pressed ({Settings.Current.VoiceVolume:0.00}, pressed {along:0.00} along)");
        Settings.Current.VoiceVolume = volume;
        foreach (var s in Key(ImGuiKey.Tab)) yield return s;
        yield return Step.For(0.5);
        run.Shot("14-keybinds");
        foreach (var s in Cross()) yield return s;
        run.Check(Game.Instance.Top == main, "Back at the main menu");

        foreach (var s in Choose(7)) yield return s;
        yield return Step.For(1.0);
        run.Shot("15-versions");
        for (var i = 0; i < 6; i++)
            foreach (var s in Key(ImGuiKey.PageDown)) yield return s;
        run.Shot("16-versions-down");
        foreach (var s in Key(ImGuiKey.Escape)) yield return s;
        foreach (var s in Choose(8)) yield return s;
        var credits = Game.Instance.Top as CreditsScreen;
        run.Check(credits is not null, "Credits opened");
        yield return Step.For(1.0);
        Peek.Set(credits!, "_rolled", 850f);
        yield return Step.For(0.2);
        run.Shot("17-credits");
        foreach (var s in Key(ImGuiKey.Escape)) yield return s;

        foreach (var s in Choose(5)) yield return s;
        yield return Step.For(1.0);
        var viewer = Game.Instance.Top as ModelViewerScreen;
        if (!run.Check(viewer is not null, "Model Viewer opened"))
            yield break;
        run.Shot("18-models");
        foreach (var s in Click(36f * F + 150f * K, 90f * F + (50f + 17f) * K)) yield return s;
        foreach (var s in Click(36f * F + 150f * K, 90f * F + (50f + 34f + 16f) * K)) yield return s;
        yield return Step.For(2.0);
        run.Check(Peek.Field<string?>(viewer!, "_picked") is not null, "A model picked");
        run.Shot("19-model");
        foreach (var s in Click(36f * F + 150f * K, 90f * F + (50f + 17f) * K)) yield return s;
        var root = Peek.Field<object>(viewer!, "_root");
        var folders = (Array)root.GetType().GetProperty("Folders")!.GetValue(root)!;
        var vehicles = Enumerable.Range(0, folders.Length).First(i => (string)root.GetType().GetProperty("Name")!.GetValue(folders.GetValue(i))! == "RailVehicles");
        foreach (var s in Click(36f * F + 150f * K, 90f * F + (50f + 34f * vehicles + 17f) * K)) yield return s;
        run.Shot("19b-vehicles");
        var yaw = Peek.Field<float>(viewer!, "_yaw");
        Input.Point(Wide * 0.5f, Tall * 0.5f);
        yield return Step.For(0.2);
        Input.Down();
        yield return Step.For(0.1);
        Input.Point(Wide * 0.5f + 150f, Tall * 0.5f);
        yield return Step.For(0.2);
        Input.Up();
        yield return Step.For(0.2);
        run.Check(Peek.Field<float>(viewer!, "_yaw") != yaw, "Dragging turns it");
        foreach (var s in Click(Wide - 46f * F, 50f * F)) yield return s;
        run.Check(Game.Instance.Top == main, "Back at the main menu");

        // (Gone into from the Extra Board, at its first place where there's one.)
        foreach (var s in Choose(0)) yield return s;
        var start = (ScenarioScreen)Game.Instance.Top!;
        var place = Peek.Field<ExtraBoard>(start, "_board").Places.FirstOrDefault();
        if (place is not null)
            foreach (var s in Set(200f, 90f + 34f + 42f + 21f)) yield return s;
        foreach (var s in Use("##primary")) yield return s;
        yield return Step.Until(() => Game.Instance.Top is GameScreen, 10, "the game to open");
        var loading = Peek.Field<LoadingScreen>(Game.Instance.Top!, "_loading");
        var words = Peek.Field<object>(loading, "_words");
        var said = new List<string>();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var shots = 0;
        while (loading.Holding && watch.Elapsed.TotalSeconds < 90)
        {
            yield return Step.For(0.1);
            var now = Peek.Field<string>(words, "_now");
            if (said.Count == 0 || said[^1] != now)
                said.Add(now);
            if (shots < 3 && watch.Elapsed.TotalSeconds > 1.5 + shots * 2.0)
                run.Shot($"20-loading-{++shots}");
        }

        run.Note($"NOTE  Loading, {watch.Elapsed.TotalSeconds:0.0} s, said: {string.Join(" | ", said)}");
        run.Check(!loading.Holding, "The route loaded");
        var game = (GameScreen)Game.Instance.Top!;
        if (place is not null)
        {
            var camera = Peek.Field<Camera>(game, "_camera");
            var (east, south) = Peek.Field<RouteWorld>(game, "_world").Terrain!.Source.ToRoute(camera.X, camera.Z);
            var off = Math.Sqrt(Math.Pow(east - place.East, 2) + Math.Pow(-south - place.North, 2));
            run.Check(off < 5.0, $"Started at {place.Name} ({off:0.0} m off)");
        }

        run.Check(!Peek.Field<ConsistWindow>(game, "_consist").Shown, "with no train to put on");
        yield return Step.For(2.0);
        run.Shot("21-started");
        run.Check(said.Distinct().Count() > 3, "It says more than one or two things");
        run.Pass("Done");
    }
}
