using Brutal.ImGuiApi;

namespace Highball.Tests;

/// Input as a player gives it: keys and mouse buttons fed to the interface as the window's own would be (ImGui's input queue, which
/// gives a press and its release a frame each), and the pointer put where it's wanted (Windows' own cursor moved there, and the interface
/// told: so the game sees it there whichever it reads).
public static class Input
{
    private static (float X, float Y)? _pointer;

    /// Once a frame: the pointer kept where it was put (a real mouse moved meanwhile doesn't move it off).
    internal static void Frame()
    {
        if (_pointer is var (x, y))
            Point(x, y);
    }

    /// A key pressed and let go.
    public static void Press(ImGuiKey key)
    {
        var io = ImGui.GetIO();
        io.AddKeyEvent(key, true);
        io.AddKeyEvent(key, false);
    }

    /// The left button clicked where the pointer is.
    public static void Click()
    {
        var io = ImGui.GetIO();
        io.AddMouseButtonEvent(0, true);
        io.AddMouseButtonEvent(0, false);
    }

    /// The left button pressed (held till Up), where the pointer is.
    public static void Down() => ImGui.GetIO().AddMouseButtonEvent(0, true);

    /// The left button let go.
    public static void Up() => ImGui.GetIO().AddMouseButtonEvent(0, false);

    /// A key pressed with Ctrl held, and let go.
    public static void Ctrl(ImGuiKey key)
    {
        var io = ImGui.GetIO();
        io.AddKeyEvent(ImGuiKey.Mod_Ctrl, true);
        io.AddKeyEvent(ImGuiKey.LeftCtrl, true);
        io.AddKeyEvent(key, true);
        io.AddKeyEvent(key, false);
        io.AddKeyEvent(ImGuiKey.LeftCtrl, false);
        io.AddKeyEvent(ImGuiKey.Mod_Ctrl, false);
    }

    /// The mouse wheel turned (steps: forward positive).
    public static void Wheel(float steps) => ImGui.GetIO().AddMouseWheelEvent(0f, steps);

    /// The pointer put at this place in the window (its own pixels from its top left).
    public static void Point(float x, float y)
    {
        // (Whole pixels, as Windows has it: a part of one more would look moved to and fro.)
        (x, y) = (MathF.Floor(x), MathF.Floor(y));
        _pointer = (x, y);
        var window = Window.Find();
        if (window != 0)
        {
            var (at, _, _) = Window.Client(window);
            Window.SetCursorPos(at.X + (int)x, at.Y + (int)y);
        }

        ImGui.GetIO().AddMousePosEvent(x, y);
    }

    /// The pointer left alone where it is (a hand off the mouse, on the keys), till it's next put somewhere.
    public static void LetGo() => _pointer = null;

    /// The pointer put in the middle of the window.
    public static void PointAtMiddle()
    {
        var size = ImGui.GetIO().DisplaySize;
        Point(size.X * 0.5f, size.Y * 0.5f);
    }

    /// The game's window brought in front (so Windows gives it the pointer and draws it on top).
    public static void Front()
    {
        if (Window.Find() is var window and not 0)
            Window.SetForegroundWindow(window);
    }
}
