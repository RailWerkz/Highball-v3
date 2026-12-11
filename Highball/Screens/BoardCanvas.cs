using Brutal.ImGuiApi;
using Highball.World;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// Where a board page is looked at: the grid point at the canvas's top left, and how big a grid square is (zoom: 1 is a square of
/// BoardCanvas.Square).
public sealed class BoardView
{
    public float2 Pan;
    public float Zoom = 1f;
}

/// A board page drawn as TMDS draws it (black, thick bars with a gap at each joint, 45° slants, signals as a mast and a dot, labels in
/// their colours), the same in the game's board (lit from the interlocking) and the editor's Board tool; what's under the pointer found.
public static class BoardCanvas
{
    public const float Square = 44f;

    public static readonly Rgba Clear = Rgba.Hex(0xffffff), Occupied = Rgba.Hex(0xff0000), Routed = Rgba.Hex(0x008000), Unlined = Rgba.Hex(0x808080),
        Blocked = Rgba.Hex(0x3d6dff), Fleet = Rgba.Hex(0xffff00), ControlPoint = Rgba.Hex(0xffd599), Cyan = Rgba.Hex(0x00ffff), Tag = Rgba.Hex(0xffff00), Running = Rgba.Hex(0xfa8072), Local = Rgba.Hex(0x6a5acd), Time = Rgba.Hex(0xff8c00), Order = Rgba.Hex(0xffe14d), Hovered = Rgba.Hex(0xffa500),
        Proceed = Routed;

    /// A grid square's size on screen (pixels).
    public static float Unit(BoardView view) => S(Square) * view.Zoom;

    public static float2 ToScreen(BoardView view, float2 origin, float x, float y) =>
        origin + new float2((x - view.Pan.X) * Unit(view), (y - view.Pan.Y) * Unit(view));

    public static float2 ToGrid(BoardView view, float2 origin, float2 screen) =>
        view.Pan + (screen - origin) / Unit(view);

    /// The canvas worked: dragged with the middle button (or the left on nothing, where allowed) to look round, the wheel zooming round the
    /// pointer.
    public static void Navigate(BoardView view, float2 origin, bool hovered, bool leftPans)
    {
        var io = ImGui.GetIO();
        if (!hovered)
            return;
        if (io.MouseWheel != 0f)
        {
            var before = ToGrid(view, origin, io.MousePos);
            view.Zoom = Math.Clamp(view.Zoom * (io.MouseWheel > 0f ? 1.15f : 1f / 1.15f), Math.Min(0.25f, view.Zoom), 4f);
            view.Pan += before - ToGrid(view, origin, io.MousePos);
        }

        if (ImGui.IsMouseDragging(ImGuiMouseButton.Middle) || (leftPans && ImGui.IsMouseDragging(ImGuiMouseButton.Left)))
            view.Pan -= io.MouseDelta / Unit(view);
    }

    /// How a track item's lit, how a signal shows (its dot, fleeted), whether an item's picked out (the selection, what's hovered), its circuit,
    /// and which end of it a route goes on from (0 its first, 1 its other, -1 none).
    public sealed record Look(Func<BoardItem, Rgba> Track, Func<BoardItem, (Rgba Dot, bool Fleet)> Signal, Func<int, bool> Picked,
        Func<BoardItem, int> CircuitOf, Func<int, int>? Ahead = null);

    /// A page drawn: its track (each end a gap where it meets track of another circuit, pointed where a route goes on from it), its signals, its labels; each picked one ringed.
    public static void Draw(ImDrawListPtr draw, BoardPage page, BoardView view, float2 origin, Look look)
    {
        var unit = Unit(view);
        var thick = Math.Max(unit * 0.25f, 2f);
        var items = page.Items;
        // (The picked ones' glow; what's not lined; the rest over it.)
        var lines = new List<(int Index, float2 A, float2 B)>();
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (item.Kind != BoardItemKind.Track)
                continue;
            var (a, b) = BarOf(items, i, view, origin, look);
            lines.Add((i, a, b));
        }

