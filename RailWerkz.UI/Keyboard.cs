using Brutal.ImGuiApi;

namespace RailWerkz.UI;

/// The deck's keys and pointer (the screens' own, under ImGui's windows), and how much was typed, told by the app from the window's
/// character events.
public static class Keyboard
{
    public static void Feed() => TypedCount++;

    /// Set by the app while something above the deck (an ImGui window) has the pointer: the deck's menus ignore it.
    public static bool PointerBlocked { get; set; }

    /// Set while a text field above the deck has the keyboard: the deck ignores keys and typing.
    public static bool KeysBlocked { get; set; }

    /// The keys and the pointer held from everything drawn after this, this frame (the world and the windows under a cover; the
    /// cover's window, over the whole screen and in front, keeps ImGui's windows from the pointer too).
    public static void Hold()
    {
        (KeysBlocked, PointerBlocked) = (true, true);
        var owner = ImGui.GetID("##held"u8);
        // (The keyboard's and the gamepad's keys only: the mouse's buttons, named keys too, are left to the cover's window.)
        for (var key = ImGuiKey.NamedKey_BEGIN; key < ImGuiKey.MouseLeft; key++)
            ImGui.Internal.SetKeyOwner(key, owner, (ImGuiInputFlags)Brutal.ImGuiApi.Internal.ImGuiInputFlagsPrivate.LockThisFrame);
    }

    /// The frame's typing done with.
    public static void EndFrame() => TypedCount = 0;

    /// How many characters were typed this frame.
    public static int TypedCount { get; private set; }

    public static bool Pressed(ImGuiKey key, bool repeat = false) => !KeysBlocked && ImGui.IsKeyPressed(key, repeat);

    /// A left click meant for the deck.
    public static bool Clicked() => !PointerBlocked && ImGui.IsMouseClicked(ImGuiMouseButton.Left);
}
