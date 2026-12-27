using Brutal.ImGuiApi;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// A panel across the foot of the screen, the world in sight over it: the Consist Creator and Time & Weather. It slides up from the
/// bottom edge and down again, stands on what's there already (the Drive panel, the strips along the train), and is as wide as the
/// screen, or in the middle of a wider one; one of them at a time, the one opened last. tall: its height at 1080 lines, less where
/// there isn't the room, down to least.
public sealed class FootPanel(float tall, float least)
{
    private const float Across = 1920f;
    private static FootPanel? _newest;

    private readonly RailWerkz.UI.Anim.Slide _slide = new();
    private float _slid, _foot;
    private bool _was;

    /// How far down the screen its top is, and how far across it reaches (none: out of sight).
    public float Top { get; private set; } = float.MaxValue;
    public float Left { get; private set; }
    public float Right { get; private set; }
    public bool Seen => _slide.Seen;

    /// Moved on for this frame, showing or not. Whether another's been opened since (it's to be put away).
    public bool Ousted(bool showing)
    {
        if (showing && !_was)
            _newest = this;
        _was = showing;
        _slid = _slide.Update(showing);
        if (!_slide.Seen)
            Top = float.MaxValue;
        return showing && _newest != this;
    }

    /// Drawn between top and bottom, clear of a panel down the screen's right (how much of it that covers) where there's room beside
    /// it; what's in it given where it is, k times its size at 1080 lines, and how tall it came out at that size. Not to be used while
    /// it slides.
    public void Draw(string id, float2 size, float top, float bottom, float covered, bool showing, Action<ImDrawListPtr, float2, float, float> inside)
    {
        var k = MathF.Min(S(1f), size.X / Across);
        var beside = size.X >= (Across + SidePanel.Framed) * k;
        // (Its frame inside that, and what's in it drawn as much smaller.)
        var rim = Casing.Rim(k);
        var within = (Across * k - rim * 2f) / Across;
        // (Moved smoothly as what it stands on comes and goes.)
        _foot = !_slide.Home || RailWerkz.UI.Anim.Tween.ReduceMotion || MathF.Abs(bottom - _foot) < 0.5f ? bottom : _foot + (bottom - _foot) * (1f - MathF.Exp(-ImGui.GetIO().DeltaTime * 14f));
        var height = Math.Clamp((_foot - top - rim * 2f) / within, least, tall);
        var high = height * within + rim * 2f;
        Left = MathF.Round((size.X - (beside ? covered : 0f) - Across * k) * 0.5f);
        Right = Left + Across * k;
        Top = _foot - high + (high + size.Y - _foot) * (1f - _slid);
        ImGui.PushFont(WordFont, 14f * within);
        DriveHud.Panel(id, new float2(Left, Top), new float2(Across * k, high), _slide.Home && showing, (draw, at) => inside(draw, at, within, height), rim);
        ImGui.PopFont();
    }
}
