using Brutal.ImGuiApi;
using Highball.App;
using Highball.Input;
using RailWerkz.Core.Settings;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// Keybinds (the menu bar's Controls menu, and the main menu Settings' Keybinds tab): every bind there is (Bindings), a tab for each
/// context, under its heading, each with two keys. A key clicked waits for the next key or mouse button pressed (with whatever modifiers are held; a
/// modifier pressed and let go alone is taken itself), Escape giving up, Backspace or Delete leaving it unbound. A key another bind it
/// could clash with already has is shown with it. Search keeps the binds whose name, heading or keys have what's typed, whichever tab
/// they're on; a key or mouse
/// button pressed while it's in front picks out the binds that have it and goes to the first. Each row put back to its defaults, or all
/// of them. Saved as it's changed.
public sealed class KeybindsWindow
{
    private readonly MiddleWindow _window = new();
    private bool _shown;

    /// The tab it's on (its place in the contexts listed).
    private int _tab;

    /// The bind and which of its two keys is waiting for a key, whether a key other than a modifier's been pressed since, and the frame
    /// it last took one (the key not passed on to the screen that frame either).
    private (string Id, int Slot)? _waiting;
    private bool _pressedOther;
    private int _tookAt = -1;

    /// The contexts listed: the game's or the editor's.
    private readonly Context[] _contexts;

    /// What's searched for; the key last pressed to find its binds, and whether to go to the first of them.
    private readonly ImInputString _search = new(64, ""u8);
    private ImGuiKey _found = ImGuiKey.None;
    private bool _goTo;

    /// Whether it was in front last frame (its own keys, not the screen's), and whether it's a page's (always in front) or a window.
    private bool _front, _page;

    public KeybindsWindow(params Context[] contexts) =>
        _contexts = contexts.Length > 0 ? contexts : [Context.Global, Context.View, Context.Camera, Context.Driving];

    /// Waiting for a key, or taking one this frame: the screen's keys and pointer held.
    public bool Capturing => _waiting is not null || _tookAt == ImGui.GetFrameCount();

    /// In front (or capturing): the screen's own keys left alone, the keys pressed being looked up here.
    public bool WantsKeys => Capturing || _front;

    public bool Shown
    {
        get => _shown;
        set
        {
            if (value == _shown)
                return;
            (_shown, _waiting, _found) = (value, null, ImGuiKey.None);
            Sfx.Toggle();
        }
    }

    /// Once a frame, before the screen holds its keys (a key held from ImGui can't be read): the key waited for taken, or one pressed
    /// looked up. Then a game or the editor holds its keys while it's Capturing, and leaves them alone while it WantsKeys.
    public void Listen()
    {
        if (!_shown && !_page)
        {
            _waiting = null;
            return;
        }

        if (_waiting is not null)
            Capture();
        else if (_front && !ImGui.GetIO().WantTextInput)
            Find();
    }