        foreach (var (i, a, b) in lines)
            if (look.Picked(i))
                draw.AddLine(a, b, Accent, thick + S(6f));
        foreach (var unlined in (ReadOnlySpan<bool>)[true, false])
            foreach (var (i, a, b) in lines)
            {
                var colour = look.Track(items[i]);
                if (colour == Unlined == unlined)
                    Bar(draw, a, b, thick, colour, look.Ahead?.Invoke(i) ?? -1);
            }

        var font = ImGui.GetFont();
        var size = ImGui.GetFontSize() * Math.Clamp(view.Zoom, 0.7f, 1.6f);
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (item.Kind == BoardItemKind.Signal)
            {
                var foot = ToScreen(view, origin, item.X0, item.Y0);
                var way = item.Flip ? -1f : 1f;
                var head = foot + new float2(way * unit * 0.32f, 0f);
                var (dot, fleet) = look.Signal(item);
                if (look.Picked(i))
                    draw.AddCircleFilled(head, unit * 0.24f, Accent.WithAlpha(0.6f));
                // (Fleeted: a yellow bar pointed into its dot, as a circuit is where a route goes on, in place of its stem.)
                if (fleet)
                {
                    Bar(draw, foot, head - new float2(way * unit * 0.1f, 0f), unit * 0.23f, Fleet, 1);
                }
                else
                {
                    draw.AddLine(foot + new float2(0f, -unit * 0.1f), foot + new float2(0f, unit * 0.1f), Unlined, S(1.5f));
                    draw.AddLine(foot, head, Unlined, S(1.5f));
                }

                draw.AddCircleFilled(head, unit * 0.11f, dot);
            }
            else if (item.Kind == BoardItemKind.Label)
            {
                var colour = item.Style switch
                {
                    BoardLabelStyle.ControlPoint => ControlPoint,
                    BoardLabelStyle.Siding => Fleet,
                    BoardLabelStyle.Milepost => Clear,
                    _ => Cyan,
                };
                var scale = item.Style == BoardLabelStyle.ControlPoint ? 1f : 0.88f;
                var at = ToScreen(view, origin, item.X0, item.Y0);
                if (look.Picked(i))
                {
                    var extent = Canvas.TextSize(font, size * scale, item.Text);
                    draw.AddRect(at - new float2(extent.X * 0.5f + S(4f), extent.Y * 0.5f + S(2f)), at + new float2(extent.X * 0.5f + S(4f), extent.Y * 0.5f + S(2f)), Accent,
                        S(3f), ImDrawFlags.None, S(1.5f));
                }

                Canvas.Text(draw, font, size * scale, at - new float2(0f, size * scale * 0.5f), colour, item.Text.Length > 0 ? item.Text : "Label", Align.Center);
            }
        }
    }

    /// The item under the pointer, marked as TMDS marks it: a signal in an orange box; a switch's way, an orange square where its ways join;
    /// other track, an orange box round it.
    public static void Hover(ImDrawListPtr draw, BoardPage page, BoardView view, float2 origin, Look look, int index)
    {
        var item = page.Items[index];
        var unit = Unit(view);
        if (item.Kind == BoardItemKind.Signal)
        {
            var foot = ToScreen(view, origin, item.X0, item.Y0);
            var tip = foot.X + (item.Flip ? -1f : 1f) * unit * 0.43f;
            var pad = new float2(S(2f), unit * 0.11f + S(1f));
            draw.AddRect(new float2(Math.Min(foot.X, tip), foot.Y) - pad, new float2(Math.Max(foot.X, tip), foot.Y) + pad, Hovered, 0f, ImDrawFlags.None, S(1.5f));
            return;
        }

        if (item.Kind == BoardItemKind.Label)
        {
            var size = ImGui.GetFontSize() * Math.Clamp(view.Zoom, 0.7f, 1.6f) * (item.Style == BoardLabelStyle.ControlPoint ? 1f : 0.88f);
            var half = Canvas.TextSize(ImGui.GetFont(), size, item.Text) * 0.5f + new float2(S(4f), S(2f));
            var middle = ToScreen(view, origin, item.X0, item.Y0);
            draw.AddRect(middle - half, middle + half, Hovered, 0f, ImDrawFlags.None, S(1.5f));
            return;
        }

        var thick = Math.Max(unit * 0.25f, 2f);
        var joins = new List<float2>();
        if (item.Junction >= 0)
        {
            joins.AddRange(JoinsOf(page, item.Junction));
        }
        else
        {
            joins.AddRange(JoinsBy(page, item, look.CircuitOf).Select(j => j.At));
        }

        if (item.Junction < 0 && joins.Count == 0)
        {
            var (a, b) = BarOf(page.Items, index, view, origin, look);
            if (Distance(a, b) is var length && length < 1f)
                return;
            var side = new float2(a.Y - b.Y, b.X - a.X) * (thick * 0.5f / length);
            draw.AddQuad(a - side, b - side, b + side, a + side, Hovered, S(1.5f));
            return;
        }

        var square = JoinHalf(unit);
        foreach (var join in joins)
        {
            var at = ToScreen(view, origin, join.X, join.Y);
            draw.AddRect(at - square, at + square, Hovered, 0f, ImDrawFlags.None, S(1.5f));
        }
    }

    /// The switches a bit of track that's none of their ways leads up to the points of, in the same circuit (part of the switch, so), and
    /// where each one's ways join there.
    public static IEnumerable<(int Junction, float2 At)> JoinsBy(BoardPage page, BoardItem item, Func<BoardItem, int> circuitOf)
    {
        var circuit = circuitOf(item);
        foreach (var junction in page.Items.Where(i => i.Kind == BoardItemKind.Track && i.Junction >= 0 && circuitOf(i) == circuit).Select(i => i.Junction).Distinct())
            foreach (var join in JoinsOf(page, junction))
                if (Distance(join, new float2(item.X0, item.Y0)) < 0.1f || Distance(join, new float2(item.X1, item.Y1)) < 0.1f)
                    yield return (junction, join);
    }

    /// How big the square where a switch's ways join is, half of it, as big as a grid square's drawn.
    private static float2 JoinHalf(float unit)
    {
        var thick = Math.Max(unit * 0.25f, 2f);
        return new float2(thick * 0.6f, thick * 0.5f);
    }

    /// The switch the square of which the pointer's in, -1 none.
    public static int JoinUnder(BoardPage page, BoardView view, float2 origin, float2 mouse)
    {
        var half = JoinHalf(Unit(view)) + new float2(S(2f), S(2f));
        foreach (var junction in page.Items.Where(i => i.Kind == BoardItemKind.Track && i.Junction >= 0).Select(i => i.Junction).Distinct())
            foreach (var join in JoinsOf(page, junction))
            {
                var off = mouse - ToScreen(view, origin, join.X, join.Y);
                if (Math.Abs(off.X) <= half.X && Math.Abs(off.Y) <= half.Y)
                    return junction;
            }

        return -1;
    }

    /// Where a switch's ways join, on a page's grid.
    private static List<float2> JoinsOf(BoardPage page, int junction)
    {
        var ways = page.Items.FindAll(i => i.Kind == BoardItemKind.Track && i.Junction == junction);
        var joins = new List<float2>();
        foreach (var way in ways)
            foreach (var end in (ReadOnlySpan<float2>)[new float2(way.X0, way.Y0), new float2(way.X1, way.Y1)])
                if (ways.Exists(o => o.Route != way.Route && DistanceTo(end, new float2(o.X0, o.Y0), new float2(o.X1, o.Y1)) < 0.1f) && !joins.Exists(j => Distance(j, end) < 0.2f))
                    joins.Add(end);
        return joins;
    }

    /// A name by some track (the best of it first): over it or under it, wherever along it there's no signal, label, other track or
    /// name (taken: where the names so far are, on the grid) in the way; nowhere, over the first of it.
    public static void Name(ImDrawListPtr draw, BoardPage page, BoardView view, float2 origin, IReadOnlyList<BoardItem> by, Rgba colour, string text,
        List<(float2 From, float2 To)> taken)
    {
        if (by.Count == 0)
            return;
        var font = ImGui.GetFont();
        var label = ImGui.GetFontSize() * Math.Clamp(view.Zoom, 0.7f, 1.6f);
        var size = label * 0.9f;
        var unit = Unit(view);
        var extent = Canvas.TextSize(font, size, text) / unit;
        bool Clear(float x, float at) => !taken.Exists(t => t.To.X > x && t.From.X < x + extent.X && t.To.Y > at - extent.Y * 0.5f && t.From.Y < at + extent.Y * 0.5f) && page.Items.TrueForAll(i =>
        {
            if (i.Kind == BoardItemKind.Track)
            {
                for (var k = 0; k <= 8; k++)
                    if (DistanceTo(new float2(x + extent.X * k / 8f, at), new float2(i.X0, i.Y0), new float2(i.X1, i.Y1)) < 0.12f + extent.Y * 0.5f)
                        return false;
                return true;
            }

            var half = i.Kind == BoardItemKind.Signal ? new float2(0.25f, 0.12f) : Canvas.TextSize(font, label, i.Text) / unit * 0.5f;
            var middle = i.Kind == BoardItemKind.Signal ? i.X0 + (i.Flip ? -0.2f : 0.2f) : i.X0;
            return middle + half.X < x || middle - half.X > x + extent.X || Math.Abs(i.Y0 - at) > half.Y + extent.Y * 0.5f;
        });
        var off = Math.Max(0.35f, 0.15f + extent.Y * 0.5f);
        var (left, middle) = (Math.Min(by[0].X0, by[0].X1) + 0.1f, Math.Min(by[0].Y0, by[0].Y1) - off);
        var placed = false;
        foreach (var item in by)
        {
            var (low, high, y) = (Math.Min(item.X0, item.X1) + 0.1f, Math.Max(item.X0, item.X1), Math.Min(item.Y0, item.Y1));
            for (var x = low; !placed && x < high; x += 0.5f)
                foreach (var at in (ReadOnlySpan<float>)[y - off, y + off])
                    if (!placed && Clear(x, at))
                        (left, middle, placed) = (x, at, true);
            if (placed)
                break;
        }

        taken.Add((new float2(left, middle - extent.Y * 0.5f), new float2(left + extent.X, middle + extent.Y * 0.5f)));
        Canvas.Text(draw, font, size, ToScreen(view, origin, left, middle) - new float2(0f, size * 0.5f), colour, text);
    }

    /// Where a track's bar runs on screen: a gap short of each end that meets track of another circuit, else on past it as far as makes it whole.
    private static (float2 A, float2 B) BarOf(List<BoardItem> items, int i, BoardView view, float2 origin, Look look)
    {
        var unit = Unit(view);
        var thick = Math.Max(unit * 0.25f, 2f);
        var item = items[i];
        var (p, q) = (new float2(item.X0, item.Y0), new float2(item.X1, item.Y1));
        var circuit = look.CircuitOf(item);
        var (gapP, gapQ) = (Joint(items, i, p, circuit, look), Joint(items, i, q, circuit, look));
        var length = Distance(p, q);
        var (a, b) = (ToScreen(view, origin, p.X, p.Y), ToScreen(view, origin, q.X, q.Y));
        if (length > 0.2f)
        {
            var way = (q - p) / length;
            a += way * (gapP ? unit * 0.07f : -Reach(items, i, p, q, thick * 0.5f));
            b -= way * (gapQ ? unit * 0.07f : -Reach(items, i, q, p, thick * 0.5f));
        }

        return (a, b);
    }

    /// A bar of track, one end tapered to a blunt one half as thick (0 its first, 1 its other; -1 neither).
    private static void Bar(ImDrawListPtr draw, float2 a, float2 b, float thick, Rgba colour, int ahead)
    {
        var length = Distance(a, b);
        if (ahead < 0 || length < 1f)
        {
            draw.AddLine(a, b, colour, thick);
            return;
        }

        var (tail, tip) = ahead == 0 ? (b, a) : (a, b);
        var way = (tip - tail) / length;
        var neck = tip - way * Math.Min(thick * 0.6f, length * 0.5f);
        var side = new float2(-way.Y, way.X) * (thick * 0.5f);
        // (All one shape, so there's no seam; half a pixel on, as ImGui puts its lines, so it's in line with the bars beside it.)
        var half = new float2(0.5f, 0.5f);
        draw.PathClear();
        draw.PathLineTo(tail - side + half);
        draw.PathLineTo(neck - side + half);
        draw.PathLineTo(tip - side * 0.5f + half);
        draw.PathLineTo(tip + side * 0.5f + half);
        draw.PathLineTo(neck + side + half);
        draw.PathLineTo(tail + side + half);
        draw.PathFillConvex(colour);
    }

    /// How far past its end a track's bar is drawn (pixels): at a corner, as far as makes it whole; run on straight, so as to leave no seam.
    private static float Reach(List<BoardItem> items, int index, float2 end, float2 other, float half)
    {
        var along = (end - other) / Distance(end, other);
        var reach = 0f;
        for (var k = 0; k < items.Count; k++)
        {
            var o = items[k];
            if (k == index || o.Kind != BoardItemKind.Track)
                continue;
            var first = Near(o.X0, o.Y0, end);
            if (!first && !Near(o.X1, o.Y1, end))
                continue;
            var on = first ? new float2(o.X1, o.Y1) : new float2(o.X0, o.Y0);
            var length = Distance(end, on);
            if (length < 1e-3f)
                continue;
            var straight = (along.X * (on.X - end.X) + along.Y * (on.Y - end.Y)) / length;
            if (straight > 0.999f)
                reach = Math.Max(reach, 0.5f);
            else if (straight > -0.2f)
                reach = Math.Max(reach, 0.9f * half * MathF.Tan(MathF.Acos(straight) * 0.5f));
        }

        return reach;
    }

    /// Whether a track item's end meets track of another circuit there (a joint: a gap drawn).
    private static bool Joint(List<BoardItem> items, int index, float2 end, int circuit, Look look)
    {
        for (var k = 0; k < items.Count; k++)
        {
            var other = items[k];
            if (k == index || other.Kind != BoardItemKind.Track)
                continue;
            if ((Near(other.X0, other.Y0, end) || Near(other.X1, other.Y1, end)) && look.CircuitOf(other) != circuit)
                return true;
        }

        return false;
    }

    public static bool Near(float x, float y, float2 p) => Math.Abs(x - p.X) < 0.02f && Math.Abs(y - p.Y) < 0.02f;

    /// A page fitted in a canvas so big, in the middle of it: all that's drawn of it (its labels' words as big as they'd be), a little
    /// room round it.
    public static void Fit(BoardPage page, BoardView view, float2 area)
    {
        var room = new float2(Math.Max(area.X - S(24f), 1f), Math.Max(area.Y - S(24f), 1f));
        view.Zoom = MostFitted;
        // (Its words don't shrink as the rest does, past a size: the zoom found again with them as they come out, till it holds.)
        for (var k = 0; k < 12; k++)
        {
            var (left, top, right, bottom) = Extent(page, view);
            var unit = Unit(view);
            view.Pan = new float2((left + right - area.X / unit) * 0.5f, (top + bottom - area.Y / unit) * 0.5f);
            var by = Math.Min(room.X / ((right - left) * unit), room.Y / ((bottom - top) * unit));
            if (by >= 0.999f || view.Zoom <= LeastZoom)
                return;
            view.Zoom = Math.Max(view.Zoom * by, LeastZoom);
        }
    }

    /// The closest a page is fitted, and the furthest out any is looked at from.
    private const float MostFitted = 1.2f, LeastZoom = 0.1f;

    /// The grid a page covers, drawn looked at so.
    private static (float Left, float Top, float Right, float Bottom) Extent(BoardPage page, BoardView view)
    {
        var (left, top, right, bottom) = (float.MaxValue, float.MaxValue, float.MinValue, float.MinValue);
        var size = ImGui.GetFontSize() * Math.Clamp(view.Zoom, 0.7f, 1.6f);
        void Over(float x, float y, float2 half)
        {
            (left, right) = (Math.Min(left, x - half.X), Math.Max(right, x + half.X));
            (top, bottom) = (Math.Min(top, y - half.Y), Math.Max(bottom, y + half.Y));
        }

        foreach (var item in page.Items)
        {
            var half = item.Kind switch
            {
                BoardItemKind.Label => Canvas.TextSize(ImGui.GetFont(), size * (item.Style == BoardLabelStyle.ControlPoint ? 1f : 0.88f), item.Text) / Unit(view) * 0.5f,
                BoardItemKind.Signal => new float2(0.5f, 0.15f),
                _ => new float2(0.15f, 0.15f),
            };
            Over(item.X0, item.Y0, half);
            if (item.Kind == BoardItemKind.Track)
                Over(item.X1, item.Y1, half);
        }

        return (left, top, right, bottom);
    }

    /// The label the pointer's over, anywhere on its text (-1 none).
    public static int LabelUnder(BoardPage page, BoardView view, float2 origin, float2 mouse)
    {
        var size = ImGui.GetFontSize() * Math.Clamp(view.Zoom, 0.7f, 1.6f);
        return page.Items.FindIndex(i =>
        {
            if (i.Kind != BoardItemKind.Label)
                return false;
            var half = Canvas.TextSize(ImGui.GetFont(), size * (i.Style == BoardLabelStyle.ControlPoint ? 1f : 0.88f), i.Text) * 0.5f;
            var off = mouse - ToScreen(view, origin, i.X0, i.Y0);
            return Math.Abs(off.X) < half.X + S(4f) && Math.Abs(off.Y) < half.Y + S(2f);
        });
    }

    /// The item under the pointer (within so many pixels), nearest first; signals and labels before the track they're beside.
    public static int Under(BoardPage page, BoardView view, float2 origin, float2 mouse, float reach)
    {
        var (best, nearest) = (-1, reach);
        var unit = Unit(view);
        for (var pass = 0; pass < 2 && best < 0; pass++)
            for (var i = 0; i < page.Items.Count; i++)
            {
                var item = page.Items[i];
                float d;
                if (pass == 0 && item.Kind == BoardItemKind.Signal)
                    d = Distance(mouse, ToScreen(view, origin, item.X0, item.Y0) + new float2((item.Flip ? -1f : 1f) * unit * 0.32f, 0f));
                else if (pass == 0 && item.Kind == BoardItemKind.Label)
                    d = Distance(mouse, ToScreen(view, origin, item.X0, item.Y0)) * 0.6f;
                else if (pass == 1 && item.Kind == BoardItemKind.Track)
                    d = DistanceTo(mouse, ToScreen(view, origin, item.X0, item.Y0), ToScreen(view, origin, item.X1, item.Y1));
                else
                    continue;
                if (d < nearest)
                    (best, nearest) = (i, d);
            }

        return best;
    }

    public static float Distance(float2 a, float2 b) => MathF.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    public static float DistanceTo(float2 p, float2 a, float2 b)
    {
        var (dx, dy) = (b.X - a.X, b.Y - a.Y);
        var length = dx * dx + dy * dy;
        var t = length < 1e-6f ? 0f : Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / length, 0f, 1f);
        return Distance(p, new float2(a.X + dx * t, a.Y + dy * t));
    }

    /// The pages' grid dots (the editor's), over what's on screen.
    public static void Grid(ImDrawListPtr draw, BoardView view, float2 origin, float2 size)
    {
        var unit = Unit(view);
        if (unit < S(10f))
            return;
        var first = ToGrid(view, origin, origin);
        for (var y = MathF.Floor(first.Y); y <= first.Y + size.Y / unit + 1f; y++)
            for (var x = MathF.Floor(first.X); x <= first.X + size.X / unit + 1f; x++)
                draw.AddCircleFilled(ToScreen(view, origin, x, y), S(1.2f), Rgba.Hex(0x3a3a3a));
    }
}
