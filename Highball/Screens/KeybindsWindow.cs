using Brutal.ImGuiApi;
using Highball.App;
using Highball.Input;
using RailWerkz.Core.Settings;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// Keybinds (the menu bar's Controls menu, and the main menu Settings' Keybinds tab): every bind there is (Bindings), under its context
/// and heading, each with two keys. A key clicked waits for the next key or mouse button pressed (with whatever modifiers are held; a
/// modifier pressed and let go alone is taken itself), Escape giving up, Backspace or Delete leaving it unbound. A key another bind it
/// could clash with already has is shown with it. Search keeps the binds whose name, heading or keys have what's typed; a key or mouse
/// button pressed while it's in front picks out the binds that have it and goes to the first. Each row put back to its defaults, or all
/// of them. Saved as it's changed.
public sealed class KeybindsWindow
{
    private bool _shown;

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

    /// The type's size the binds are written in (their headings larger).
    private float _size;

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

        ImGui.SetNextWindowSize(new float2(S(620f), S(640f)), ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowPos(ImGui.GetIO().DisplaySize * 0.5f, ImGuiCond.FirstUseEver, new float2(0.5f, 0.5f));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(S(14f), S(12f)));
        var open = ImGui.Begin("Keybinds", ref _shown, ImGuiWindowFlags.NoCollapse);
        ImGui.PopStyleVar();
        if (!open)
        {
            _front = false;
            ImGui.End();
            return;
        }

        _front = ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows);
        Binds();
        ImGui.End();
    }

    /// The same, filling the given room of a page (the main menu's Settings) on its panel, rather than in a window of its own; always in
    /// front while it's shown.
    public void DrawIn(float2 min, float2 max)
    {
        (_page, _front) = (true, true);
        ImGui.SetNextWindowPos(min);
        ImGui.SetNextWindowSize(max - min);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(S(18f), S(16f)));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
        ImGui.PushStyleColor(ImGuiCol.WindowBg, Surface.WithAlpha(0.9f).Float4);
        PopOut.KeepNextIn();
        ImGui.Begin("##keybindspage", ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoDocking);
        ImGui.PopStyleColor();
        ImGui.PopStyleVar(2);
        Binds();
        ImGui.End();
    }

    /// The page's left (another tab open): nothing waits for a key.
    public void Leave() => (_page, _front, _waiting) = (false, false, null);

    /// Search and Reset all, then each context's binds in a table under its name, in their groups (those searched for, if any).
    private void Binds()
    {
        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X - S(100f));
        if (ImGui.InputTextWithHint("##keysearch"u8, "Search"u8, _search, ImGuiInputTextFlags.None, null, IntPtr.Zero))
            _found = ImGuiKey.None;
        ImGui.SameLine();
        if (ImGui.Button("Reset all", new float2(-1f, 0f)))
        {
            foreach (var bind in Bindings.All.Where(b => _contexts.Contains(b.Context)))
                Bindings.Reset(bind.Id);
            Settings.Save();
        }

        _size = ImGui.GetFontSize();
        var words = _search.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var keyWidth = S(150f);
        ImGui.BeginChild("##keybindslist", new float2(0f, 0f));
        foreach (var context in _contexts)
        {
            var binds = Bindings.All.Where(b => b.Context == context && Matches(b, words)).ToArray();
            if (binds.Length == 0)
                continue;
            // (The context's name largest, each group's under it larger than the binds' own names.)
            ImGui.PushFont(Heavy, _size * 1.45f);
            ImGui.SeparatorText(ContextName(context));
            ImGui.PopFont();
            // (Room round each cell, the outer edges too, so nothing's against the rows' edges.)
            ImGui.PushStyleVar(ImGuiStyleVar.CellPadding, new float2(S(12f), S(5f)));
            var table = ImGui.BeginTable($"##binds{context}", 4, ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.RowBg | ImGuiTableFlags.PadOuterX);
            ImGui.PopStyleVar();
            if (!table)
                continue;
            ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed, keyWidth);
            ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed, keyWidth);
            ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed, S(60f));
            var group = "";
            foreach (var bind in binds)
            {
                if (bind.Group != group)
                {
                    group = bind.Group;
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    ImGui.PushFont(Bold, _size * 1.25f);
                    ImGui.TextColored(Text.Float4, group);
                    ImGui.PopFont();
                }

                Row(bind, keyWidth);
            }

            ImGui.EndTable();
        }

        ImGui.EndChild();
        _goTo = false;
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
    private void Row(Bindable bind, float keyWidth)
    {
        ImGui.PushID(bind.Id);
        ImGui.TableNextRow();
        var keys = Bindings.Keys(bind.Id);
        if (_found != ImGuiKey.None && keys.Any(k => k.Key == _found))
        {
            ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg1, ImGui.GetColorU32(Accent.WithAlpha(0.28f).Float4));
            if (_goTo)
            {
                ImGui.SetScrollHereY(0.3f);
                _goTo = false;
            }
        }

        ImGui.TableNextColumn();
        // (Each bind's name in from its group's heading.)
        ImGui.Indent(S(14f));
        ImGui.AlignTextToFramePadding();
        ImGui.Text(bind.Label);
        ImGui.Unindent(S(14f));
        for (var slot = 0; slot < 2; slot++)
        {
            ImGui.TableNextColumn();
            var waiting = _waiting is var (id, at) && id == bind.Id && at == slot;
            var chord = slot < keys.Length ? keys[slot] : (KeyChord?)null;
            var words = waiting ? Waiting() : chord?.ToString() ?? "";
            var clash = chord is { } c && Bindings.Clashes(c, bind.Context, bind.Id).FirstOrDefault() is { } other ? other : null;
            if (clash is not null)
                ImGui.PushStyleColor(ImGuiCol.Text, Stop.Float4);
            if (ImGui.Button($"{words}##{slot}", new float2(keyWidth, 0f)))
                (_waiting, _pressedOther, _found) = ((bind.Id, slot), false, ImGuiKey.None);
            if (clash is not null)
            {
                ImGui.PopStyleColor();
                ImGui.SetItemTooltip($"Also {clash.Group}: {clash.Label}");
            }
        }

        ImGui.TableNextColumn();
        var changed = Settings.Current.Keybinds.ContainsKey(bind.Id);
        if (ImGui.SmallButton("Reset") && changed)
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
