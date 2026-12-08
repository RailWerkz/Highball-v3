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

    /// The game's window (none till it's made).
    public static nint Find()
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
            if (new string(name, 0, length) != "GLFW30")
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
