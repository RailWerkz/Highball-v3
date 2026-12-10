using Brutal.ImGuiApi;

namespace RailWerkz.UI;

/// The menus' sounds for ImGui's own controls (the game's and the editor's windows: buttons, lists, levers, menus): the pointer moving
/// onto one, one pressed, and typing into a text box. A control that sounds as it's moved instead (a lever, a slider: Quiet) is pressed
/// without a sound. Update once a frame, after every screen and window's drawn.
public static class WidgetSounds
{
    private static ImGuiID _hovered, _active, _quiet;

    /// Whether a control took the press since the mouse went down (a button sounds as it's pressed; a menu's item, which only acts as
    /// the mouse comes up over it and never takes the press, sounds then instead).
    private static bool _held;

    /// Whether the press being made isn't sounded, down or up (Silent).
    private static bool _silent;

    /// The mouse's press now isn't sounded, going down or coming up: it's on nothing (a canvas's background), or a drag.
    public static void Silent() => _silent = true;

    /// Called after a control that makes its own sound as it's moved: pressing it isn't sounded.
    public static void Quiet()
    {
        if (ImGui.IsItemActivated())
            _quiet = ImGui.GetItemID();
    }

    public static void Update()
    {
        var hovered = ImGui.Internal.GetHoveredID();
        if (hovered != _hovered && hovered != default(ImGuiID) && Frame.MouseMoved)
            Sfx.Hover();
        _hovered = hovered;

        if (ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            _held = false;
        var active = ImGui.Internal.GetActiveID();
        if (active != default(ImGuiID) && ImGui.IsMouseDown(ImGuiMouseButton.Left))
            _held = true;
        if (active != _active && active != default(ImGuiID) && active != _quiet && !_silent && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            Sfx.Select();
        _active = active;

        // (A menu bar's menu opened, or a menu's item picked: they act as the mouse comes up over them, never taking the press.)
        if (ImGui.IsMouseReleased(ImGuiMouseButton.Left) && !_held && !_silent && hovered != default(ImGuiID))
            Sfx.Select();
        if (!ImGui.IsMouseDown(ImGuiMouseButton.Left))
            _silent = false;

        // (Typing into one of ImGui's text boxes ticks as the deck's own fields do: Keyboard.Edit.)
        var io = ImGui.GetIO();
        if (io.WantTextInput && (Keyboard.TypedCount > 0 || ImGui.IsKeyPressed(ImGuiKey.Backspace, true) || ImGui.IsKeyPressed(ImGuiKey.Delete, true)))
            Sfx.Tick();
    }
}
