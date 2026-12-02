using Brutal.ImGuiApi;
using static RailWerkz.UI.Style;

namespace RailWerkz.UI;

/// The menus' pieces, after the old train sims' front ends: black, the page framed in a blue line, its parts in grey rounded panels
/// inside it, solid buttons with a sheen on their top half, lists with a header row and a bright bar across the row picked, and text
/// big enough to read from the couch. Drawn straight on a draw list; the buttons and fields read the mouse themselves.
public static class Frame
{
    /// The page's frame, a panel's line, the bar across what's picked, the game's name, and what a page's main button says.
    public static readonly Rgba Line = Rgba.Hex(0x3A55D6);
    public static readonly Rgba PanelLine = Rgba.Hex(0x8C9199);
    public static readonly Rgba Pick = Rgba.Hex(0x2F8FEA);
    public static readonly Rgba TitleColour = Rgba.Hex(0x2BA6EE);
    public static readonly Rgba Go = Rgba.Hex(0x62D96B);

    /// A frame's and a panel's rounding, and the room kept inside them.
    public static float Round => S(3f);
    public static float PanelRound => S(14f);
    public static float Pad => S(14f);

    /// The menus' text: what's listed, and the smaller of headers and labels.
    public static float TextSize => S(20f);
    public static float SmallSize => S(17f);

    /// The page's frame (a blue line).
    public static void Box(ImDrawListPtr draw, float2 min, float2 max) => draw.AddRect(min, max, Line, Round, ImDrawFlags.None, S(2f));

    /// A part's panel (a grey rounded line).
    public static void Panel(ImDrawListPtr draw, float2 min, float2 max) => draw.AddRect(min, max, PanelLine, PanelRound, ImDrawFlags.None, S(1.5f));

    /// A panel's header row (its name in the middle, on grey), across the top of what's inside it; where what's under it starts.
    public static float Header(ImDrawListPtr draw, float2 min, float2 max, string name)
    {
        var height = S(32f);
        draw.AddRectFilled(min, new float2(max.X, min.Y + height), Rgba.Hex(0x3B3E44));
        var text = Canvas.TextSize(Regular, SmallSize + S(1f), name);
        Canvas.Text(draw, Regular, SmallSize + S(1f), new float2((min.X + max.X - text.X) * 0.5f, min.Y + (height - text.Y) * 0.5f), Rgba.Hex(0xB4BAC4), name);
        return min.Y + height;
    }

    /// Whether the pointer's over a part (and nothing above the menus has it).
    public static bool Over(float2 min, float2 max)
    {
        var mouse = ImGui.GetIO().MousePos;
        return !Keyboard.PointerBlocked && mouse.X >= min.X && mouse.X < max.X && mouse.Y >= min.Y && mouse.Y < max.Y;
    }

    /// A button, true the frame it's clicked: lit (picked: a bar on its left, its label in the bar's blue), primary (what the page is for:
    /// its label green), or out of use (dim, unclickable).
    public static bool Button(ImDrawListPtr draw, float2 min, float2 max, string label, bool lit = false, bool primary = false, bool enabled = true)
    {
        var hovered = enabled && Over(min, max);
        var round = S(4f);
        draw.AddRectFilled(min, max, hovered ? Rgba.Hex(0x34383F) : Rgba.Hex(0x24272C), round);
        // (The sheen: the top half lighter, fading down.)
        var middle = new float2(max.X - round, (min.Y + max.Y) * 0.5f);
        draw.AddRectFilledMultiColor(new float2(min.X + round, min.Y + 1f), middle, new Rgba(1f, 1f, 1f, 0.16f), new Rgba(1f, 1f, 1f, 0.16f),
            new Rgba(1f, 1f, 1f, 0.03f), new Rgba(1f, 1f, 1f, 0.03f));
        draw.AddRect(min, max, hovered ? PanelLine : Rgba.Hex(0x5A5F67), round, ImDrawFlags.None, 1f);
        if (lit)
            draw.AddRectFilled(new float2(min.X + S(8f), min.Y + S(6f)), new float2(min.X + S(11f), max.Y - S(6f)), Pick);
        var text = Canvas.TextSize(Regular, TextSize, label);
        var colour = !enabled ? TextFaint : primary ? Go : lit ? Rgba.Hex(0x58B4FF) : Style.Text;
        Canvas.Text(draw, Regular, TextSize, new float2((min.X + max.X - text.X) * 0.5f, (min.Y + max.Y - text.Y) * 0.5f), colour, label);
        if (hovered)
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        if (!hovered || !Keyboard.Clicked())
            return false;
        Sfx.Select();
        return true;
    }

    /// A line of text that's typed into while it's picked (clicked; another click elsewhere lets it go), its text kept by whoever draws
    /// it; true while it's picked. allow: the characters it takes.
    public static bool Field(ImDrawListPtr draw, float2 min, float2 max, ref string text, ref bool picked, int longest, Func<char, bool>? allow = null)
    {
        var hovered = Over(min, max);
        if (Keyboard.Clicked())
            picked = hovered;
        if (picked)
            Keyboard.Edit(ref text, longest, allow);
        draw.AddRectFilled(min, max, Rgba.Hex(0x101114), S(4f));
        draw.AddRect(min, max, picked ? Pick : hovered ? PanelLine : Rgba.Hex(0x5A5F67), S(4f), ImDrawFlags.None, 1f);
        var shown = Canvas.TextSize(Regular, TextSize, text);
        var at = new float2(min.X + S(10f), (min.Y + max.Y - shown.Y) * 0.5f);
        draw.PushClipRect(min, max, true);
        Canvas.Text(draw, Regular, TextSize, at, Style.Text, text);
        // (A caret, blinking, while it's typed in.)
        if (picked && (int)(ImGui.GetTime() * 2.0) % 2 == 0)
            draw.AddRectFilled(new float2(at.X + shown.X + S(2f), at.Y), new float2(at.X + shown.X + S(4f), at.Y + shown.Y), Pick);
        draw.PopClipRect();
        if (hovered)
            ImGui.SetMouseCursor(ImGuiMouseCursor.TextInput);
        return picked;
    }

    /// A name on the left of a row and its field on the right (Field).
    public static bool LabelledField(ImDrawListPtr draw, float2 min, float2 max, float labelWidth, string label, ref string text, ref bool picked, int longest,
        Func<char, bool>? allow = null)
    {
        var shown = Canvas.TextSize(Regular, SmallSize, label);
        Canvas.Text(draw, Regular, SmallSize, new float2(min.X, (min.Y + max.Y - shown.Y) * 0.5f), TextDim, label);
        return Field(draw, new float2(min.X + labelWidth, min.Y), max, ref text, ref picked, longest, allow);
    }
}
