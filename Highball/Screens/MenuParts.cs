using Brutal.ImGuiApi;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// The menus' parts (the front page, the pages past it, the loading screen, the question asked before leaving), in the theme: their type,
/// their large keys, and their lists. Sizes are k times what they say on the screen (Scaled).
public static class MenuParts
{
    /// How much larger the small keys, ticks and boxes a dash shares (Instruments) are lettered on a menu.
    public const float Larger = 1.25f;

    /// How many times the sizes given here a menu's drawn, its words as large as the game's own windows' are: less where the screen's
    /// narrower than a menu's wide.
    public static float Scaled(float2 screen) => MathF.Min(S(0.78f), screen.X / 2110f);

    /// How many times its size at 1080 lines a menu's frame, the console and the pages setting up a game are drawn.
    public static float Framed(float2 screen) => MathF.Min(S(1f), MathF.Min(screen.X / 1920f, screen.Y / 1080f));

    /// A face's size to letter it so many pixels high: each face's own line is taller than its letters by this much.
    private static float WordSize(float height, float k) => height * 1.26f * k;
    private static float FigureSize(float height, float k) => height * 1.32f * k;
    private static float HeadingSize(float height, float k) => height * 1.27f * HeadingScale * k;

    /// Words, figures and headings, each about a line across its middle: how wide it is.
    public static float Words(ImDrawListPtr draw, float height, float2 middle, float k, Rgba colour, string text, Align align = Align.Left) =>
        Put(draw, WordFont, WordSize(height, k), middle, colour, text, align);

    public static float Figures(ImDrawListPtr draw, float height, float2 middle, float k, Rgba colour, string text, Align align = Align.Left) =>
        Put(draw, Mono, FigureSize(height, k), middle, colour, text, align);

    public static float Heading(ImDrawListPtr draw, float height, float2 middle, float k, Rgba colour, string text, Align align = Align.Left) =>
        Put(draw, PlateFont, HeadingSize(height, k), middle, colour, text, align);

    public static float WordsWide(float height, float k, string text) => Canvas.TextSize(WordFont, WordSize(height, k), text).X;
    public static float HeadingWide(float height, float k, string text) => Canvas.TextSize(PlateFont, HeadingSize(height, k), text).X;

    private static float Put(ImDrawListPtr draw, ImFontPtr font, float size, float2 middle, Rgba colour, string text, Align align)
    {
        var box = Canvas.TextSize(font, size, text);
        var left = align == Align.Left ? middle.X : align == Align.Right ? middle.X - box.X : middle.X - box.X * 0.5f;
        draw.AddText(font, size, new float2(MathF.Round(left), MathF.Round(middle.Y - box.Y * 0.5f)), colour, text);
        return box.X;
    }

    /// Text broken into lines no wider than given, at its spaces (a word wider than that on a line of its own).
    public static IEnumerable<string> Wrapped(string text, float height, float k, float width)
    {
        var line = "";
        foreach (var word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var tried = line.Length == 0 ? word : line + " " + word;
            if (line.Length > 0 && WordsWide(height, k, tried) > width)
            {
                yield return line;
                line = word;
            }
            else
                line = tried;
        }

        if (line.Length > 0)
            yield return line;
    }

    /// Part of a page, let into it.
    public static void Panel(ImDrawListPtr draw, float2 min, float2 max) => Bevel(draw, min, max, Surface.WithAlpha(1f), true);

    /// How tall a large key is, and how wide with these words on it.
    public const float KeyTall = 42f;
    private const float KeyWords = 19f;
    public static float KeyWide(string words, float k) => MathF.Round(WordsWide(KeyWords, k, words) + 44f * k);

    /// A large key, its top left at a point: whether it's clicked. back: it goes back, and sounds so.
    public static bool Key(ImDrawListPtr draw, string id, string words, float2 min, float k, bool primary = false, bool enabled = true, bool back = false)
    {
        return Key(draw, id, words, min, min + new float2(KeyWide(words, k), KeyTall * k), k, KeyWords, primary, enabled, back);
    }

    /// A large key filling a box, its letters so high: whether it's clicked.
    public static bool Key(ImDrawListPtr draw, string id, string words, float2 min, float2 max, float k, float height, bool primary = false, bool enabled = true, bool back = false)
    {
        ImGui.BeginDisabled(!enabled);
        ImGui.SetCursorScreenPos(min);
        var pressed = ImGui.InvisibleButton(id, max - min);
        if (back)
        {
            WidgetSounds.Quiet();
            if (pressed)
                Sfx.Back();
        }

        var (held, hovered) = (ImGui.IsItemActive(), ImGui.IsItemHovered());
        ImGui.EndDisabled();
        primary &= enabled;
        Bevel(draw, min, max, held ? Well : primary ? hovered ? Rgba.Lerp(Accent, Rgba.White, 0.18f) : Accent : hovered ? RaisedHover : Raised, held);
        Words(draw, height, (min + max) * 0.5f, k, !enabled ? TextFaint : primary ? held ? Accent : OnAccent : Text, words, Align.Center);
        return pressed && enabled;
    }

