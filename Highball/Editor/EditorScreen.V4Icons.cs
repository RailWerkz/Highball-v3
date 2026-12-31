using System.Globalization;
using Brutal.ImGuiApi;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// EDITOR_V4's pictures, in two tones: what a thing is in the text's colour, the part of it the tool works on in the accent; a signal's
/// lamps in their aspects' colours. Each drawn as an SVG path on a square of 24 (M, L, H, V, C, A and Z, small letters from where the
/// last left off), turned to lines once and kept.
public sealed partial class EditorScreen
{
    /// The main strokes, the accent's, and the lamps lit clear, approach and stop.
    private sealed record Glyph(string Main = "", string Accent = "", string Clear = "", string Approach = "", string Stop = "");

    private static string Ring(double x, double y, double r) =>
        string.Create(CultureInfo.InvariantCulture, $"M{x - r} {y}a{r} {r} 0 1 0 {2 * r} 0a{r} {r} 0 1 0 {-2 * r} 0z");

    private static readonly Dictionary<string, Glyph> Glyphs = new()
    {
        ["select"] = new("", "M6 3l12 9-6 1-3 6z"),
        ["move"] = new("M12 3v18M3 12h18", "M9 6l3-3 3 3M9 18l3 3 3-3M6 9l-3 3 3 3M18 9l3 3-3 3"),
        ["track"] = new("M4 6h16M4 12h16M4 18h16", "M8 3v18M16 3v18"),
        ["parallel"] = new("M4 3v18M9 3v18", "M15 3v18M20 3v18"),
        ["turnout"] = new("M7 21V3", "M7 17c0-7 10-6 10-14"),
        ["crossover"] = new("M5 3v18M19 3v18", "M5 18L19 6"),
        ["wye"] = new("M12 21v-7", "M12 14c0-6-7-5-7-11M12 14c0-6 7-5 7-11"),
        ["diamond"] = new("M5 3l14 18", "M19 3L5 21"),
        ["connect"] = new("M4 3v18M20 3v18", "M4 12h16"),
        ["derail"] = new("M7 3v18M17 3v18", "M4 15l6-6M7 9h3v3"),
        ["worksign"] = new("M6 3h12v11H6z", "M9 7h6M9 10h6M12 14v7M9 21h6"),
        ["split"] = new("M12 3v5M12 16v5", "M6 12h12"),
        ["measure"] = new("M2 9h20v7H2z", "M7 9v4M12 9v4M17 9v4"),
        ["bridge"] = new("M2 9h20M4 9v11M20 9v11", "M4 18c4-8 12-8 16 0"),
        ["outline"] = new("M5 5l15 2-3 13-13-3z", "", Ring(5, 5, 1.8) + Ring(20, 7, 1.8) + Ring(17, 20, 1.8) + Ring(4, 17, 1.8)),
        ["spans"] = new("M2 8h20v9H2z", "M2 17l5-9 5 9 5-9 5 9"),
        ["wall"] = new("M3 9h18v11H3z", "M3 14.5h18M9 9v5.5M15 9v5.5M12 14.5V20"),
        ["tunnel"] = new("M3 20v-7a9 9 0 0 1 18 0v7", "M8 20v-6a4 4 0 0 1 8 0v6"),
        ["color"] = new("M7 1h10v17H7zM12 18v5", "", Ring(12, 4.6, 1.9), Ring(12, 9.5, 1.9), Ring(12, 14.4, 1.9)),
        ["searchlight"] = new(Ring(12, 9, 7.5) + "M12 17v6", "", Ring(12, 9, 3.4)),
        ["position"] = new(Ring(12, 9, 8) + "M12 17v6", "", "", Ring(12, 4.5, 1.8) + Ring(12, 9, 1.8) + Ring(12, 13.5, 1.8)),
        ["colorposition"] = new(Ring(12, 9, 8) + "M12 17v6", "", Ring(12, 4.7, 1.8) + Ring(12, 13.3, 1.8), "", Ring(7.7, 9, 1.8) + Ring(16.3, 9, 1.8)),
        ["dwarf"] = new("M7 8h10v12H7zM4 20h16", "", "", Ring(12, 11.5, 1.9), Ring(12, 16.5, 1.9)),
        ["joint"] = new("M2 14h8M14 14h8", "M12 7v14"),
        ["signalbridge"] = new("M3 21V5h18v16M3 9h18", "M9 9v6M15 9v6"),
        ["house"] = new("M4 20V10l8-6 8 6v10z", "M10 20v-6h4v6"),
        ["test"] = new("M3 2h9v15H3zM7.5 17v5", "M14 12l3 3 5-7", Ring(7.5, 6.5, 1.8) + Ring(7.5, 12.5, 1.8)),
        ["board"] = new("M2 4h20v15H2z", "M5 9h14M5 14h5l3-5"),
        ["road"] = new("M7 3L3 21M17 3l4 18", "M12 3v4M12 10v4M12 17v4"),
        ["crossing"] = new("M12 9v13", "M4 4l16 9M20 4L4 13"),
        ["lot"] = new("M3 4h18v16H3z", "M8 4v8M13 4v8M18 4v8"),
        ["building"] = new("M5 21V3h14v18z", "M9 7h2M13 7h2M9 11h2M13 11h2M9 15h2M13 15h2"),
        ["prop"] = new("M4 7l8-4 8 4v10l-8 4-8-4z", "M4 7l8 4 8-4M12 11v10"),
        ["truck"] = new("M2 6h12v11H2zM14 10h4l4 4v3h-8z", Ring(7, 18, 2) + Ring(18, 18, 2)),
        ["sign"] = new("M12 13v9", "M4 3h16v10H4z"),
        ["milepost"] = new("M8 2h8v20H8z", "M12 6v7"),
        ["light"] = new("M7 22V6c0-4 8-4 9 0", "M12 7h8l-2 4h-4z"),
        ["pole"] = new("M12 2v20", "M5 6h14M7 11h10"),
        ["row"] = new("M4 5v16M12 5v16M20 5v16", "M2 8h20"),
        ["fence"] = new("M3 3v18M21 3v18M3 5h18", "M3 13l8-8M3 21L19 5M9 21l12-12M17 21l4-4M21 13l-8-8M21 21L5 5M15 21L3 9M7 21l-4-4"),
        ["gate"] = new("M2 3v18M22 3v18M2 6h9v13H2M22 6h-9v13h9", "M2 19L11 6M22 19L13 6"),
        ["wire"] = new("M4 4v17M20 4v17", "M4 7c5 6 11 6 16 0"),
        ["flatten"] = new("M2 17h20", "M7 6v7M12 6v7M17 6v7"),
        ["smooth"] = new("M2 20h20", "M2 14c5-9 7-9 10-3c3 6 6 4 10-4"),
        ["slope"] = new("M3 20h18V7", "M3 20L21 7"),
        ["undo"] = new("M8 5L4 9l4 4M4 9h10a5 5 0 0 1 0 10h-4"),
        ["redo"] = new("M16 5l4 4-4 4M20 9H10a5 5 0 0 0 0 10h4"),
        ["unshape"] = new("", "M8 5L4 9l4 4M4 9h10a5 5 0 0 1 0 10h-4"),
        ["paint"] = new("M14 3l7 7-8 7-6-6z", "M7 12l-4 9 9-4"),
        ["tree"] = new("M12 17v6", "M12 2l6 9h-3l4 6H5l4-6H6z"),
        ["erase"] = new("M4 15L14 5l6 6-9 9H8z", "M9 10l6 6"),
        ["download"] = new("M3 16v5h18v-5", "M12 3v12M7 10l5 5 5-5"),
        ["speed"] = new("M5 2h14v20H5z", "M9 7h6M9 12h6"),
        ["pin"] = new(Ring(12, 10, 2), "M12 22c-5-6-7-9-7-12a7 7 0 0 1 14 0c0 3-2 6-7 12z"),
        ["industry"] = new("M2 21V10l6 4v-4l6 4v7z", "M14 21V4h5v17z"),
        ["yard"] = new("M2 12h20", "M6 12c3-8 9-8 12 0M6 12c3 8 9 8 12 0"),
        ["detector"] = new("M12 22V11", "M8 15a6 6 0 1 1 8 0"),
        ["table"] = new("M2 4h20v16H2z", "M2 9h20M9 4v16"),
        ["train"] = new("M3 6h12l6 6v5H3z", "M7 21v-4M17 21v-4M7 10h5"),
        ["clock"] = new(Ring(12, 12, 9.5), "M12 6v6l4 2"),
        ["grade"] = new("M3 3v18h18", "M6 17l5-6 4 2 6-8"),
        ["map"] = new("M2 6l7-3 6 3 7-3v15l-7 3-6-3-7 3z", "M9 3v15M15 6v15"),
        ["statistics"] = new("M3 21h18", "M6 17v-5M12 17V5M18 17v-8"),
        ["focus"] = new(Ring(12, 12, 6) + "M12 1v5M12 18v5M1 12h5M18 12h5"),
        ["more"] = new("M4 6h16M4 12h16M4 18h16"),
        ["close"] = new("M5 5l14 14M19 5L5 19"),
        ["find"] = new(Ring(10, 10, 6.5) + "M15 15l6 6"),
    };

