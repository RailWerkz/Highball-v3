using Brutal.GlfwApi;

namespace Highball.App;

/// How far the mouse moved this frame, from the window's own cursor events. While the cursor's captured (hidden and held
/// by the window, for looking round or panning) the movement still comes through, with no edge to stop it; giving the
/// cursor back puts it where it was, a jump that isn't counted as movement.
public static class MouseInput
{
    private static double2 _last;
    private static bool _have;
    private static float2 _accumulated;

    public static float2 Delta { get; private set; }

    public static void Attach(GlfwWindow window) => window.OnCursorPos += (_, pos) =>
    {
        if (_have)
            _accumulated += new float2((float)(pos.X - _last.X), (float)(pos.Y - _last.Y));
        _last = pos;
        _have = true;
    };

    public static void SetCaptured()
    {
        _have = false;
        _accumulated = default;
    }

    /// After polling events: this frame's movement.
    public static void BeginFrame()
    {
        Delta = _accumulated;
        _accumulated = default;
    }
}
