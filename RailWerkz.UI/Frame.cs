using Brutal.ImGuiApi;
using static RailWerkz.UI.Style;

namespace RailWerkz.UI;

/// The menus' pieces, after the console front ends of the late 2000s in the game's own dark (the F keys' cards): everything on dark
/// see-through panels with no edges and no lines inside them, small capitals, and a bar of the accent (fading toward the right) across
/// what's picked or under the pointer. Drawn straight
/// on a draw list; the buttons and fields read the mouse themselves.
public static class Frame
{
    /// The bar across what's picked (the accent), the words (the pages' names too), and the dimmer words of labels and headings: the
    /// cards'.
    public static Rgba Bar => Accent;
    public static Rgba Words => Text;
    public static Rgba Dim => TextDim;

    /// The menus' type, and its sizes: what's listed, and the smaller of headings and labels.
    public static ImFontPtr Font => MonoBold;
    public static float TextSize => S(19f);
    public static float SmallSize => S(16f);

    /// Words in small capitals (as the menus write everything but what's typed).
    public static void Caps(ImDrawListPtr draw, float size, float2 at, Rgba colour, string text, Align align = Align.Left) =>
        Canvas.Text(draw, Font, size, at, colour, text.ToUpperInvariant(), align);

    public static float2 CapsSize(float size, string text) => Canvas.TextSize(Font, size, text.ToUpperInvariant());

    /// A part's panel: the cards' dark, see-through, no edge.
    public static void Panel(ImDrawListPtr draw, float2 min, float2 max) => draw.AddRectFilled(min, max, Surface.WithAlpha(0.9f));

    /// The bar across what's picked (a row, a button): a wash of the accent, as the cards light what's on, fading toward the right.
    public static void Lit(ImDrawListPtr draw, float2 min, float2 max) =>
        draw.AddRectFilledMultiColor(min, max, Bar.WithAlpha(0.45f), Bar.WithAlpha(0.15f), Bar.WithAlpha(0.15f), Bar.WithAlpha(0.45f));

    /// A faint wash across what's under the pointer, not picked.
    public static void Hovered(ImDrawListPtr draw, float2 min, float2 max) => draw.AddRectFilled(min, max, Rgba.White.WithAlpha(0.06f));

    /// A panel's heading (its name, dim, on the left), across the top of what's inside it; where what's under it starts.
    public static float Header(ImDrawListPtr draw, float2 min, float2 max, string name)
    {
        var text = CapsSize(SmallSize, name);
        Caps(draw, SmallSize, new float2(min.X + S(6f), min.Y + (HeaderHeight - text.Y) * 0.5f), Dim, name);
        return min.Y + HeaderHeight;
    }

    /// How tall a panel's heading is.
    public static float HeaderHeight => S(32f);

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

    /// Whether the pointer's over a part (and nothing above the menus has it).
    public static bool Over(float2 min, float2 max)
    {
        var mouse = ImGui.GetIO().MousePos;
        return !Keyboard.PointerBlocked && mouse.X >= min.X && mouse.X < max.X && mouse.Y >= min.Y && mouse.Y < max.Y;
    }

    /// A scroll bar along a track (min to max, down a list's right): faint, its thumb as long as what's in view is of the whole and
    /// brighter while it's under the pointer or held. The thumb dragged scrolls the list; the track clicked off the thumb puts the thumb's
    /// middle there and holds it. scroll: how far down the list is (0 to total less view); grab: where on the thumb it's held while it
    /// is, kept by the caller. Nothing drawn when it all fits.
    public static void ScrollBar(ImDrawListPtr draw, float2 min, float2 max, ref float scroll, float total, float view, ref float? grab)
    {
        if (total <= view)
        {
            grab = null;
            return;
        }

        var (track, overflow) = (max.Y - min.Y, total - view);
        var thumb = MathF.Max(S(30f), track * view / total);
        var travel = MathF.Max(track - thumb, 1f);
        var at = min.Y + travel * Math.Clamp(scroll / overflow, 0f, 1f);
        var mouse = ImGui.GetIO().MousePos.Y;
        var hovered = Over(new float2(min.X - S(6f), min.Y), new float2(max.X + S(6f), max.Y));
        if (hovered && Keyboard.Clicked())
            grab = mouse >= at && mouse < at + thumb ? mouse - at : thumb * 0.5f;
        if (grab is { } held)
        {
            if (ImGui.IsMouseDown(ImGuiMouseButton.Left))
            {
                scroll = Math.Clamp((mouse - held - min.Y) / travel, 0f, 1f) * overflow;
                at = min.Y + travel * (scroll / overflow);
            }
            else
                grab = null;
        }

        var round = (max.X - min.X) * 0.5f;
        draw.AddRectFilled(min, max, Rgba.White.WithAlpha(0.06f), round);
        draw.AddRectFilled(new float2(min.X, at), new float2(max.X, at + thumb), Rgba.White.WithAlpha(hovered || grab is not null ? 0.6f : 0.35f), round);
        if (hovered)
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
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
        draw.AddRectFilled(new float2(at.X, at.Y - line * 0.5f), new float2(x, at.Y + line * 0.5f), enabled ? Bar : TextFaint);
        draw.AddRectFilled(new float2(x - knob, at.Y - knob), new float2(x + knob, at.Y + knob), !enabled ? TextFaint : picked ? Rgba.White : Words);
    }

