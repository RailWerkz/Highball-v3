using Brutal.ImGuiApi;
using Highball.Input;
using Highball.Options;
using Highball.Sim;
using Highball.World;
using RailWerkz.Core.Audio;
using RailWerkz.UI;

namespace Highball.Screens;

/// A game's menu bar (Options.MenuBar: hidden till the pointer's at the top edge): Game (pause, leave), the settings' pages (General,
/// Display, Graphics, Physics, Audio: Options.SettingMenus), Weather (Time & Weather), View, Train (the windows for driving and making
/// up trains, and the Extra Board), Controls (the keys) and Developer (the cards and tuning windows that had F-keys). Each item shows its keys (Bindings).
/// Joined, what's the host's (the weather, the time, the physics) is shown and not changed.
public sealed partial class GameScreen
{
    private readonly KeybindsWindow _keybinds = new();

    /// Paused or going again (alone only): the trains held, the world's sounds held, the menus' music played till it's pressed again.
    private void TogglePause()
    {
        if (role != GameRole.Alone || _loading.Holding)
            return;
        _paused = !_paused;
        Sfx.Toggle();
        AudioEngine.PauseWorld(_paused);
        AudioEngine.PlayMusic(_paused ? MusicTrack.Paused : MusicTrack.None);
    }

    /// The bar, and the windows its menus open that aren't drawn with the rest (Time & Weather, the keys); not over the loading screen
    /// or the question whether to leave.
    private void DrawMenus()
    {
        var joined = role == GameRole.Join;
        var (latitude, longitude) = _world?.Lighting is { } lighting ? (lighting.Latitude, lighting.Longitude) : (Lighting.DefaultLatitude, Lighting.DefaultLongitude);
        var size = ImGui.GetIO().DisplaySize;
        _weather.Draw(size, MathF.Max(_bar.Height, _hardware.Bottom), MathF.Min(_footOf.Bottom, size.Y), _footOf.Covered, latitude, longitude, joined, clockLocked: role != GameRole.Alone);
        _threads.Draw();
        _keybinds.Draw();
        SettingMenus.Update();
        if (_world is null || _confirm.Open || _loading.Holding)
        {
            _bar.Hide();
            return;
        }

        if (!_bar.Begin())
            return;

        if (ImGui.BeginMenu("Game"))
        {
            if (role == GameRole.Alone && ImGui.MenuItem(_paused ? "Resume" : "Pause", Bindings.Shortcut("Game.Pause")))
                TogglePause();
            if (!joined)
            {
                var saves = _saves.Shown;
                if (ImGui.MenuItem("Save & Load", "", ref saves))
                    _saves.Shown = saves;
            }

            if (ImGui.MenuItem("Main menu", "Esc"))
                _confirm.Toggle();
            ImGui.EndMenu();
        }

        SettingMenus.Menu(Page.General, Where.Game);
        SettingMenus.Menu(Page.Display, Where.Game);
        SettingMenus.Menu(Page.Graphics, Where.Game);
        SettingMenus.Menu(Page.Physics, Where.Game, joined || Tuning.Hosted);
        SettingMenus.Menu(Page.Audio, Where.Game);

        if (ImGui.BeginMenu("Weather"))
        {
            var shown = _weather.Shown;
            if (ImGui.MenuItem("Time & Weather", Bindings.Shortcut("Window.Weather"), ref shown))
                _weather.Shown = shown;
            ImGui.EndMenu();
        }

        if (ImGui.BeginMenu("View"))
        {
            if (ImGui.MenuItem("Cab view", Bindings.Shortcut("View.Cab"), _view == View.Cab))
                _view = View.Cab;
            if (ImGui.MenuItem("Follow view", Bindings.Shortcut("View.Follow"), _view == View.Orbit))
                _view = View.Orbit;
            if (ImGui.MenuItem("Free view", Bindings.Shortcut("View.Free"), _view == View.Free))
                _view = View.Free;
            var board = _board.Shown;
            if (ImGui.MenuItem("TMDS", Bindings.Shortcut("Window.Board"), ref board))
                _board.Shown = board;
            ImGui.Separator();
            if (ImGui.BeginMenu($"Vehicle tags: {TagNames[(int)_tags]}###tags"))
            {
                for (var k = 0; k < TagNames.Length; k++)
                    if (ImGui.MenuItem(TagNames[k], k == 0 ? Bindings.Shortcut("View.Tags") : "", (int)_tags == k))
                        _tags = (Tags)k;
                ImGui.EndMenu();
            }

            ImGui.Separator();
            SettingMenus.Items(Page.View, Where.Game);
            ImGui.EndMenu();
        }

        if (ImGui.BeginMenu("Train"))
        {
            if (ImGui.MenuItem("Drive panel", Bindings.Shortcut("Window.Drive"), _drive.Shown))
                _drive.Toggle();
            if (ImGui.MenuItem("Consist Creator", Bindings.Shortcut("Window.Consist"), _consist.Shown, !_consist.Placing))
                _consist.Toggle();
            var horns = _hornsWindow.Shown;
            if (ImGui.MenuItem("Horn & bell", Bindings.Shortcut("Window.Horns"), ref horns))
                _hornsWindow.Shown = horns;
            var (coupling, air) = (_strips.Coupling, _strips.Air);
            if (ImGui.MenuItem("Coupling", Bindings.Shortcut("Window.Coupling"), ref coupling))
                _strips.Coupling = coupling;
            if (ImGui.MenuItem("Air", Bindings.Shortcut("Window.Air"), ref air))
                _strips.Air = air;
            var warrants = _warrantWindow.Shown;
            if (ImGui.MenuItem("Track warrants", "", ref warrants))
                _warrantWindow.Shown = warrants;
            var lineup = _lineupWindow.Shown;
            if (ImGui.MenuItem("Lineup", "", ref lineup))
                _lineupWindow.Shown = lineup;
            var extra = _extraBoardWindow.Shown;
            if (ImGui.MenuItem("Extra Board", Bindings.Shortcut("Window.ExtraBoard"), ref extra))
                _extraBoardWindow.Shown = extra;
            ImGui.EndMenu();
        }

        if (ImGui.BeginMenu("Controls"))
        {
            var keys = _keybinds.Shown;
            if (ImGui.MenuItem("Keybinds", "", ref keys))
                _keybinds.Shown = keys;
            ImGui.EndMenu();
        }

        if (ImGui.BeginMenu("Developer"))
        {
            var (performance, hardware, network, sounds, lamps) = (_overlay.Shown, _hardware.Shown, _network.Shown, _soundsWindow.Shown, _lamps.Shown);
            if (ImGui.MenuItem("Performance", "", ref performance))
                _overlay.Shown = performance;
            if (ImGui.MenuItem("Hardware", "", ref hardware))
                _hardware.Shown = hardware;
            var vram = _vram.Shown;
            if (ImGui.MenuItem("VRAM", "", ref vram))
                _vram.Shown = vram;
            if (ImGui.MenuItem("Network", "", ref network))
                _network.Shown = network;
            var threads = _threads.Shown;
            if (ImGui.MenuItem("Thread profiler", "", ref threads))
                _threads.Shown = threads;
            ImGui.Separator();
            if (ImGui.MenuItem("Sound tuning", "", ref sounds))
                _soundsWindow.Shown = sounds;
            if (ImGui.MenuItem("Lamp tuning", "", ref lamps))
                _lamps.Shown = lamps;
            var exhaust = _exhaustWindow.Shown;
            if (ImGui.MenuItem("Exhaust tuning", "", ref exhaust))
                _exhaustWindow.Shown = exhaust;
            ImGui.EndMenu();
        }

        _bar.End();
    }

    private static readonly string[] TagNames = ["None", "Kinds", "Written"];
}
