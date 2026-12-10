using Brutal.ImGuiApi;
using static RailWerkz.UI.Style;

namespace RailWerkz.UI;

/// A list in a panel (Frame.Panel): a heading row naming its columns, then its rows, the accent bar across the one picked (Frame.Lit), a
/// faint wash across the one under the pointer. Picked with a click or the arrows (when it has the keys), scrolled with the wheel or by following the pick;
/// a double click or Enter opens the row picked (Opened), with a button's click.
public sealed class Table(params (string Name, float Share)[] columns)
{
    /// Which row's picked (-1: none).
    public int Picked { get; set; } = -1;

    /// The row the pick's on, opened (double-clicked, or Enter while it has the keys).
    public bool Opened { get; private set; }

    private float _scroll;
    private float? _grab;
    private int _shownPick = -1;

    private static float RowHeight => S(30f);

    /// Draws it in a panel and reads the pointer (and the arrows and Enter, if keys); rows: each row's text, a column's each.
    public void Draw(ImDrawListPtr draw, float2 min, float2 max, IReadOnlyList<string[]> rows, bool keys = true)
    {
        Opened = false;
        Picked = rows.Count == 0 ? -1 : Math.Clamp(Picked, -1, rows.Count - 1);
        if (keys && rows.Count > 0)
        {
            if (Keyboard.Pressed(ImGuiKey.DownArrow, true))
                Pick(Math.Min(Picked + 1, rows.Count - 1));
            if (Keyboard.Pressed(ImGuiKey.UpArrow, true))
                Pick(Math.Max(Picked - 1, 0));
            if (Picked >= 0 && (Keyboard.Pressed(ImGuiKey.Enter) || Keyboard.Pressed(ImGuiKey.KeypadEnter)))
                Opened = true;
        }

        Frame.Panel(draw, min, max);
        var inset = S(10f);
        var left = min.X + inset;
        var right = max.X - inset;
        var top = min.Y + inset;
        var bottom = max.Y - inset;
        var width = right - left;
        var shares = columns.Sum(c => c.Share);
        var total = rows.Count * RowHeight;

        // (The heading row, its columns' names, dim, at their lefts.)
        var headerBottom = top + Frame.HeaderHeight;
        var view = bottom - headerBottom;
        var overflow = MathF.Max(0f, total - view);
        var listRight = overflow > 0f ? right - S(14f) : right;
        var x = left;
        for (var c = 0; c < columns.Length; c++)
        {
            var w = (listRight - left) * columns[c].Share / shares;
            var text = Frame.CapsSize(Frame.SmallSize, columns[c].Name);
            Frame.Caps(draw, Frame.SmallSize, new float2(x + S(14f), top + (headerBottom - top - text.Y) * 0.5f), Frame.Dim, columns[c].Name);
            x += w;
        }

        // (The rows, under it, scrolled.)
        if (Frame.Over(new float2(left, headerBottom), new float2(right, bottom)))
            _scroll -= ImGui.GetIO().MouseWheel * RowHeight * 3f;
        if (Picked != _shownPick && Picked >= 0)
            _scroll = Math.Clamp(_scroll, (Picked + 1) * RowHeight - view, Picked * RowHeight);
        _shownPick = Picked;
        _scroll = Math.Clamp(_scroll, 0f, overflow);

        draw.PushClipRect(new float2(left, headerBottom), new float2(listRight, bottom), true);
        for (var k = (int)(_scroll / RowHeight); k < rows.Count && k * RowHeight - _scroll < view; k++)
        {
            var rowMin = new float2(left, headerBottom + k * RowHeight - _scroll);
            var rowMax = new float2(listRight, rowMin.Y + RowHeight);
            var picked = k == Picked;
            var hovered = Frame.Over(rowMin, rowMax) && rowMin.Y < bottom;
            if (picked)
                Frame.Lit(draw, rowMin, rowMax);
            else if (hovered)
                Frame.Hovered(draw, rowMin, rowMax);
            if (hovered && Keyboard.Clicked())
            {
                Pick(k);
                if (ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left))
                    Opened = true;
            }

            x = left;
            for (var c = 0; c < columns.Length && c < rows[k].Length; c++)
            {
                var w = (listRight - left) * columns[c].Share / shares;
                var text = Frame.CapsSize(Frame.TextSize, rows[k][c]);
                draw.PushClipRect(new float2(x, rowMin.Y), new float2(x + w - S(4f), rowMax.Y), true);
                Frame.Caps(draw, Frame.TextSize, new float2(x + S(14f), rowMin.Y + (RowHeight - text.Y) * 0.5f), picked ? Rgba.White : Frame.Words, rows[k][c]);
                draw.PopClipRect();
                x += w;
            }
        }

        draw.PopClipRect();
        // (Opening a row sounds as a button's click does, whether by Enter or a double click.)
        if (Opened)
            Sfx.Select();

        // (How far down it's scrolled: a bar down its right, dragged to scroll.)
        Frame.ScrollBar(draw, new float2(right - S(6f), headerBottom), new float2(right, bottom), ref _scroll, total, view, ref _grab);
    }

    private void Pick(int row)
    {
        if (row != Picked)
            Sfx.Hover();
        Picked = row;
    }
}
