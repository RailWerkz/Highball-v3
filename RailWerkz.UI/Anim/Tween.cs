namespace RailWerkz.UI.Anim;

/// The interface's clock, and one-shot progress along it (a screen's fade). Call BeginFrame once a frame, after ImGui.NewFrame.
public static class Tween
{
    private static double _now;

    /// Seconds since the program started, on the interface clock.
    public static double Now => _now;

    /// Accessibility: everything that eases arrives at once.
    public static bool ReduceMotion { get; set; }

    /// Advances the clock.
    public static void BeginFrame(float dt) => _now += Math.Clamp(dt, 0f, 0.1f);

    /// One-shot progress: 0 at start, 1 after duration.
    public static float Progress(double start, float duration, Ease ease = Ease.OutCubic, float delay = 0f) =>
        ReduceMotion ? 1f : Easing.Apply(ease, ((float)(_now - start) - delay) / duration);
}
