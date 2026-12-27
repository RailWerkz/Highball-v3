using Brutal.ImGuiApi;
using static RailWerkz.UI.Style;

namespace RailWerkz.UI;

/// A window's frame: a painted steel rim round it in the theme's own colours, four plates mitred at its corners, bolted down at each
/// corner and along its sides.
public static class Casing
{
    /// How wide it is at 1080 lines, and about how far apart its bolts are.
    public const float Wide = 17f;
    private const float Apart = 230f;

    /// How wide it is drawn, k times its size at 1080 lines (whole pixels, so what's in it stays sharp).
    public static float Rim(float k) => MathF.Max(MathF.Round(Wide * k), 1f);

    /// Drawn just inside a window's edges (min to max), so wide.
    public static void Draw(ImDrawListPtr draw, float2 min, float2 max, float rim)
    {
        (min, max) = (new float2(MathF.Round(min.X), MathF.Round(min.Y)), new float2(MathF.Round(max.X), MathF.Round(max.Y)));
        var (k, line) = (rim / Wide, MathF.Max(1f, MathF.Floor(Scale)));
        var (from, to) = (min + new float2(rim, rim), max - new float2(rim, rim));
        var (upper, lower) = (Rgba.Lerp(Raised, BevelLight, 0.45f).WithAlpha(1f), Rgba.Lerp(Raised, BevelLight, 0.12f).WithAlpha(1f));
        draw.AddRectFilledMultiColor(min, new float2(from.X, max.Y), upper, upper, lower, lower);
        draw.AddRectFilledMultiColor(new float2(to.X, min.Y), max, upper, upper, lower, lower);
        draw.AddRectFilled(new float2(from.X, min.Y), new float2(to.X, from.Y), upper);
        draw.AddRectFilled(new float2(from.X, to.Y), new float2(to.X, max.Y), lower);

        // (Where the plates meet.)
        draw.AddLine(min, from, BevelDark, line);
        draw.AddLine(new float2(max.X, min.Y), new float2(to.X, from.Y), BevelDark, line);
        draw.AddLine(new float2(min.X, max.Y), new float2(from.X, to.Y), BevelDark, line);
        draw.AddLine(max, to, BevelDark, line);
        Bevel(draw, min, max, null, false);
        Bevel(draw, from - new float2(line, line), to + new float2(line, line), null, true);

        var half = rim * 0.5f;
        var (left, top, right, foot) = (min.X + half, min.Y + half, max.X - half, max.Y - half);
        var across = Math.Max((int)MathF.Round((right - left) / (Apart * k)), 1);
        var down = Math.Max((int)MathF.Round((foot - top) / (Apart * k)), 1);
        for (var i = 0; i <= across; i++)
        {
            var x = left + (right - left) * i / across;
            Bolt(draw, new float2(x, top), k, i * 23);
            Bolt(draw, new float2(x, foot), k, i * 37 + 11);
        }

        for (var i = 1; i < down; i++)
        {
            var y = top + (foot - top) * i / down;
            Bolt(draw, new float2(left, y), k, i * 29 + 7);
            Bolt(draw, new float2(right, y), k, i * 41 + 19);
        }
    }

    /// A hexagon-headed bolt, let into the plate a little, turned so many degrees; lit from the upper left.
    private static void Bolt(ImDrawListPtr draw, float2 middle, float k, int turned)
    {
        var size = 4.5f * k;
        var (metal, light) = (Rgba.Lerp(BevelLight, Rgba.White, 0.14f), Rgba.Lerp(BevelLight, Rgba.White, 0.5f));
        draw.AddCircleFilled(middle, size + 1.5f * k, BevelDark, 20);
        Span<float2> corners = stackalloc float2[6];
        for (var i = 0; i < corners.Length; i++)
        {
            var (sin, cos) = MathF.SinCos((turned % 60 + 60f * i) * MathF.PI / 180f);
            corners[i] = middle + new float2(cos, sin) * size;
        }

        draw.AddConvexPolyFilled(corners, metal);
        draw.AddCircle(middle, size * 0.55f, BevelDark.Fade(0.6f), 16, 0.8f * k);
        draw.PathArcTo(middle, size * 0.8f, MathF.PI * 1.05f, MathF.PI * 1.55f, 6);
        draw.PathStroke(light, ImDrawFlags.None, 0.9f * k);
    }
}
