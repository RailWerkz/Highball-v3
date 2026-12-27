using Brutal.ImGuiApi;
using Highball.App;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// The console bolted across the foot of the screen, on the main menu and while a route loads: the windows' own frame (Casing) round a
/// panel, the game's brass plate let into its left. What's right of the plate is whoever's drawing it.
public static class MenuConsole
{
    /// How tall it is at 1080 lines, and how far in from its panel's edges what's on it stands.
    public const float Tall = 220f, Inset = 15f;

    /// Drawn, let down past the screen's foot by so much of itself (0: all of it up): the panel right of the plate.
    public static (float2 Min, float2 Max) Draw(ImDrawListPtr draw, float2 size, float k, float down = 0f)
    {
        var rim = Casing.Rim(k);
        var top = MathF.Round(size.Y - Tall * k * (1f - down));
        var (min, max) = (new float2(0f, top), new float2(size.X, top + MathF.Round(Tall * k)));
        draw.AddRectFilled(min, max, Surface.WithAlpha(1f));
        Casing.Draw(draw, min, max, rim);
        var (from, to) = (min + new float2(rim, rim), max - new float2(rim, rim));
        var plate = from + new float2(Inset, Inset) * k;
        Plate(draw, plate, new float2(plate.X + 372f * k, to.Y - Inset * k), k);
        var left = MathF.Round(plate.X + (372f + Inset) * k);
        Divide(draw, left, from.Y, to.Y);
        return (new float2(left + 2f, from.Y), to);
    }

    /// The line let into the panel between its parts.
    public static void Divide(ImDrawListPtr draw, float x, float top, float foot)
    {
        var line = MathF.Max(1f, MathF.Floor(Scale));
        draw.AddRectFilled(new float2(x, top), new float2(x + line, foot), BevelDark);
        draw.AddRectFilled(new float2(x + line, top), new float2(x + line * 2f, foot), BevelLight);
    }

    private static readonly Rgba Light = Rgba.Hex(0xF1D793), Dark = Rgba.Hex(0x9A712E), Edge = Rgba.Hex(0xCFA454);

    /// The builder's plate: polished brass round maroon enamel, the game's name raised on it, its version and that version's year under.
    private static void Plate(ImDrawListPtr draw, float2 min, float2 max, float k)
    {
        var tall = max.Y - min.Y;
        Shaded(draw, min, max, Light, Dark, () => draw.AddRectFilled(min, max, Rgba.White, 9f * k));
        var (a, b) = (min + new float2(4f, 4f) * k, max - new float2(4f, 4f) * k);
        Shaded(draw, a, b, Rgba.Hex(0x54150F), Rgba.Hex(0x3D0D0A), () => draw.AddRectFilled(a, b, Rgba.White, 6f * k));
        draw.AddRect(min + new float2(9f, 9f) * k, max - new float2(9f, 9f) * k, Edge, 4f * k, ImDrawFlags.None, 1.5f * k);

        var middle = (min.X + max.X) * 0.5f;
        Raised(0.20f, 0.11f, "RAILWERKZ");
        Raised(0.45f, 0.37f, "HIGHBALL");
        draw.AddRectFilled(new float2(min.X + 26f * k, min.Y + tall * 0.69f), new float2(max.X - 26f * k, min.Y + tall * 0.69f + MathF.Max(1f, 1.5f * k)), Edge);
        MenuParts.Heading(draw, tall * 0.1f / k, new float2(min.X + 28f * k, min.Y + tall * 0.81f), k, Edge, "VERSION " + Versions.Build.TrimStart('v'));
        if (Versions.History is [var newest, ..])
            MenuParts.Heading(draw, tall * 0.1f / k, new float2(max.X - 28f * k, min.Y + tall * 0.81f), k, Edge, $"{newest.Date.Year}", Align.Right);

        void Raised(float down, float height, string words)
        {
            var (y, half) = (min.Y + tall * down, tall * height * 0.5f);
            MenuParts.Heading(draw, tall * height / k, new float2(middle, y + 1.5f * k), k, Rgba.Black.WithAlpha(0.55f), words, Align.Center);
            Shaded(draw, new float2(middle, y - half), new float2(middle, y + half), Light, Dark, () =>
                MenuParts.Heading(draw, tall * height / k, new float2(middle, y), k, Rgba.White, words, Align.Center));
        }
    }

    /// What's drawn shaded from one colour to another, from one point to the other.
    private static void Shaded(ImDrawListPtr draw, float2 from, float2 to, Rgba first, Rgba last, Action what)
    {
        var start = draw.VtxBuffer.Count;
        what();
        ImGui.Internal.ShadeVertsLinearColorGradientKeepAlpha(draw, start, draw.VtxBuffer.Count, from, to, first.U32, last.U32);
    }
}
