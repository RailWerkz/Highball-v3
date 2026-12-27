using Brutal.ImGuiApi;
using Highball.App;
using Highball.Options;
using RailWerkz.Core.Settings;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// Settings: its pages' names beside its own (General, Display, Graphics, Audio, Keybinds; Tab and Shift+Tab, or a click, change page),
/// the open one's settings in columns under their headings. Each change is put into effect at once and saved, as the menu bars' are
/// (SettingMenus); the display's own are chosen first, then Apply puts them into effect, and they're put back by themselves unless
/// they're kept in time. The arrows go from one setting to the next and change it. The time and the weather are a game's (Time &
/// Weather), not here.
public sealed class SettingsScreen : MenuScreen
{
    /// A heading and the settings under it; none given, the key that puts the physics back.
    private sealed record Group(string Name, Setting[] Settings);

    private static readonly string[] Names = ["General", "Display", "Graphics", "Audio", "Keybinds"];
    private const int GeneralTab = 0, DisplayTab = 1, KeybindsTab = 4;

    /// Each page's columns, and how wide each is.
    private readonly (Group[][] Columns, float Wide)[] _pages;
    private int _tab;

    /// The setting the arrows are at, in the order they're listed (-1: they've not been used; past the last: the key under them), and
    /// whether it's to be brought into sight.
    private int _at = -1;
    private bool _reveal;

    /// The interface's scale while its slider's held: put into effect as it's let go of, so the slider stays under the pointer.
    private float? _scale;

    /// The Keybinds page's (every context's binds, the editor's too).
    private readonly KeybindsWindow _keybinds = new(Input.Context.Global, Input.Context.View, Input.Context.Camera, Input.Context.Driving,
        Input.Context.Editor);

    protected override string Title => "Settings";

    public SettingsScreen()
    {
        var physics = On(Page.Physics);
        var trains = On(Page.General).Where(s => s.Label is "Others may work my trains" or "AI dispatcher").Concat(physics.Where(s => s.Group.Length == 0)).ToArray();
        Group[] general = [new("Interface", [.. On(Page.General).Except(trains), .. On(Page.View)]), new("Trains", trains)];
        _pages =
        [
            (Columns([.. general, .. Grouped(physics)], ["Interface", "Trains", "World"], ["Ride", "Couplers", "Grip and brakes"]), 560f),
            ([[new Group("Screen", On(Page.Display))]], 660f),
            (Columns([.. Grouped(On(Page.Graphics))], ["Quality"], ["Effects", "Weather and light"]), 560f),
            ([[new Group("Volume", On(Page.Audio))]], 660f),
            ([], 0f),
        ];
    }

    private static Setting[] On(Page page) => [.. SettingList.On(page, Where.Front)];

    private static IEnumerable<Group> Grouped(IEnumerable<Setting> settings) =>
        settings.Where(s => s.Group.Length > 0).GroupBy(s => s.Group).Select(g => new Group(g.Key, [.. g]));

    /// The headings named in each column in turn, and every other in the last.
    private static Group[][] Columns(Group[] groups, params string[][] named) =>
        [.. named.Select(names => names.SelectMany(n => groups.Where(g => g.Name == n)).ToArray()), groups.Where(g => !named.Any(names => names.Contains(g.Name))).ToArray()];

    private IEnumerable<Setting> Listed => _pages[_tab].Columns.SelectMany(c => c).SelectMany(g => g.Settings);

    /// The settings one's changed in: the display's copy (made afresh as a change is put back), or the live ones.
    private static Settings Of(Setting setting) => setting.Confirmed ? SettingMenus.DisplayDraft : Settings.Current;

    private static void Changed(Setting setting)
    {
        if (!setting.Confirmed)
            SettingMenus.Changed(setting);
    }

    protected override string? Primary => _tab == DisplayTab && !SettingMenus.DisplayWaiting ? "Apply" : null;
    protected override bool PrimaryEnabled => SettingMenus.DisplayPending;
    protected override void OnPrimary() => SettingMenus.ApplyDisplay();

