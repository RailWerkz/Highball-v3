namespace RailWerkz.UI.Anim;

/// The easing the interface moves with: fast at first, settling in. Maps 0..1 to 0..1.
public static class Easing
{
    public static float OutCubic(float t) => 1f - MathF.Pow(1f - Math.Clamp(t, 0f, 1f), 3f);
}
