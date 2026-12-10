using System.Text;
using Brutal.ImGuiApi;

namespace RailWerkz.UI;

/// Typed characters, fed by the app from the window's character events, for the deck's text fields.
public static class Keyboard
{
    private static readonly Queue<char> Typed = new();

    public static void Feed(uint codepoint)
    {
        if (codepoint is >= 32 and < 127)
            Typed.Enqueue((char)codepoint);
        TypedCount++;
    }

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

    /// Drops what nobody read this frame.
    public static void EndFrame()
    {
        Typed.Clear();
        TypedCount = 0;
    }

    /// How many characters were typed this frame (whatever took them: the deck's fields or ImGui's text boxes).
    public static int TypedCount { get; private set; }

    public static bool Pressed(ImGuiKey key, bool repeat = false) => !KeysBlocked && ImGui.IsKeyPressed(key, repeat);

    /// A left click meant for the deck.
    public static bool Clicked() => !PointerBlocked && ImGui.IsMouseClicked(ImGuiMouseButton.Left);

    /// Edits text with what was typed; true when Return is pressed.
    public static bool Edit(ref string text, int maxLength, Func<char, bool>? allow = null)
    {
        if (KeysBlocked)
        {
            Typed.Clear();
            return false;
        }

        var builder = new StringBuilder(text);
        var changed = false;

        while (Typed.Count > 0)
        {
            var c = Typed.Dequeue();
            if (builder.Length < maxLength && (allow is null || allow(c)))
            {
                builder.Append(c);
                changed = true;
                Sfx.Tick();
            }
        }

        if (ImGui.IsKeyPressed(ImGuiKey.Backspace, true) && builder.Length > 0)
        {
            builder.Length--;
            changed = true;
            Sfx.Tick();
        }

        if (changed)
            text = builder.ToString();

        return ImGui.IsKeyPressed(ImGuiKey.Enter, false) || ImGui.IsKeyPressed(ImGuiKey.KeypadEnter, false);
    }
}
