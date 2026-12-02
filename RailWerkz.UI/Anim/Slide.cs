using Brutal.ImGuiApi;

namespace RailWerkz.UI.Anim;

/// How far a panel's slid into view from its edge of the screen: toward in while it's shown, toward out while it isn't, at an even rate
/// (a quarter of a second either way), turning round from wherever it is; eased so it comes in quickly and settles, and goes out the
/// same way backward. With reduced motion (Tween.ReduceMotion) it's in or out at once.
public sealed class Slide
{
    private const float Seconds = 0.25f;
    private float _in;

    /// Moved on by this frame's time (once a frame); how far in it is now, eased (0 out of sight, 1 all the way in).
    public float Update(bool shown)
    {
        _in = Tween.ReduceMotion ? (shown ? 1f : 0f) : Math.Clamp(_in + (shown ? 1f : -1f) * ImGui.GetIO().DeltaTime / Seconds, 0f, 1f);
        return Eased;
    }

    /// How far in it is, eased.
    public float Eased => Easing.OutCubic(_in);

    /// Whether any of it's in sight, and whether it's all the way in (to be used).
    public bool Seen => _in > 0f;
    public bool Home => _in >= 1f;
}
