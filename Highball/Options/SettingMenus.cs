using Brutal.ImGuiApi;
using RailWerkz.Core.Settings;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Options;

/// The settings (SettingList) as the menu bars' menus show them, in a game and in the editor alike: each page a menu, each setting in it
/// a widget that changes the live settings at once (saved once a change is let go of). On or off, a ticked item; one of a list, a
/// menu of its choices; a range, a slider. The display's own (window mode, monitor, resolution, refresh rate) are changed in a copy and
/// put into effect by Apply, then kept, or put back by themselves unless they're kept within KeepSeconds (a mode that leaves the screen
/// blank comes back by itself).
public static class SettingMenus
{
    /// A change waiting to be saved till the mouse is let go of (not each frame of a drag).
    private static bool _changed;

    /// The display's settings as they're being chosen (Apply puts them into effect), and those to go back to while a change is waiting
    /// to be kept, with when it goes back by itself.
    private static Settings? _display;
    private static Settings? _kept;
    private static double _revertAt;

    /// How long a display change waits to be kept before it's put back.
    private const double KeepSeconds = 15.0;

    /// A page's menu, its settings offered in this place, under their headings. Locked (shown, not changed): the host's own settings
    /// in a joined game.
    public static void Menu(Page page, Where where, bool joined = false, string? name = null)
    {
        if (!ImGui.BeginMenu(name ?? page.ToString()))
            return;
        Items(page, where, joined);
        ImGui.EndMenu();
    }

    /// A page's settings (those asked for), drawn into whatever's open (a menu, a window).
    public static void Items(Page page, Where where, bool joined = false, Func<Setting, bool>? only = null)
    {
        var live = Settings.Current;
        var group = "";
        foreach (var setting in SettingList.On(page, where))
        {
            if (only is not null && !only(setting))
                continue;
            if (setting.Group != group && setting.Group.Length > 0)
                ImGui.SeparatorText(setting.Group);
            group = setting.Group;
            var s = setting.Confirmed ? _display ??= live.Clone() : live;
            var locked = joined && setting.Hosted || !setting.IsEnabled(s);
            ImGui.PushID(setting.Label);
            if (Draw(setting, s, locked) && !setting.Confirmed)
            {
                _changed = true;
                setting.Applied?.Invoke();
            }

            ImGui.PopID();
        }

        if (page == Page.Display)
            DisplayApply();
        if (page == Page.Physics && (where & Where.Game) != 0)
        {
            ImGui.Separator();
            if (ImGui.MenuItem("Reset physics to defaults", "", false, !joined))
                ResetPhysics();
        }
    }

    /// One setting's widget; whether it was changed.
    private static bool Draw(Setting setting, Settings s, bool locked)
    {
        switch (setting)
        {
            case Toggle toggle:
            {
                var on = toggle.Get(s);
                if (ImGui.MenuItem(setting.Label, "", ref on, !locked))
                {
                    toggle.Set(s, on);
                    return true;
                }

                return false;
            }
            case Choice choice:
            {
                if (!ImGui.BeginMenu($"{setting.Label}: {choice.Shown(s)}###{setting.Label}", !locked))
                    return false;
                var (names, at, changed) = (choice.Names(s), choice.Get(s), false);
                for (var k = 0; k < names.Length; k++)
                    if (ImGui.MenuItem(names[k], "", k == at, choice.IsAllowed(s, k)) && k != at)
                    {
                        choice.Set(s, k);
                        changed = true;
                    }

                ImGui.EndMenu();
                return changed;
            }
            case Range range:
            {
                var (value, was) = (range.Get(s), range.Get(s));
                Slider("##slider", setting.Label, ref value, range.Min, range.Max, S(260f), "", !locked, v => range.Words(s, v == was ? v : range.Snap(v)));
                if (value == was)
                    return false;
                var snapped = range.Snap(value);
                if (snapped == was)
                    return false;
                range.Set(s, snapped);
                return true;
            }
            default:
                return false;
        }
    }

    /// The display's Apply (the copy put into effect, and the old kept to go back to), and while a change waits to be kept, Keep and
    /// how long till it's put back.
    private static void DisplayApply()
    {
        ImGui.Separator();
        if (DisplayWaiting)
        {
            if (ImGui.MenuItem("Keep these settings"))
                KeepDisplay();
            if (ImGui.MenuItem($"Put back ({DisplaySecondsLeft})"))
                RevertDisplay();
            return;
        }

        if (ImGui.MenuItem("Apply", "", false, DisplayPending))
            ApplyDisplay();
    }

    /// The display's settings as they're being chosen, here and in the main menu's Settings alike.
    public static Settings DisplayDraft => _display ??= Settings.Current.Clone();

    /// A display change chosen and not yet applied.
    public static bool DisplayPending => _kept is null && !SameDisplay(DisplayDraft, Settings.Current);

    /// A display change applied and waiting to be kept, and how many seconds are left till it's put back.
    public static bool DisplayWaiting => _kept is not null;
    public static int DisplaySecondsLeft => Math.Max(0, (int)Math.Ceiling(_revertAt - RailWerkz.UI.Anim.Tween.Now));

    public static void ApplyDisplay()
    {
        if (!DisplayPending)
            return;
        _kept = Settings.Current.Clone();
        CopyDisplay(DisplayDraft, Settings.Current);
        _revertAt = RailWerkz.UI.Anim.Tween.Now + KeepSeconds;
    }

    /// The display's copy dropped (a change chosen and not applied forgotten), and one waiting to be kept put back.
    public static void DropDisplay()
    {
        RevertDisplay();
        _display = null;
    }

    /// A live setting changed elsewhere (the main menu's rows): put into effect and saved as these are.
    public static void Changed(Setting setting)
    {
        _changed = true;
        setting.Applied?.Invoke();
    }

    /// The physics put back as they come.
    public static void ResetPhysics()
    {
        Settings.Current.Physics = new PhysicsTuning();
        _changed = true;
    }

    /// Once a frame, after the menus: a change saved once the mouse is let go of; a display change not kept in time put back.
    public static void Update()
    {
        if (_kept is not null && RailWerkz.UI.Anim.Tween.Now >= _revertAt)
            RevertDisplay();
        if (_changed && !ImGui.IsMouseDown(ImGuiMouseButton.Left))
        {
            Settings.Save();
            _changed = false;
        }
    }

    public static void KeepDisplay()
    {
        _kept = null;
        Settings.Save();
    }

    public static void RevertDisplay()
    {
        if (_kept is null)
            return;
        CopyDisplay(_kept, Settings.Current);
        _display = Settings.Current.Clone();
        _kept = null;
    }

    private static bool SameDisplay(Settings a, Settings b) =>
        (a.WindowMode, a.FullscreenDevice, a.FullscreenWidth, a.FullscreenHeight, a.FullscreenRefresh) ==
        (b.WindowMode, b.FullscreenDevice, b.FullscreenWidth, b.FullscreenHeight, b.FullscreenRefresh);

    private static void CopyDisplay(Settings from, Settings to) =>
        (to.WindowMode, to.FullscreenDevice, to.FullscreenWidth, to.FullscreenHeight, to.FullscreenRefresh) =
        (from.WindowMode, from.FullscreenDevice, from.FullscreenWidth, from.FullscreenHeight, from.FullscreenRefresh);
}