    /// Leaving puts back a display change not kept, and forgets one not applied.
    protected override void Back()
    {
        SettingMenus.DropDisplay();
        base.Back();
    }

    public override void Update(float dt)
    {
        SettingMenus.Update();
        // (On the Keybinds page, the keys read there first; a key being bound, nothing else takes it, Escape included.)
        if (_tab == KeybindsTab)
            _keybinds.Listen();
        if (_keybinds.Capturing)
            return;
        if (KeysFree && Keyboard.Pressed(ImGuiKey.Tab, true))
        {
            Pick((_tab + (ImGui.GetIO().KeyShift ? -1 : 1) + Names.Length) % Names.Length);
            Sfx.Toggle();
        }

        if (_tab != KeybindsTab)
            Keys();
        base.Update(dt);
    }

    /// The arrows: up and down from setting to setting (over those that can't be changed), left and right (or Enter) changing the one
    /// they're at.
    private void Keys()
    {
        Setting[] all = [.. Listed];
        var count = all.Length + (_tab == GeneralTab ? 1 : 0);
        bool Free(int i) => i >= all.Length || all[i].IsEnabled(Of(all[i]));
        if (Moved() is var by and not 0)
        {
            var to = _at < 0 ? by > 0 ? 0 : count - 1 : (_at + by + count) % count;
            for (var tried = 0; tried < count && !Free(to); tried++)
                to = (to + by + count) % count;
            (_at, _reveal) = (to, true);
            Sfx.Hover();
        }

        if (_at < 0 || !KeysFree || !Free(_at))
            return;
        var enter = Entered() || Keyboard.Pressed(ImGuiKey.Space);
        if (_at == all.Length)
        {
            if (enter)
                Reset();
            return;
        }

        var way = (Keyboard.Pressed(ImGuiKey.RightArrow, true) ? 1 : 0) - (Keyboard.Pressed(ImGuiKey.LeftArrow, true) ? 1 : 0);
        if (way == 0 && enter && all[_at] is Toggle)
            way = 1;
        if (way == 0)
            return;
        var (setting, s) = (all[_at], Of(all[_at]));
        var was = (setting.Shown(s), setting.Meter(s));
        setting.Step(s, way);
        if (was == (setting.Shown(s), setting.Meter(s)))
            return;
        if (setting is Options.Range)
            Sfx.Slider();
        else
            Sfx.Toggle();
        Changed(setting);
    }

    private static void Reset()
    {
        SettingMenus.ResetPhysics();
        Sfx.Select();
    }

    private void Pick(int tab)
    {
        if (tab == _tab)
            return;
        if (_tab == KeybindsTab)
            _keybinds.Leave();
        (_tab, _at, _scale) = (tab, -1, null);
    }

    protected override bool Footed => _tab == DisplayTab;

    protected override void DrawTop(ImDrawListPtr draw, float left, float top, float k)
    {
        if (MenuParts.Tabs(draw, Names, _tab, left, top, k) is var clicked and >= 0)
            Pick(clicked);
    }