    /// A question over everything, in a panel with its two keys under it: which was pressed (0 the first, 1 the second, -1 neither).
    public static int Question(ImDrawListPtr draw, string id, float2 middle, float k, string words, string yes, string no)
    {
        var half = new float2(MathF.Max(HeadingWide(24f, k, words) + 48f * k, 400f * k), 132f * k) * 0.5f;
        var (min, max) = (middle - half, middle + half);
        var rim = Casing.Rim(k * (S(1f) / S(0.78f)));
        var (outer, end) = (min - new float2(rim, rim), max + new float2(rim, rim));
        draw.AddRectFilled(outer, end, Surface.WithAlpha(1f));
        Casing.Draw(draw, outer, end, rim);
        Heading(draw, 24f, min + new float2(24f, 36f) * k, k, Text, words);
        var at = min + new float2(24f, 66f) * k;
        var picked = Key(draw, $"##{id}yes", yes, at, k, primary: true) ? 0 : -1;
        if (Key(draw, $"##{id}no", no, at + new float2(KeyWide(yes, k) + 6f * k, 0f), k, back: true))
            picked = 1;
        return picked;
    }

    /// A page's tabs one after another from so far across, as the game's own windows' are: which was clicked (-1, none).
    public static int Tabs(ImDrawListPtr draw, string[] names, int on, float left, float top, float k)
    {
        var clicked = -1;
        for (var i = 0; i < names.Length; i++)
        {
            var min = new float2(MathF.Round(left + i * 204f * k), top);
            if (Instruments.Tab(draw, $"##tab{i}", names[i], min, min + new float2(200f, 42f) * k, k * TabLarger, on == i))
                clicked = i;
        }

        return clicked;
    }

    private const float TabLarger = 19f * 1.27f / 16.5f;

    /// What draws a list's row: its place, its box, and whether it's the one picked.
    public delegate void DrawRow(ImDrawListPtr draw, int row, float2 min, float2 max, bool on);

    /// A list, its rows filling the room given (scrolled where there are more), the one picked filled in the accent: which was clicked
    /// (-1, none), and whether twice. reveal: the one picked brought into sight.
    public static (int Row, bool Twice) Rows(string id, float2 min, float2 max, float k, float tall, int count, int on, bool reveal, DrawRow each)
    {
        var picked = (Row: -1, Twice: false);
        if (Begin(id, min, max, k))
        {
            var list = ImGui.GetWindowDrawList();
            var (from, wide, row) = (ImGui.GetCursorScreenPos(), ImGui.GetContentRegionAvail().X, MathF.Round(tall * k));
            var view = max.Y - min.Y;
            var (first, last) = (Math.Max((int)(ImGui.GetScrollY() / row), 0), Math.Min((int)((ImGui.GetScrollY() + view) / row) + 1, count));
            for (var i = first; i < last; i++)
                if (Row(list, $"##row{i}", from + new float2(0f, i * row), from + new float2(wide, (i + 1) * row), i == on, out var twice, (a, b) => each(list, i, a, b, i == on)))
                    picked = (i, twice);
            Reach(from.Y + count * row);
            if (reveal && on >= 0)
            {
                var (top, foot) = (on * row, (on + 1) * row);
                if (top < ImGui.GetScrollY())
                    ImGui.SetScrollY(top);
                else if (foot > ImGui.GetScrollY() + view)
                    ImGui.SetScrollY(foot - view);
            }
        }

        End();
        return picked;
    }

    /// One row, filled in the accent while it's picked and raised under the pointer, what's on it drawn over that: whether it's clicked.
    public static bool Row(ImDrawListPtr list, string id, float2 min, float2 max, bool on, out bool twice, Action<float2, float2> what)
    {
        ImGui.SetCursorScreenPos(min);
        var pressed = ImGui.InvisibleButton(id, max - min);
        twice = ImGui.IsItemHovered() && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left);
        if (on || ImGui.IsItemHovered())
            list.AddRectFilled(min, max, on ? Accent : RaisedHover);
        what(min, max);
        return pressed || twice;
    }

    /// Part of a page that scrolls where what's in it is longer (End whatever it gives; Reach says how far down it goes).
    public static bool Begin(string id, float2 min, float2 max, float k)
    {
        ImGui.SetCursorScreenPos(min);
        ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarSize, 9f * k);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(0f, 0f));
        ImGui.PushStyleColor(ImGuiCol.ChildBg, new float4(0f, 0f, 0f, 0f));
        return ImGui.BeginChild(id, new float2(MathF.Max(max.X - min.X, 1f), MathF.Max(max.Y - min.Y, 1f)));
    }

    public static void Reach(float bottom)
    {
        ImGui.SetCursorScreenPos(new float2(ImGui.GetWindowPos().X, bottom - 1f));
        ImGui.Dummy(new float2(1f, 1f));
    }

    public static void End()
    {
        ImGui.EndChild();
        ImGui.PopStyleColor();
        ImGui.PopStyleVar(2);
    }

    /// A reading: its name, dim, and its figure at the right.
    public static void Reading(ImDrawListPtr draw, string name, string figure, float left, float right, float middle, float k)
    {
        Words(draw, 15f, new float2(left, middle), k, TextDim, name);
        Figures(draw, 14f, new float2(right, middle), k, Text, figure, Align.Right);
    }
}
