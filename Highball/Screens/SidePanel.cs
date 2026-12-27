using Brutal.ImGuiApi;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// A panel down the right of the screen, about what's selected in a game (a vehicle: VehicleWindow; a coupling: CouplingWindow): it
/// slides in from the right edge and out again, hung from the menu bar (or the performance card), as tall as what's in it and no taller,
/// and never over what's along the foot of the screen (the train's pictures, the Drive panel).
public sealed class SidePanel
{
    /// Its width at 1080 lines (the Drive panel's side's), its margins, and how wide what's in it is.
    public const float Wide = 520f, Margin = 14f, Inside = Wide - Margin * 2f - 6f;

    /// How wide it is with its frame.
    public const float Framed = Wide + Casing.Wide * 2f;

    private readonly RailWerkz.UI.Anim.Slide _slide = new();
    private float _foot, _slid;

    /// How tall it is with all that's in it (at 1080 lines; 0 till it's been drawn), and whether there's less room than that.
    private float _tall;
    private bool _short;

    /// How much of the screen's right it covers.
    public float Covers { get; private set; }

    /// Moved on for this frame, showing or not: whether any of it's in sight.
    public bool Update(bool showing)
    {
        _slid = _slide.Update(showing);
        Covers = 0f;
        return _slide.Seen;
    }

    /// Drawn from top, no farther down than bottom, what's in it (given where it is, k times its size at 1080 lines, and how big); not to be clicked while
    /// it slides.
    public void Draw(string id, float2 size, float top, float bottom, bool showing, Action<ImDrawListPtr, float2, float, float2> inside)
    {
        var k = MathF.Min(S(1f), size.X / 1920f);
        var rim = Casing.Rim(k);
        var width = MathF.Round(Wide * k) + rim * 2f;
        Covers = width * _slid;
        // (Moved smoothly as the Drive panel comes and goes under it.)
        _foot = !_slide.Home || RailWerkz.UI.Anim.Tween.ReduceMotion || MathF.Abs(bottom - _foot) < 0.5f ? bottom : _foot + (bottom - _foot) * (1f - MathF.Exp(-ImGui.GetIO().DeltaTime * 14f));
        var min = new float2(MathF.Round(size.X - Covers), MathF.Round(top));
        var box = new float2(width, MathF.Max(MathF.Round(_foot) - min.Y, 1f));
        _short = _tall * k + rim * 2f > box.Y + 0.5f;
        if (_tall > 0f && !_short)
            box.Y = MathF.Round(_tall * k) + rim * 2f;
        DriveHud.Panel(id, min, box, _slide.Home && showing, (draw, at) => inside(draw, at, k, box - new float2(rim, rim) * 2f), rim);
    }

    /// Its page, from so far down it to its foot, scrolled where it's longer.
    public void Page(string id, float2 at, float2 box, float k, float over, Action<Column> page)
    {
        ImGui.SetCursorScreenPos(at + new float2(k, over * k));
        ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarSize, 7f * k);
        ImGui.PushFont(WordFont, 14f * k);
        if (ImGui.BeginChild(id, new float2(box.X - 2f * k, MathF.Max(box.Y - (over + 1f) * k, 1f)), ImGuiChildFlags.None, _short ? ImGuiWindowFlags.None : ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse))
        {
            var from = new float2(at.X + Margin * k, ImGui.GetCursorScreenPos().Y + 10f * k);
            var column = new Column(ImGui.GetWindowDrawList(), from, Inside * k, k);
            page(column);
            _tall = MathF.Ceiling(over + 10f + (column.Y - from.Y) / k + 12f);
            // (As long as what's on it, for its scroll bar.)
            ImGui.SetCursorScreenPos(new float2(from.X, column.Y + 10f * k));
            ImGui.Dummy(new float2(1f, 1f));
        }

        ImGui.EndChild();
        ImGui.PopFont();
        ImGui.PopStyleVar();
    }

    /// The cross in the top right corner of its head (corner), that closes it: whether it's clicked.
    public static bool Cross(ImDrawListPtr draw, float2 corner, float k)
    {
        var close = 22f * k;
        ImGui.SetCursorScreenPos(new float2(corner.X - close - 3f * k, corner.Y + 3f * k));
        var closed = ImGui.InvisibleButton("##close", new float2(close, close));
        var (from, colour) = (ImGui.GetItemRectMin(), ImGui.IsItemHovered() ? Text : TextDim);
        var (a, b) = (from + new float2(6f, 6f) * k, from + new float2(16f, 16f) * k);
        draw.AddLine(a, b, colour, 1.6f * k);
        draw.AddLine(new float2(a.X, b.Y), new float2(b.X, a.Y), colour, 1.6f * k);
        return closed;
    }
}
