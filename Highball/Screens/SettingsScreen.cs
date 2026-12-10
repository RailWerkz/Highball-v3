using Brutal.ImGuiApi;
using Highball.App;
using Highball.Options;
using RailWerkz.Core.Settings;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// Settings: its tabs stacked down the left (General, Display, Graphics, Audio, Keybinds), the open one's rows in a panel beside them
/// under their headings (Tab and Shift+Tab, or a click, change tab). Each change is put into effect at once and saved, as the menu bars'
/// are (SettingMenus); the display's own are chosen first, then Apply puts them into effect, and they're put back by themselves unless
/// they're kept in time. The time and the weather are a game's (Time & Weather), not here.
public sealed class SettingsScreen : MenuScreen
{
    /// The tabs down the left (each its own list of rows), and the one open.
    private readonly (string Name, Menu Menu)[] _tabs;
    private int _tab;

    /// The tab the pointer's on (-1: none), so it sounds once as it lands on one, as a button does.
    private int _tabUnder = -1;

    /// The Keybinds tab's (every context's binds, the editor's too), drawn in the panel.
    private readonly KeybindsWindow _keybinds = new(Input.Context.Global, Input.Context.View, Input.Context.Camera, Input.Context.Driving,
        Input.Context.Editor);
    private const int DisplayTab = 1, KeybindsTab = 4;

    protected override string Title => "Settings";

    public SettingsScreen()
    {
        var (general, display, graphics, audio) = (new Menu(), new Menu(), new Menu(), new Menu());
        _tabs = [("General", general), ("Display", display), ("Graphics", graphics), ("Audio", audio), ("Keybinds", new Menu())];

        // (Each row's setting as SettingList has it: General's tab carries the Physics and View pages under their own headings.)
        SettingRows.Add(general, Page.General);
        SettingRows.Add(general, Page.Physics);
        general.Add(new MenuItem { Label = "Reset physics to defaults", OnSelect = SettingMenus.ResetPhysics });
        SettingRows.Add(general, Page.View);
        SettingRows.Add(display, Page.Display);
        SettingRows.Add(graphics, Page.Graphics);
        SettingRows.Add(audio, Page.Audio);
        foreach (var (_, menu) in _tabs)
            menu.Open();
    }

    /// On the Display tab: Apply for a change chosen, then Keep while it waits, with Put back and the seconds left beside it.
    protected override string? Primary => _tab != DisplayTab ? null : SettingMenus.DisplayWaiting ? "Keep" : "Apply";
    protected override bool PrimaryEnabled => SettingMenus.DisplayWaiting || SettingMenus.DisplayPending;
    protected override string? Secondary => _tab == DisplayTab && SettingMenus.DisplayWaiting ? $"Put back ({SettingMenus.DisplaySecondsLeft})" : null;

    protected override void OnPrimary()
    {
        if (SettingMenus.DisplayWaiting)
            SettingMenus.KeepDisplay();
        else
            SettingMenus.ApplyDisplay();
    }

    protected override void OnSecondary() => SettingMenus.RevertDisplay();

    /// Leaving puts back a display change not kept, and forgets one not applied.
    protected override void Back()
    {
        SettingMenus.DropDisplay();
        base.Back();
    }

    public override void Update(float dt)
    {
        SettingMenus.Update();
        // (On the Keybinds tab, the keys read there first; a key being bound, nothing else takes it, Escape included.)
        if (_tab == KeybindsTab)
            _keybinds.Listen();
        if (_keybinds.Capturing)
            return;
        if (Keyboard.Pressed(ImGuiKey.Tab, true))
            Pick(_tab + (ImGui.GetIO().KeyShift ? -1 : 1));
        _tabs[_tab].Menu.Update();
        base.Update(dt);
    }

    private void Pick(int tab)
    {
        if (_tab == KeybindsTab)
            _keybinds.Leave();
        _tab = (tab + _tabs.Length) % _tabs.Length;
        Sfx.Toggle();
    }

    /// The tabs stacked down the left, as wide as the way back under them; the open tab's rows in a panel beside them, no wider than
    /// they read well.
    protected override void DrawPage(ImDrawListPtr draw, float2 min, float2 max)
    {
        var (tabWidth, tabHeight, gap) = (S(260f), S(44f), S(6f));
        var under = -1;
        for (var i = 0; i < _tabs.Length; i++)
        {
            var top = min.Y + i * (tabHeight + gap);
            var (tabMin, tabMax) = (new float2(min.X, top), new float2(min.X + tabWidth, top + tabHeight));
            var hovered = Frame.Over(tabMin, tabMax);
            Frame.Panel(draw, tabMin, tabMax);
            if (i == _tab)
                Frame.Lit(draw, tabMin, tabMax);
            else if (hovered)
                Frame.Hovered(draw, tabMin, tabMax);
            var text = Frame.CapsSize(Frame.TextSize, _tabs[i].Name);
            Frame.Caps(draw, Frame.TextSize, new float2(tabMin.X + S(16f), (tabMin.Y + tabMax.Y - text.Y) * 0.5f),
                i == _tab || hovered ? Rgba.White : Frame.Words, _tabs[i].Name);
            if (hovered)
            {
                under = i;
                ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                if (Keyboard.Clicked() && i != _tab)
                    Pick(i);
            }
        }

        if (under >= 0 && under != _tabUnder && Frame.MouseMoved)
            Sfx.Hover();
        _tabUnder = under;

        var left = min.X + tabWidth + S(24f);
        var width = MathF.Min(max.X - left, S(1000f));
        if (_tab == KeybindsTab)
            _keybinds.DrawIn(new float2(left, min.Y), new float2(left + width, max.Y));
        else
            _tabs[_tab].Menu.Draw(draw, new float2(left, min.Y), new float2(left + width, max.Y));
    }
}
