using Brutal.ImGuiApi;

namespace Highball.Input;

/// A key and the modifiers held with it, as a bind's saved and shown: "Ctrl+Shift+Z", "F1", "Space".
public readonly record struct KeyChord(ImGuiKey Key, bool Ctrl = false, bool Shift = false, bool Alt = false)
{
    /// A chord read from its words (as ToString writes them); none if they aren't one.
    public static KeyChord? Parse(string words)
    {
        var (ctrl, shift, alt) = (false, false, false);
        var parts = words.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
            return null;
        for (var i = 0; i < parts.Length - 1; i++)
            switch (parts[i])
            {
                case "Ctrl": ctrl = true; break;
                case "Shift": shift = true; break;
                case "Alt": alt = true; break;
                default: return null;
            }

        var name = parts[^1];
        if (name.Length == 1 && char.IsDigit(name[0]))
            name = "_" + name;
        return Enum.TryParse<ImGuiKey>(name, out var key) && key != ImGuiKey.None ? new KeyChord(key, ctrl, shift, alt) : null;
    }

    public override string ToString()
    {
        var name = Key.ToString();
        if (name.Length == 2 && name[0] == '_')
            name = name[1..];
        return (Ctrl ? "Ctrl+" : "") + (Shift ? "Shift+" : "") + (Alt ? "Alt+" : "") + name;
    }

    /// Its own modifiers held (others may be too: Bindings minds a chord that asks for more of them).
    public bool Held()
    {
        var io = ImGui.GetIO();
        return (!Ctrl || io.KeyCtrl) && (!Shift || io.KeyShift) && (!Alt || io.KeyAlt);
    }

    /// Whether another's modifiers are all this one's and more (Ctrl+Shift+Z over Ctrl+Z).
    public bool Over(KeyChord other) => Key == other.Key && (Ctrl || !other.Ctrl) && (Shift || !other.Shift) && (Alt || !other.Alt) && this != other;

    /// Pressed this frame with its modifiers held (and again as it repeats, where asked).
    public bool Pressed(bool repeat) => ImGui.IsKeyPressed(Key, repeat) && Held();

    /// Held down now, with its modifiers.
    public bool Down() => ImGui.IsKeyDown(Key) && Held();
}
