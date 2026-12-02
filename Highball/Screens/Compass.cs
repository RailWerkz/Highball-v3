using System.Globalization;
using Brutal.ImGuiApi;
using Highball.World;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// The compass along the top of a view, in the editor's viewport (View) and over a game.
public static class Compass
{
    /// Which way a camera faces over a route's ground: degrees clockwise from true north (its yaw less the map's convergence there).
    public static double Heading(Camera camera, TerrainSource source)
    {
        var (_, lon) = Tiles.Inverse(source.Origin.I * Tiles.Size + camera.X, source.Origin.J * Tiles.Size - camera.Z);
        return camera.Yaw * 180.0 / Math.PI - Tiles.Convergence(lon);
    }

    /// The compass: a line along the top of a view (min to max) showing half the horizon round the way the view faces, its marks every 15
    /// degrees, the cardinal and in-between points named where they fall (fading towards the ends), and the heading (degrees clockwise
    /// from true north) in the middle.
    public static void Draw(ImDrawListPtr draw, float2 min, float2 max, double heading)
    {
        const float Span = 90f; // degrees either side of the middle
        var width = MathF.Min(S(420f), (max.X - min.X) * 0.5f);
        var (cx, y) = ((min.X + max.X) * 0.5f, min.Y + S(24f));
        var shadow = Rgba.Hex(0x000000, 0.45f);
        draw.AddLine(new float2(cx - width * 0.5f + 1f, y + 1f), new float2(cx + width * 0.5f + 1f, y + 1f), shadow, S(2f));
        draw.AddLine(new float2(cx - width * 0.5f, y), new float2(cx + width * 0.5f, y), Rgba.White.WithAlpha(0.55f), S(2f));

        string[] names = ["N", "NE", "E", "SE", "S", "SW", "W", "NW"];
        var first = (int)Math.Floor((heading - Span) / 15.0);
        for (var k = first; k * 15.0 <= heading + Span; k++)
        {
            var angle = k * 15.0;
            var off = (float)(angle - heading);
            if (MathF.Abs(off) > Span)
                continue;
            var x = cx + off / Span * width * 0.5f;
            var fade = 1f - MathF.Pow(MathF.Abs(off) / Span, 2f);
            var bearing = ((k % 24) + 24) % 24;
            var named = bearing % 3 == 0;
            var tall = named ? (bearing % 6 == 0 ? S(9f) : S(6f)) : S(4f);
            draw.AddLine(new float2(x, y - tall), new float2(x, y), Rgba.White.WithAlpha(0.8f * fade), S(1.5f));
            if (!named)
                continue;
            var name = names[bearing / 3];
            var cardinal = bearing % 6 == 0;
            var size = Canvas.TextSize(Heavy, S(cardinal ? 13f : 11f), name);
            var textAt = new float2(x - size.X * 0.5f, y + S(5f));
            Canvas.Text(draw, Heavy, S(cardinal ? 13f : 11f), textAt + new float2(1f, 1f), shadow.WithAlpha(0.45f * fade), name);
            Canvas.Text(draw, Heavy, S(cardinal ? 13f : 11f), textAt, (cardinal ? Rgba.White : Rgba.White.WithAlpha(0.7f)).WithAlpha(fade), name);
        }

        // (Where the view faces: a mark over the middle, and its bearing under the names.)
        var marker = S(5f);
        draw.AddTriangleFilled(new float2(cx - marker, y - S(14f)), new float2(cx + marker, y - S(14f)), new float2(cx, y - S(14f) + marker * 1.4f), Accent);
        var degrees = string.Create(CultureInfo.InvariantCulture, $"{((Math.Round(heading) % 360) + 360) % 360:000}°");
        var headingSize = Canvas.TextSize(Mono, S(11f), degrees);
        var headingAt = new float2(cx - headingSize.X * 0.5f, y + S(22f));
        Canvas.Text(draw, Mono, S(11f), headingAt + new float2(1f, 1f), shadow, degrees);
        Canvas.Text(draw, Mono, S(11f), headingAt, Rgba.White.WithAlpha(0.85f), degrees);
    }
}