    /// A picture drawn in a square, its top left at a point.
    private static void DrawGlyph(ImDrawListPtr list, string name, float2 at, float size, Rgba colour, Rgba accent, float alpha = 1f, bool plain = false)
    {
        var glyph = Glyphs[name];
        var unit = size / 24f;
        var stroke = MathF.Max(1.2f, unit * 2f);
        Draw(glyph.Main, colour);
        Draw(glyph.Accent, accent);
        Lamp(glyph.Clear, plain ? colour : Style.Clear);
        Lamp(glyph.Approach, plain ? colour : Approach);
        Lamp(glyph.Stop, plain ? colour : Stop);

        void Draw(string path, Rgba ink)
        {
            foreach (var (points, closed) in Strokes.Of(path))
                list.AddPolyline(Placed(points), ink.Fade(alpha), closed ? ImDrawFlags.Closed : ImDrawFlags.None, stroke);
        }

        void Lamp(string path, Rgba ink)
        {
            foreach (var (points, _) in Strokes.Of(path))
                list.AddConvexPolyFilled(Placed(points), ink.Fade(alpha));
        }

        float2[] Placed(float2[] points)
        {
            var placed = new float2[points.Length];
            for (var k = 0; k < points.Length; k++)
                placed[k] = at + points[k] * unit;
            return placed;
        }
    }
}