    protected override void DrawPage(ImDrawListPtr draw, float2 min, float2 max, float k)
    {
        if (_tab == KeybindsTab)
        {
            _keybinds.DrawIn(min, max);
            return;
        }

        const float Between = 46f, Margin = 32f;
        var (columns, wide) = _pages[_tab];
        MenuParts.Panel(draw, min, max);
        if (MenuParts.Begin($"##settings{_tab}", min + new float2(k, k), max - new float2(k, k), k))
        {
            var list = ImGui.GetWindowDrawList();
            var from = ImGui.GetCursorScreenPos();
            var (index, deepest) = (0, 0f);
            for (var c = 0; c < columns.Length; c++)
            {
                var (x, y) = (from.X + (Margin + c * (wide + Between)) * k, from.Y + 28f * k);
                foreach (var group in columns[c])
                {
                    MenuParts.Heading(list, 23f, new float2(x, y + 14f * k), k, Accent, group.Name);
                    y += 36f * k;
                    foreach (var setting in group.Settings)
                    {
                        Row(list, setting, index == _at, new float2(x, y), wide * k, k);
                        Reveal(index++, y, k);
                        y += 40f * k;
                    }

                    y += 30f * k;
                }

                if (_tab == GeneralTab && c == columns.Length - 1)
                {
                    const string words = "Reset physics to defaults";
                    var across = MenuParts.WordsWide(15f, k, words) + 28f * k;
                    if (index == _at)
                        Mark(list, new float2(x, y), k);
                    if (Instruments.Key(list, "##reset", words, new float2(x, y), new float2(x + across, y + 32f * k), k * MenuParts.Larger, false))
                        SettingMenus.ResetPhysics();
                    Reveal(index, y, k);
                    y += 62f * k;
                }

                deepest = MathF.Max(deepest, y);
            }

            _reveal = false;
            MenuParts.Reach(deepest);
        }

        MenuParts.End();

        if (_tab != DisplayTab || !SettingMenus.DisplayWaiting)
            return;
        var picked = MenuParts.Question(draw, "display", new float2((min.X + (wide + Margin * 2f) * k + max.X) * 0.5f, (min.Y + max.Y) * 0.5f), k, "Keep these display settings?", "Keep", $"Put back ({SettingMenus.DisplaySecondsLeft})");
        if (picked == 0)
            SettingMenus.KeepDisplay();
        else if (picked == 1)
            SettingMenus.RevertDisplay();
    }

    /// The setting the arrows went to brought into sight, where the page scrolls.
    private void Reveal(int index, float y, float k)
    {
        if (!_reveal || index != _at)
            return;
        var (top, tall) = (ImGui.GetWindowPos().Y, ImGui.GetWindowSize().Y);
        if (y < top + 40f * k)
            ImGui.SetScrollY(MathF.Max(ImGui.GetScrollY() + y - top - 40f * k, 0f));
        else if (y + 40f * k > top + tall)
            ImGui.SetScrollY(ImGui.GetScrollY() + y + 44f * k - top - tall);
    }

    private static void Mark(ImDrawListPtr draw, float2 at, float k) => draw.AddRectFilled(at + new float2(-12f, 6f) * k, at + new float2(-9f, 26f) * k, Accent);

    /// One setting: its name, and what it's set with beside it: a tick; keys side by side where each choice's name fits on one, else a
    /// list; a slider.
    private void Row(ImDrawListPtr draw, Setting setting, bool at, float2 min, float width, float k)
    {
        var (s, type) = (Of(setting), k * MenuParts.Larger);
        var (left, right, middle) = (min.X + 216f * k, min.X + width, min.Y + 16f * k);
        var free = setting.IsEnabled(s);
        if (at)
            Mark(draw, min, k);
        ImGui.PushID(setting.Label);
        ImGui.BeginDisabled(!free);
        switch (setting)
        {
            case Toggle toggle:
                if (Instruments.Tick(draw, "##tick", setting.Label, toggle.Get(s), new float2(left, min.Y + k), type).Clicked)
                {
                    toggle.Set(s, !toggle.Get(s));
                    Changed(setting);
                }

                break;
            case Choice choice:
            {
                Name();
                var names = choice.Names(s);
                if (AsKeys(choice, names, right - left, k))
                    KeysOf(draw, choice, names, s, left, right, min.Y, k);
                else
                    Instruments.Drop(draw, "##list", choice.Shown(s), new float2(left, min.Y), new float2(right, min.Y + 32f * k), type, () =>
                    {
                        for (var i = 0; i < names.Length; i++)
                            if (ImGui.Selectable($"{names[i]}##{i}", i == choice.Get(s), choice.IsAllowed(s, i) ? ImGuiSelectableFlags.None : ImGuiSelectableFlags.Disabled) && i != choice.Get(s))
                            {
                                choice.Set(s, i);
                                Changed(setting);
                            }
                    });
                break;
            }
            case Options.Range range:
                Name();
                Slide(draw, range, s, left, right, middle, free, k);
                break;
        }

        ImGui.EndDisabled();
        ImGui.PopID();

        void Name() => MenuParts.Words(draw, 15f, new float2(min.X, middle), k, at ? Text : free ? TextDim : TextFaint, setting.Label);
    }