    /// The button under the pointer (its words and where it is), so it sounds once as the pointer lands on it.
    private static (string Label, float2 Min)? _underPointer;

    /// A button, true the frame it's clicked: on a panel, the accent bar across it while it's under the pointer or lit (picked);
    /// primary (what the page is for) on the bar always; its words faint, and not to be clicked, when it's not enabled. It sounds as the
    /// pointer moves onto it and as it's clicked (back: going back's sound).
    public static bool Button(ImDrawListPtr draw, float2 min, float2 max, string label, bool lit = false, bool primary = false, bool enabled = true,
        bool back = false)
    {
        var hovered = enabled && Over(min, max);
        if (hovered && _underPointer != (label, min))
        {
            _underPointer = (label, min);
            if (MouseMoved)
                Sfx.Hover();
        }
        else if (!hovered && _underPointer == (label, min))
            _underPointer = null;

        Panel(draw, min, max);
        if (enabled && (hovered || lit || primary))
            Lit(draw, min, max);
        var text = CapsSize(TextSize, label);
        var colour = !enabled ? TextFaint : hovered || lit || primary ? Rgba.White : Words;
        Caps(draw, TextSize, new float2((min.X + max.X - text.X) * 0.5f, (min.Y + max.Y - text.Y) * 0.5f), colour, label);
        if (hovered)
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        if (!hovered || !Keyboard.Clicked())
            return false;
        if (back)
            Sfx.Back();
        else
            Sfx.Select();
        return true;
    }

    /// A line of text that's typed into while it's picked (clicked; another click elsewhere lets it go), its text kept by whoever draws
    /// it; true while it's picked (a line of the accent along its foot). allow: the characters it takes.
    public static bool Field(ImDrawListPtr draw, float2 min, float2 max, ref string text, ref bool picked, int longest, Func<char, bool>? allow = null)
    {
        var hovered = Over(min, max);
        if (Keyboard.Clicked())
        {
            // (Clicked into, it sounds as a button does.)
            if (hovered && !picked)
                Sfx.Select();
            picked = hovered;
        }

        if (picked)
            Keyboard.Edit(ref text, longest, allow);
        draw.AddRectFilled(min, max, Rgba.Black.WithAlpha(hovered || picked ? 0.55f : 0.4f));
        if (picked)
            draw.AddRectFilled(new float2(min.X, max.Y - S(2f)), max, Bar);
        var shown = Canvas.TextSize(Font, TextSize, text);
        var at = new float2(min.X + S(10f), (min.Y + max.Y - shown.Y) * 0.5f);
        draw.PushClipRect(min, max, true);
        Canvas.Text(draw, Font, TextSize, at, Rgba.White, text);
        // (A caret, blinking, while it's typed in.)
        if (picked && (int)(ImGui.GetTime() * 2.0) % 2 == 0)
            draw.AddRectFilled(new float2(at.X + shown.X + S(2f), at.Y), new float2(at.X + shown.X + S(4f), at.Y + shown.Y), Bar);
        draw.PopClipRect();
        if (hovered)
            ImGui.SetMouseCursor(ImGuiMouseCursor.TextInput);
        return picked;
    }

    /// A name on the left of a row and its field on the right (Field).
    public static bool LabelledField(ImDrawListPtr draw, float2 min, float2 max, float labelWidth, string label, ref string text, ref bool picked, int longest,
        Func<char, bool>? allow = null)
    {
        var shown = CapsSize(SmallSize, label);
        Caps(draw, SmallSize, new float2(min.X, (min.Y + max.Y - shown.Y) * 0.5f), Dim, label);
        return Field(draw, new float2(min.X + labelWidth, min.Y), max, ref text, ref picked, longest, allow);
    }
}
