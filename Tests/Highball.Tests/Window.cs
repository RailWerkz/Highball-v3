using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Highball.Tests;

/// The game's window, found as Windows has it (GLFW's window class, in this process), and the Windows calls the tests use on it.
internal static partial class Window
{
    [StructLayout(LayoutKind.Sequential)]
    public struct Point { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    public struct Rect { public int Left, Top, Right, Bottom; }

    private delegate bool EnumProc(nint window, nint data);

    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EnumWindows(EnumProc proc, nint data);
    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(nint window, out uint process);
    [LibraryImport("user32.dll", EntryPoint = "GetClassNameW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int GetClassName(nint window, [Out] char[] name, int length);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool IsWindowVisible(nint window);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetClientRect(nint window, out Rect rect);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool ClientToScreen(nint window, ref Point point);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetCursorPos(int x, int y);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetForegroundWindow(nint window);

    [LibraryImport("user32.dll")]
    private static partial nint GetWindow(nint window, uint which);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetWindowRect(nint window, out Rect rect);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool ShowWindow(nint window, int how);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetCursorPos(out Point point);

    [LibraryImport("user32.dll", EntryPoint = "mouse_event")]
    public static partial void MouseEvent(uint flags, int x, int y, uint data, nuint extra);
    [LibraryImport("user32.dll")]
    private static partial nint WindowFromPoint(Point point);

    /// Whether the window at this place on the screen is one of the game's.
    public static bool OursUnder(int x, int y)
    {
        GetWindowThreadProcessId(WindowFromPoint(new Point { X = x, Y = y }), out var process);
        return process == (uint)Environment.ProcessId;
    }

    /// Another program's windows up (GLFW's), what owns one, whether one's under a place on the screen, and one asked to close.
    public static List<nint> Of(int program)
    {
        var found = new List<nint>();
        var name = new char[64];
        EnumWindows((window, _) =>
        {
            GetWindowThreadProcessId(window, out var process);
            if (process == (uint)program && IsWindowVisible(window) && new string(name, 0, GetClassName(window, name, name.Length)).StartsWith("GLFW", StringComparison.Ordinal))
                found.Add(window);
            return true;
        }, 0);
        return found;
    }

    public static nint Owner(nint window) => GetWindow(window, 4);

    public static bool Under(int x, int y, int program)
    {
        GetWindowThreadProcessId(WindowFromPoint(new Point { X = x, Y = y }), out var process);
        return process == (uint)program;
    }

    [LibraryImport("user32.dll", EntryPoint = "PostMessageW")] [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PostMessage(nint window, uint message, nint w, nint l);

    public static void Close(nint window) => PostMessage(window, 0x10, 0, 0);

    /// The game's window (none till it's made).
    public static nint Find() => Find(0);

    /// The interface's window dragged out of the game's (none if there's none up).
    public static nint FindOut() => Find(Find(0)) is var found && found != 0 && IsWindowVisible(found) ? found : 0;

    private static nint Find(nint owner)
    {
        var pid = (uint)Environment.ProcessId;
        nint found = 0;
        var name = new char[64];
        EnumWindows((window, _) =>
        {
            GetWindowThreadProcessId(window, out var process);
            if (process != pid)
                return true;
            var length = GetClassName(window, name, name.Length);
            if (new string(name, 0, length) != "GLFW30" || GetWindow(window, 4) != owner)
                return true;
            found = window;
            return false;
        }, 0);
        return found;
    }

    /// Its drawing area's size, and its top left on the screen.
    public static (Point At, int Width, int Height) Client(nint window)
    {
        GetClientRect(window, out var rect);
        var at = new Point();
        ClientToScreen(window, ref at);
        return (at, rect.Right - rect.Left, rect.Bottom - rect.Top);
    }
}