    /// Whether a choice is keys side by side: a short list whose names fit, always the same one (not a theme's or a grade's, which grow),
    /// put into effect at once.
    private static bool AsKeys(Choice choice, string[] names, float room, float k)
    {
        if (choice.Confirmed || choice.Words is not null || names.Length < 2 || choice.Wrap && names.Length > 3)
            return false;
        var each = (room + 2f * k) / names.Length - 2f * k;
        return names.All(n => MenuParts.WordsWide(14f, k, n) + 10f * k <= each);
    }

    private static void KeysOf(ImDrawListPtr draw, Choice choice, string[] names, Settings s, float left, float right, float top, float k)
    {
        var (gap, now) = (2f * k, choice.Get(s));
        var each = (right - left + gap) / names.Length;
        for (var i = 0; i < names.Length; i++)
        {
            ImGui.BeginDisabled(!choice.IsAllowed(s, i));
            if (Instruments.Key(draw, $"##{i}", names[i], new float2(left + i * each, top), new float2(left + (i + 1) * each - gap, top + 32f * k), k * MenuParts.Larger, i == now, type: 14f) && i != now)
            {
                choice.Set(s, i);
                Changed(choice);
            }

            ImGui.EndDisabled();
        }
    }

    /// A slider along a slot, its figure at its right: it goes where it's clicked or dragged, by its own steps.
    private void Slide(ImDrawListPtr draw, Options.Range range, Settings s, float left, float right, float middle, bool free, float k)
    {
        var (from, to) = (left + 6f * k, right - 78f * k);
        ImGui.SetCursorScreenPos(new float2(left, middle - 16f * k));
        ImGui.InvisibleButton("##slide", new float2(to - left + 6f * k, 32f * k));
        WidgetSounds.Quiet();
        var (held, hovered, scaling) = (ImGui.IsItemActive(), ImGui.IsItemHovered(), range.Label == "Interface scale");
        var value = scaling && _scale is { } waiting ? waiting : range.Get(s);
        if (held)
        {
            var pointed = range.Min + Math.Clamp((ImGui.GetIO().MousePos.X - from) / (to - from), 0f, 1f) * (range.Max - range.Min);
            var next = Nearest(range, s, value, pointed);
            if (next != value)
            {
                Sfx.Slider();
                value = next;
                if (scaling)
                    _scale = value;
                else
                {
                    range.Set(s, value);
                    Changed(range);
                }
            }
        }
        else if (scaling && _scale is { } chosen)
        {
            _scale = null;
            range.Set(s, chosen);
            Changed(range);
        }

        var x = from + (to - from) * Math.Clamp((value - range.Min) / MathF.Max(range.Max - range.Min, 1e-9f), 0f, 1f);
        Bevel(draw, new float2(from, middle - 3f * k), new float2(to, middle + 3f * k), Well, true);
        if (x > from)
            draw.AddRectFilled(new float2(from, middle - 2f * k), new float2(x, middle + 2f * k), free ? Accent : TextFaint);
        Bevel(draw, new float2(x - 5.5f * k, middle - 9f * k), new float2(x + 5.5f * k, middle + 9f * k), held || hovered ? RaisedHover : Raised, false);
        MenuParts.Figures(draw, 14f, new float2(right, middle), k, free ? Accent : TextFaint, range.Words(s, value), Align.Right);
    }

    /// The step of a range nearest a value (its own stepping, where it has one).
    private static float Nearest(Options.Range range, Settings s, float now, float wanted)
    {
        if (range.Stepper is not { } stepper)
            return range.Snap(wanted);
        for (var tried = 0; tried < 200; tried++)
        {
            var next = stepper(s, now, wanted > now ? 1 : -1);
            if (MathF.Abs(next - wanted) >= MathF.Abs(now - wanted))
                break;
            now = next;
        }

        return now;
    }
}