    public void Draw()
    {
        _page = false;
        if (!_shown)
        {
            _front = false;
            return;
        }

        var open = _window.Begin("Keybinds###keybinds", ImGui.GetIO().DisplaySize, new float2(960f, 640f), true, ref _shown, out var draw, out var at, out var k, out var box);
        _front = open && ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows);
        if (open)
            Binds(draw, at, box, k, MiddleWindow.Name(draw, at, k, "Keybinds") + 26f * k);
        _window.End();
        if (!_shown)
            (_waiting, _found) = (null, ImGuiKey.None);
    }

    /// The same, filling the given room of a page (the main menu's Settings) on its panel, rather than in a window of its own; always in
    /// front while it's shown.
    public void DrawIn(float2 min, float2 max)
    {
        (_page, _front) = (true, true);
        ImGui.SetNextWindowPos(min);
        ImGui.SetNextWindowSize(max - min);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(0f, 0f));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 0f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
        PopOut.KeepNextIn();
        var k = S(1f);
        ImGui.PushFont(WordFont, 14f * k);
        ImGui.Begin("##keybindspage", ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoDocking | ImGuiWindowFlags.NoBackground);
        var draw = ImGui.GetWindowDrawList();
        Bevel(draw, min, max, Surface.WithAlpha(1f), false);
        Binds(draw, min, max - min, k, min.X + MiddleWindow.Margin * k);
        ImGui.End();
        ImGui.PopFont();
        ImGui.PopStyleVar(3);
    }

    /// The page's left (another tab open): nothing waits for a key.
    public void Leave() => (_page, _front, _waiting) = (false, false, null);

    /// Its tabs (from so far across), Search and Reset all, then the binds of the tab it's on in their groups; those searched for, if any,
    /// whichever tab they're on.
    private void Binds(ImDrawListPtr draw, float2 at, float2 box, float k, float tabs)
    {
        const float Margin = MiddleWindow.Margin;
        var words = _search.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        // (A key pressed to find its binds: the tab they're on, where they're not on this one.)
        if (_goTo && words.Length == 0 && !Has(_contexts[_tab]) && Array.FindIndex(_contexts, Has) is var other and >= 0)
            _tab = other;
        var (picked, _) = Instruments.Tabs(draw, "keytab", words.Length > 0 ? -1 : _tab, new float2(tabs, at.Y + 11f * k), k, [.. _contexts.Select(ContextName)]);
        if (picked >= 0 && (picked != _tab || words.Length > 0))
        {
            (_tab, words) = (picked, []);
            _search.SetValue("");
        }

        var (top, right) = (at.Y + 52f * k, at.X + box.X - Margin * k);
        if (Instruments.Box(draw, "##keysearch", _search, new float2(at.X + Margin * k, top), new float2(right - 123f * k, top + Column.Tall * k), k, "Search"))
            _found = ImGuiKey.None;
        if (Instruments.Key(draw, "##resetall", "Reset all", new float2(right - 120f * k, top), new float2(right, top + Column.Tall * k), k, false))
        {
            foreach (var bind in Bindings.All.Where(b => _contexts.Contains(b.Context)))
                Bindings.Reset(bind.Id);
            Settings.Save();
        }

        var from = new float2(at.X + Margin * k, top + 33f * k);
        ImGui.SetCursorScreenPos(from);
        ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarSize, 7f * k);
        if (ImGui.BeginChild("##keybindslist", new float2(right - from.X, MathF.Max(at.Y + box.Y - 8f * k - from.Y, 1f))))
        {
            var (list, y, wide) = (ImGui.GetWindowDrawList(), ImGui.GetCursorScreenPos().Y, right - from.X - 8f * k);
            foreach (var context in words.Length > 0 ? _contexts : [_contexts[_tab]])
            {
                var group = "";
                foreach (var bind in Bindings.All.Where(b => b.Context == context && Matches(b, words)))
                {
                    if (bind.Group != group)
                    {
                        group = bind.Group;
                        y += 9f * k;
                        list.AddText(PlateFont, 16.5f * k * HeadingScale, new float2(from.X, y), Accent, words.Length > 0 && ContextName(context) != group ? $"{ContextName(context)}, {group}" : group);
                        y += 23f * k;
                    }

                    Row(list, bind, new float2(from.X, y), wide, k);
                    y += Column.Pitch * k;
                }
            }

            ImGui.SetCursorScreenPos(new float2(from.X, y));
            ImGui.Dummy(new float2(1f, 4f * k));
        }

        ImGui.EndChild();
        ImGui.PopStyleVar();
        _goTo = false;

        bool Has(Context context) => Bindings.All.Any(b => b.Context == context && Bindings.Keys(b.Id).Any(c => c.Key == _found));
    }

    /// Whether a bind has every word searched for in its name, its heading, its context's name or its keys.
    private bool Matches(Bindable bind, string[] words)
    {
        if (words.Length == 0)
            return true;
        var keys = string.Join(' ', Bindings.Keys(bind.Id).Select(k => k.ToString()));
        var all = $"{bind.Label} {bind.Group} {ContextName(bind.Context)} {keys}";
        return words.All(w => all.Contains(w, StringComparison.OrdinalIgnoreCase));
    }

    /// A bind's row: its name, its two keys (each a button that waits for a key), and its reset; picked out if it has the key last
    /// pressed to find, and gone to if it's the first of them.
    private void Row(ImDrawListPtr draw, Bindable bind, float2 at, float wide, float k)
    {
        const float Key = 170f, Reset = 84f;
        ImGui.PushID(bind.Id);
        var keys = Bindings.Keys(bind.Id);
        if (_found != ImGuiKey.None && keys.Any(c => c.Key == _found))
        {
            draw.AddRectFilled(at - new float2(0f, 2f * k), at + new float2(wide, 30f * k), Accent.WithAlpha(0.28f));
            if (_goTo)
            {
                ImGui.SetCursorScreenPos(at);
                ImGui.SetScrollHereY(0.3f);
                _goTo = false;
            }
        }

        var x = at.X + wide - (Key * 2f + Reset + 6f) * k;
        // (Its name, in from its group's; and beside it, any bind it clashes with.)
        var name = at + new float2(14f, 5f) * k;
        Instruments.Clipped(draw, WordFont, 15f * k, name, x - 8f * k, Text, bind.Label);
        name.X += Canvas.TextSize(WordFont, 15f * k, bind.Label).X + 14f * k;
        for (var slot = 0; slot < 2; slot++)
        {
            var waiting = _waiting is var (id, which) && id == bind.Id && which == slot;
            var chord = slot < keys.Length ? keys[slot] : (KeyChord?)null;
            var clash = chord is { } c ? Bindings.Clashes(c, bind.Context, bind.Id).FirstOrDefault() : null;
            var a = new float2(x + slot * (Key + 3f) * k, at.Y);
            var b = a + new float2(Key, Column.Tall) * k;
            if (Instruments.Key(draw, $"##{slot}", "", a, b, k, waiting))
                (_waiting, _pressedOther, _found) = ((bind.Id, slot), false, ImGuiKey.None);
            var words = waiting ? Waiting() : chord?.ToString() ?? "";
            var box = Canvas.TextSize(Mono, 14f * k, words);
            draw.AddText(Mono, 14f * k, (a + b - box) * 0.5f, waiting ? Accent : clash is not null ? Stop : Text, words);
            if (clash is null || waiting)
                continue;
            var also = $"Also {clash.Label}";
            Instruments.Clipped(draw, WordFont, 14f * k, name + new float2(0f, k), x - 8f * k, Stop, also);
            name.X += Canvas.TextSize(WordFont, 14f * k, also).X + 14f * k;
        }

        if (Settings.Current.Keybinds.ContainsKey(bind.Id) && Instruments.Key(draw, "##reset", "Reset", new float2(at.X + wide - Reset * k, at.Y), new float2(at.X + wide, at.Y + Column.Tall * k), k, false))
        {
            Bindings.Reset(bind.Id);
            Settings.Save();
        }

        ImGui.PopID();
    }

    /// A key waited for: the modifiers held so far, the key still to come ("Ctrl+Shift+..."), or nothing held yet.
    private static string Waiting()
    {
        var io = ImGui.GetIO();
        var held = (io.KeyCtrl ? "Ctrl+" : "") + (io.KeyShift ? "Shift+" : "") + (io.KeyAlt ? "Alt+" : "");
        return held.Length > 0 ? held + "..." : "Press a key";
    }

    /// The key waited for: the first pressed (not a modifier) with the modifiers held; a modifier let go with nothing else pressed,
    /// itself. Escape gives up; Backspace or Delete leaves the key unbound.
    private void Capture()
    {
        if (_waiting is not var (id, slot))
            return;
        var io = ImGui.GetIO();
        if (ImGui.IsKeyPressed(ImGuiKey.Escape, false))
        {
            (_waiting, _tookAt) = (null, ImGui.GetFrameCount());
            Sfx.Back();
            return;
        }

        if (ImGui.IsKeyPressed(ImGuiKey.Backspace, false) || ImGui.IsKeyPressed(ImGuiKey.Delete, false))
        {
            Put(id, slot, null);
            Sfx.Back();
            return;
        }

        foreach (var key in Keys)
        {
            if (Modifiers.Contains(key))
            {
                if (ImGui.IsKeyReleased(key) && !_pressedOther)
                {
                    Put(id, slot, new KeyChord(key));
                    Sfx.Select();
                    return;
                }

                continue;
            }

            if (ImGui.IsKeyPressed(key, false))
            {
                _pressedOther = true;
                Put(id, slot, new KeyChord(key, io.KeyCtrl, io.KeyShift, io.KeyAlt));
                Sfx.Select();
                return;
            }
        }
    }

    /// A key or mouse button pressed (not the left button, which works the window, nor Escape): its binds picked out, the first gone to.
    private void Find()
    {
        foreach (var key in Keys)
            if (ImGui.IsKeyPressed(key, false))
            {
                (_found, _goTo) = (key, true);
                return;
            }
    }

    /// A bind's key in a slot set (none: unbound there), and saved.
    private void Put(string id, int slot, KeyChord? chord)
    {
        var keys = Bindings.Keys(id).ToList();
        while (keys.Count <= slot)
            keys.Add(default);
        if (chord is { } c)
            keys[slot] = c;
        else
            keys.RemoveAt(slot);
        Bindings.Set(id, [.. keys.Where(k => k.Key != ImGuiKey.None).Distinct()]);
        Settings.Save();
        (_waiting, _tookAt) = (null, ImGui.GetFrameCount());
    }

    private static string ContextName(Context context) => context switch
    {
        Context.Global => "Game",
        Context.View => "View",
        Context.Camera => "Camera",
        Context.Driving => "Driving",
        _ => "Editor",
    };

    private static readonly ImGuiKey[] Modifiers =
        [ImGuiKey.LeftCtrl, ImGuiKey.RightCtrl, ImGuiKey.LeftShift, ImGuiKey.RightShift, ImGuiKey.LeftAlt, ImGuiKey.RightAlt];

    /// The mouse's buttons a bind can have (not the left, which works the windows).
    private static readonly ImGuiKey[] MouseButtons = [ImGuiKey.MouseRight, ImGuiKey.MouseMiddle, ImGuiKey.MouseX1, ImGuiKey.MouseX2];

    /// The keyboard's keys (not a gamepad's or the modifier flags), then the mouse's buttons, modifiers last.
    private static readonly ImGuiKey[] Keys =
    [
        .. Enum.GetValues<ImGuiKey>().Distinct().Where(k =>
        {
            var name = k.ToString();
            return k != ImGuiKey.None && !Modifiers.Contains(k) && !name.StartsWith("Mouse") && !name.StartsWith("Gamepad") && !name.StartsWith("Mod")
                   && !name.StartsWith("Reserved") && !name.StartsWith("NamedKey") && !name.Contains("COUNT") && !name.StartsWith("Im")
                   && k != ImGuiKey.Escape && k != ImGuiKey.Backspace && k != ImGuiKey.Delete && !name.Contains("Super") && name != "Menu";
        }),
        .. MouseButtons,
        .. Modifiers,
    ];
}
