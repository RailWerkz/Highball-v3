using Brutal.ImGuiApi;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// The card the network, hardware and performance windows show their figures on: rows down it, in sections each under a bright heading; a row a dim name on the left
/// and its figure on the right (coloured from green to red by how bad it is, where that's given; a swatch of colour before its name,
/// where one's given), or a graph across it. As wide as its widest row has been (it never narrows as rows change, so it holds still).
public static class OverlayCard
{
    /// A row: a heading (no figure), a figure, or a graph (drawn into its rectangle: its top left and bottom right; so tall, unscaled).
    public readonly record struct Row(string Name, string? Value = null, float? Bad = null, Rgba? Swatch = null,
        Action<ImDrawListPtr, float2, float2>? Graph = null, float GraphHeight = 0f)
    {
        public static Row Heading(string name) => new(name);
        public static Row Drawn(float height, Action<ImDrawListPtr, float2, float2> graph) => new("", Graph: graph, GraphHeight: height);
    }

    private static readonly Rgba Good = Rgba.Hex(0x3DDC97), Middling = Rgba.Hex(0xFFD23F), Bad = Rgba.Hex(0xFF5A5F);

    /// How far a figure's gone from good to bad (0 at good or better, 1 at bad or worse; either way round).
    public static float Scale(float value, float good, float bad) => Math.Clamp((value - good) / (bad - good), 0f, 1f);

    /// The colours a graph can tell its parts apart by.
    public static readonly Rgba[] Swatches =
        [Rgba.Hex(0x5B9BFF), Rgba.Hex(0x3DDC97), Rgba.Hex(0xFFD23F), Rgba.Hex(0xFF8A4C), Rgba.Hex(0xC77DFF), Rgba.Hex(0x4CD3E0),
            Rgba.Hex(0xFF6B8B), Rgba.Hex(0xA8D94E), Rgba.Hex(0xB08968), Rgba.Hex(0xF5A3D7), Rgba.Hex(0x8C93A8), Rgba.Hex(0x2F8F83)];

    /// Draws the card in a corner of a view so big (right: on the right, else the left; bottom: at the bottom, else the top); width: the
    /// widest it's been, kept by the caller (widened to fit these rows); slid: how far in from its side of the screen it is (Slide: 1 all
    /// the way). How far down the screen it reaches (none: 0); at the bottom, how far down its top is (none: the screen's height).
    public static float Draw(ImDrawListPtr draw, IReadOnlyList<Row> rows, float2 size, bool right, ref float width, float slid = 1f, bool bottom = false)
    {
        if (rows.Count == 0)
            return bottom ? size.Y : 0f;
        var (font, height, line, pad, gap, margin, swatch) = (MonoBold, S(12f), S(15f), S(12f), S(14f), S(16f), S(12f));
        var named = rows.Where(r => r.Graph is null).ToList();
        var names = named.Max(r => Canvas.TextSize(font, height, r.Name).X + (r.Swatch is null ? 0f : swatch));
        var values = named.Max(r => r.Value is { } v ? Canvas.TextSize(font, height, v).X : 0f);
        width = MathF.Max(width, MathF.Max(names + gap + values, S(220f)));
        // (A section's heading has a little room over it, but the first's.)
        float Tall(Row row, int k) => row.Graph is not null ? S(row.GraphHeight) + S(4f) : row.Value is null && k > 0 ? line + S(6f) : line;
        var cardSize = new float2(width + pad * 2f, rows.Select(Tall).Sum() + pad * 2f);
        // (Slid out past its edge of the screen by as much of it as isn't in: slid.)
        var off = (cardSize.X + margin * 2f) * (1f - slid);
        var min = new float2(right ? size.X - margin - cardSize.X + off : margin - off, bottom ? size.Y - margin - cardSize.Y : margin);
        draw.AddRectFilled(min, min + cardSize, Surface.WithAlpha(0.9f), S(6f));
        draw.AddRect(min, min + cardSize, Stroke, S(6f));

        var (left, end, y) = (min.X + pad, min.X + pad + width, min.Y + pad);
        for (var k = 0; k < rows.Count; k++)
        {
            var row = rows[k];
            var tall = Tall(row, k);
            if (row.Graph is { } drawGraph)
                drawGraph(draw, new float2(left, y + S(2f)), new float2(end, y + S(2f) + S(row.GraphHeight)));
            else if (row.Value is null)
                Canvas.Text(draw, font, height, new float2(left, y + tall - line), Accent, row.Name);
            else
            {
                var at = left;
                if (row.Swatch is { } colour)
                {
                    var middle = y + line * 0.5f - S(1f);
                    draw.AddRectFilled(new float2(at, middle - S(3.5f)), new float2(at + S(7f), middle + S(3.5f)), colour, S(1.5f));
                    at += swatch;
                }

                var figure = row.Bad is { } t ? t < 0.5f ? Rgba.Mix(Good, Middling, t * 2f) : Rgba.Mix(Middling, Bad, t * 2f - 1f) : Text;
                Canvas.Text(draw, font, height, new float2(at, y), TextDim, row.Name);
                Canvas.Text(draw, font, height, new float2(end, y), figure, row.Value, Align.Right);
            }

            y += tall;
        }

        return bottom ? min.Y : min.Y + cardSize.Y;
    }

    /// A card's title, larger, with a cross at the right to close it. Whether the cross is clicked.
    public static bool Title(string name)
    {
        var top = ImGui.GetCursorPosY();
        ImGui.PushFont(MonoBold, S(14f));
        ImGui.Text(name.ToUpperInvariant().Replace("%", "%%"));
        ImGui.PopFont();
        var close = S(18f);
        ImGui.SameLine();
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X - close);
        ImGui.SetCursorPosY(top);
        var closed = ImGui.InvisibleButton("##close", new float2(close, close));
        var (min, hovered) = (ImGui.GetItemRectMin(), ImGui.IsItemHovered());
        var list = ImGui.GetWindowDrawList();
        if (hovered)
            list.AddRectFilled(min, min + new float2(close, close), RaisedHover, S(3f));
        var (a, b) = (min + new float2(S(5f), S(5f)), min + new float2(close - S(5f), close - S(5f)));
        list.AddLine(a, b, hovered ? Text : TextDim, S(1.5f));
        list.AddLine(new float2(a.X, b.Y), new float2(b.X, a.Y), hovered ? Text : TextDim, S(1.5f));
        return closed;
    }
}
