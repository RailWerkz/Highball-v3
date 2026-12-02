using Brutal.ImGuiApi;
using static RailWerkz.UI.Style;

namespace RailWerkz.UI;

public enum Align { Left, Center, Right }

/// Text on a draw list (plain, or with a shadow under it), and the arrows the menus' rows are drawn with.
public static class Canvas
{
    public static float2 TextSize(ImFontPtr font, float size, string text) => font.CalcTextSizeA(size, float.MaxValue, 0f, text);

    public static void Text(ImDrawListPtr draw, ImFontPtr font, float size, float2 pos, Rgba color, string text, Align align = Align.Left)
    {
        if (align != Align.Left)
        {
            var width = TextSize(font, size, text).X;
            pos.X -= align == Align.Center ? width * 0.5f : width;
        }

        draw.AddText(font, size, pos, color, text);
    }

    /// Text with a black shadow under it, so far down and right (unscaled), as dark as shade (faded with the text's own alpha).
    public static void Shadowed(ImDrawListPtr draw, ImFontPtr font, float size, float2 pos, Rgba color, string text, float lift = 3f, float shade = 0.6f)
    {
        draw.AddText(font, size, pos + new float2(S(lift), S(lift)), Rgba.Black.WithAlpha(shade * color.A), text);
        draw.AddText(font, size, pos, color, text);
    }

    /// A small solid triangle pointing left or right, centred on c.
    public static void Arrow(ImDrawListPtr draw, float2 c, float size, Rgba color, bool left = false)
    {
        var d = left ? -1f : 1f;
        draw.AddTriangleFilled(new float2(c.X - size * 0.4f * d, c.Y - size * 0.5f), new float2(c.X + size * 0.5f * d, c.Y), new float2(c.X - size * 0.4f * d, c.Y + size * 0.5f), color);
    }
}
