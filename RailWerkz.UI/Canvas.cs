using Brutal.ImGuiApi;
using static RailWerkz.UI.Style;

namespace RailWerkz.UI;

public enum Align { Left, Center, Right }

/// Text on a draw list, and the small pieces the menus' rows are drawn with: segmented gauges and arrows.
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

    /// A segmented bar gauge, value 0..1.
    public static void SegmentBar(ImDrawListPtr draw, float2 min, float2 max, float value, Rgba color, int segments = 20, float alpha = 1f)
    {
        var gap = S(2f);
        var width = (max.X - min.X - gap * (segments - 1)) / segments;
        var lit = Math.Clamp(value, 0f, 1f) * segments;

        for (var i = 0; i < segments; i++)
        {
            var x = min.X + i * (width + gap);
            var on = Math.Clamp(lit - i, 0f, 1f);
            draw.AddRectFilled(new float2(x, min.Y), new float2(x + width, max.Y), new Rgba(1f, 1f, 1f, 0.07f * alpha));
            if (on > 0f)
                draw.AddRectFilled(new float2(x, min.Y), new float2(x + width, max.Y), color.Fade(on * alpha));
        }
    }

    /// A small solid triangle pointing left or right, centred on c.
    public static void Arrow(ImDrawListPtr draw, float2 c, float size, Rgba color, bool left = false)
    {
        var d = left ? -1f : 1f;
        draw.AddTriangleFilled(new float2(c.X - size * 0.4f * d, c.Y - size * 0.5f), new float2(c.X + size * 0.5f * d, c.Y), new float2(c.X - size * 0.4f * d, c.Y + size * 0.5f), color);
    }
}
