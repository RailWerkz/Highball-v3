using Brutal.ImGuiApi;

namespace RailWerkz.UI;

/// The menus' sounds for ImGui's own controls (the game's windows: buttons, lists, levers): the pointer moving onto one, and one
/// pressed. A control that sounds as it's moved instead (a lever, a slider: Quiet) is pressed without a sound. Update once a frame,
/// after the windows it's for.
public static class WidgetSounds
{
    private static ImGuiID _hovered, _active, _quiet;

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

        var active = ImGui.Internal.GetActiveID();
        if (active != _active && active != default(ImGuiID) && active != _quiet && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            Sfx.Select();
        _active = active;
    }
}
