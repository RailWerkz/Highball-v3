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

    public static readonly Rgba Clear = Rgba.Hex(0xf2f2f2), Occupied = Rgba.Hex(0xe8191a), Routed = Rgba.Hex(0x0f8a1f), Unlined = Rgba.Hex(0x7d7d7d),
        Blocked = Rgba.Hex(0x3d6dff), Fleet = Rgba.Hex(0xf5e10f), ControlPoint = Rgba.Hex(0xf2a65a), Cyan = Rgba.Hex(0x29d3f2), Tag = Rgba.Hex(0xf5e10f),
        Proceed = Rgba.Hex(0x19c22e);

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
            view.Zoom = Math.Clamp(view.Zoom * (io.MouseWheel > 0f ? 1.15f : 1f / 1.15f), 0.25f, 4f);
            view.Pan += before - ToGrid(view, origin, io.MousePos);
        }

        if (ImGui.IsMouseDragging(ImGuiMouseButton.Middle) || (leftPans && ImGui.IsMouseDragging(ImGuiMouseButton.Left)))
            view.Pan -= io.MouseDelta / Unit(view);
    }

    /// Whether a switch's way is the one lined (Lined, where it's known), how a track item's lit, how a signal shows (green, fleeted), whether an item's picked out (the selection, what's hovered).
    public sealed record Look(Func<BoardItem, Rgba> Track, Func<BoardItem, (bool Proceeding, bool Fleet)> Signal, Func<int, bool> Picked,
        Func<BoardItem, int> CircuitOf, Func<BoardItem, bool>? Lined = null);

    /// A page drawn: its track (each end a gap where it meets track of another circuit), its signals, its labels; each picked one ringed.
    public static void Draw(ImDrawListPtr draw, BoardPage page, BoardView view, float2 origin, Look look)
    {
        var unit = Unit(view);
        var thick = Math.Max(S(5f) * view.Zoom, 2f);
        var items = page.Items;
        // (The picked ones' glow; a round under each end that meets track at an angle, so a corner's whole; a switch's ways; the rest over
        // them, whole past its points; then past the points of each switch lined off it, the way not lined.)
        var lines = new List<(int Index, float2 A, float2 B)>();
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (item.Kind != BoardItemKind.Track)
                continue;
            var (p, q) = (new float2(item.X0, item.Y0), new float2(item.X1, item.Y1));
            var circuit = look.CircuitOf(item);
            var (gapP, gapQ) = (Joint(items, i, p, circuit, look), Joint(items, i, q, circuit, look));
            var d = q - p;
            var length = MathF.Sqrt(d.X * d.X + d.Y * d.Y);
            if (!gapP && Angled(items, i, p))
                draw.AddCircleFilled(ToScreen(view, origin, p.X, p.Y), thick * 0.5f, look.Track(item));
            if (!gapQ && Angled(items, i, q))
                draw.AddCircleFilled(ToScreen(view, origin, q.X, q.Y), thick * 0.5f, look.Track(item));
            if (length > 0.2f)
            {
                var way = d / length;
                if (gapP)
                    p += way * 0.07f;
                if (gapQ)
                    q -= way * 0.07f;
            }

            lines.Add((i, ToScreen(view, origin, p.X, p.Y), ToScreen(view, origin, q.X, q.Y)));
        }

        foreach (var (i, a, b) in lines)
            if (look.Picked(i))
                draw.AddLine(a, b, Accent, thick + S(6f));
        foreach (var (i, a, b) in lines)
            if (items[i].Junction >= 0)
                draw.AddLine(a, b, look.Track(items[i]), thick);
        foreach (var (i, a, b) in lines)
            if (items[i].Junction < 0)
                draw.AddLine(a, b, look.Track(items[i]), thick);
        foreach (var (i, _, _) in lines)
        {
            var item = items[i];
            if (item.Junction < 0 || look.Lined is not { } lined || !lined(item) || item.X0 == item.X1 || item.Y0 == item.Y1)
                continue;
            var way = item.X1 > item.X0 ? 1f : -1f;
            if (items.Exists(o => o.Kind == BoardItemKind.Track && o.Junction < 0 && o.Y0 == item.Y0 && o.Y1 == item.Y0 &&
                                  Math.Min(o.X0, o.X1) <= item.X0 + Math.Min(way, 0f) * 0.45f + 0.02f && Math.Max(o.X0, o.X1) >= item.X0 + Math.Max(way, 0f) * 0.45f - 0.02f))
                draw.AddLine(ToScreen(view, origin, item.X0 + way * 0.14f, item.Y0), ToScreen(view, origin, item.X0 + way * 0.42f, item.Y0), Unlined, thick);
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
                var (proceeding, fleet) = look.Signal(item);
                if (look.Picked(i))
                    draw.AddCircleFilled(head, unit * 0.24f, Accent.WithAlpha(0.6f));
                draw.AddLine(foot + new float2(0f, -unit * 0.1f), foot + new float2(0f, unit * 0.1f), Clear, S(1.5f));
                draw.AddLine(foot, head, Clear, S(1.5f));
                draw.AddCircleFilled(head, unit * 0.11f, proceeding ? Proceed : Occupied);
                if (fleet)
                    Canvas.Arrow(draw, head + new float2(way * unit * 0.24f, 0f), unit * 0.2f, Fleet, item.Flip);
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

    /// A text drawn over a place on the grid (a train's name over its track).
    public static void Text(ImDrawListPtr draw, BoardView view, float2 origin, float x, float y, Rgba colour, string text)
    {
        var size = ImGui.GetFontSize() * Math.Clamp(view.Zoom, 0.7f, 1.6f) * 0.9f;
        Canvas.Text(draw, ImGui.GetFont(), size, ToScreen(view, origin, x, y) - new float2(0f, size * 0.5f), colour, text, Align.Center);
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

    /// Whether an item's end lies on other track going another way (a corner, or a switch's points).
    private static bool Angled(List<BoardItem> items, int index, float2 end)
    {
        var item = items[index];
        var (dx, dy) = (item.X1 - item.X0, item.Y1 - item.Y0);
        for (var k = 0; k < items.Count; k++)
        {
            var other = items[k];
            if (k != index && other.Kind == BoardItemKind.Track && Math.Abs(dx * (other.Y1 - other.Y0) - dy * (other.X1 - other.X0)) > 1e-3f &&
                DistanceTo(end, new float2(other.X0, other.Y0), new float2(other.X1, other.Y1)) < 0.02f)
                return true;
        }

        return false;
    }

    private static bool Near(float x, float y, float2 p) => Math.Abs(x - p.X) < 0.02f && Math.Abs(y - p.Y) < 0.02f;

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
