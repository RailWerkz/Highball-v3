using Brutal.ImGuiApi;
using static RailWerkz.UI.Style;

namespace RailWerkz.UI;

/// What covers the whole screen (the question asked before leaving, the loading screen), whether the
/// pointer moved, and the slider the menu bars' settings are drawn with.
public static class Frame
{
    /// A window over the whole screen so big, in front, with nothing of its own drawn (a cover: the exit card, the loading screen); with
    /// inputs, it takes the focus and the pointer from the windows under it, without, they're let through. Ended with EndCover.
    public static ImDrawListPtr BeginCover(ReadOnlySpan<byte> name, float2 size, bool inputs = true)
    {
        ImGui.SetNextWindowViewport(ImGui.GetMainViewport().ID);
        ImGui.SetNextWindowPos(new float2(0f, 0f));
        ImGui.SetNextWindowSize(size);
        if (inputs)
            ImGui.SetNextWindowFocus();
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(0f, 0f));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
        var flags = ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoNav |
                    ImGuiWindowFlags.NoDocking | ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoScrollWithMouse;
        if (!inputs)
            flags |= ImGuiWindowFlags.NoInputs;
        ImGui.Begin(name, flags);
        return ImGui.GetWindowDrawList();
    }

    public static void EndCover()
    {
        ImGui.End();
        ImGui.PopStyleVar(2);
    }

    /// Whether the pointer moved this frame.
    public static bool MouseMoved => ImGui.GetIO().MouseDelta is var d && d.X * d.X + d.Y * d.Y > 0.5f;

    /// A slider along a line from its left end so wide (value 0 to 1): a thin track, the part up to its value in the accent, a square
    /// handle at it (white while it's picked or held); faint out of use.
    public static void Slider(ImDrawListPtr draw, float2 at, float width, float value, bool enabled, bool picked)
    {
        var x = at.X + width * Math.Clamp(value, 0f, 1f);
        var (line, knob) = (S(2f), S(7f));
        draw.AddRectFilled(new float2(at.X, at.Y - line * 0.5f), new float2(at.X + width, at.Y + line * 0.5f), Rgba.White.WithAlpha(enabled ? 0.18f : 0.08f));
        draw.AddRectFilled(new float2(at.X, at.Y - line * 0.5f), new float2(x, at.Y + line * 0.5f), enabled ? Accent : TextFaint);
        draw.AddRectFilled(new float2(x - knob, at.Y - knob), new float2(x + knob, at.Y + knob), !enabled ? TextFaint : picked ? Rgba.White : Text);
    }
}
