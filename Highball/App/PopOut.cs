using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Brutal.GlfwApi;
using Brutal.ImGuiApi;
using Brutal.ImGuiApi.Internal;

namespace Highball.App;

/// The interface's windows dragged out of the game's window, onto the desktop or another screen: ImGui's viewports, each window outside
/// the game's a window of its own (in front of the game's, and put away with it). Not in fullscreen (the game has the screen to itself).
///
/// ImGui places everything by the desktop with viewports on; the game's drawn and pointed at by the game's window, its top left at 0, 0.
/// So what ImGui's told of the desktop (where windows and screens are, where the pointer is) is told from the game's window's top left,
/// and where it puts a window turned back to the desktop's.
public static unsafe class PopOut
{
    private static GlfwWindow _window = null!;

    /// Where the game's window is on the desktop this frame.
    private static int2 _origin;

    /// How many of the pointer's and keys' events were waiting before this frame's.
    private static int _waiting;

    private static delegate* unmanaged[Cdecl]<ImGuiViewportPtr, float2, void> _setPosition;
    private static delegate* unmanaged[Cdecl]<ImGuiViewportPtr, void> _show;

    /// Set up, once ImGui's started on the game's window.
    public static void Init(GlfwWindow window)
    {
        (_window, _origin) = (window, window.Position);
        ImGui.GetIO().ConfigViewportsNoTaskBarIcon = true;
        var platform = ImGui.GetPlatformIO();
        _setPosition = (delegate* unmanaged[Cdecl]<ImGuiViewportPtr, float2, void>)platform.Platform_SetWindowPos;
        _show = (delegate* unmanaged[Cdecl]<ImGuiViewportPtr, void>)platform.Platform_ShowWindow;
        platform.Platform_GetWindowPos = Interop.CreateTrampoline(&PositionOf, "GetWindowPos");
        platform.Platform_SetWindowPos = (nint)(delegate* unmanaged[Cdecl]<ImGuiViewportPtr, float2, void>)&Place;
        platform.Platform_ShowWindow = (nint)(delegate* unmanaged[Cdecl]<ImGuiViewportPtr, void>)&Show;
    }

    /// Once a frame, before the window's events are taken.
    public static void BeforeEvents()
    {
        ref var flags = ref ImGui.GetIO().ConfigFlags;
        if (_window.IsFullscreen)
            flags &= ~ImGuiConfigFlags.ViewportsEnable;
        else
            flags |= ImGuiConfigFlags.ViewportsEnable;
        _waiting = ImGui.GetCurrentContext().InputEventsQueue.Count;
    }

    /// Once a frame, the window's events taken and the backends' frames begun, before ImGui's: what they've told it of the desktop moved
    /// to be from the game's window; and if the game's window's been moved, where the others are looked at again.
    public static void BeforeFrame()
    {
        if ((ImGui.GetIO().ConfigFlags & ImGuiConfigFlags.ViewportsEnable) == 0)
            return;
        var platform = ImGui.GetPlatformIO();
        var origin = _window.Position;
        if (origin.X != _origin.X || origin.Y != _origin.Y)
        {
            _origin = origin;
            var main = ImGui.GetMainViewport().ID;
            foreach (var viewport in platform.Viewports.Span)
                if (viewport.ID != main)
                    viewport.PlatformRequestMove = true;
        }

        var by = new float2(_origin.X, _origin.Y);
        foreach (ref var monitor in platform.Monitors.Span)
            (monitor.MainPos, monitor.WorkPos) = (monitor.MainPos - by, monitor.WorkPos - by);
        foreach (ref var e in ImGui.GetCurrentContext().InputEventsQueue.Span[_waiting..])
            // (Off every window it's told a place that's nowhere, left as it is.)
            if (e.Type == ImGuiInputEventType.MousePos && e.MousePos.PosX > -1e30f)
                (e.MousePos.PosX, e.MousePos.PosY) = (e.MousePos.PosX - by.X, e.MousePos.PosY - by.Y);
    }

    /// The next window kept in the game's window, wherever it's put: one that slides in from past its edge, or is fixed along it.
    public static void KeepNextIn() => ImGui.SetNextWindowViewport(ImGui.GetMainViewport().ID);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static float2 PositionOf(ImGuiViewportPtr viewport)
    {
        var at = ((GlfwWindow)GCHandle.FromIntPtr(viewport.PlatformHandle).Target!).Position;
        return new float2(at.X - _origin.X, at.Y - _origin.Y);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void Place(ImGuiViewportPtr viewport, float2 at) => _setPosition(viewport, new float2(at.X + _origin.X, at.Y + _origin.Y));

    /// The next window kept a window of the desktop's of its own, as any program's are: its title and buttons Windows', in its own place on the
    /// taskbar, in front of nothing.
    public static void Apart()
    {
        var apart = new ImGuiWindowClass
        {
            ParentViewportId = default, DockingAllowUnclassed = true, ViewportFlagsOverrideSet = ImGuiViewportFlags.NoAutoMerge,
            ViewportFlagsOverrideClear = ImGuiViewportFlags.NoDecoration | ImGuiViewportFlags.NoTaskBarIcon,
        };
        ImGui.SetNextWindowClass(&apart);
    }

    /// The next window, where it's out of the game's, kept in front of another (a viewport's).
    public static void OwnedBy(ImGuiID viewport)
    {
        var owned = new ImGuiWindowClass { ParentViewportId = viewport, DockingAllowUnclassed = true };
        ImGui.SetNextWindowClass(&owned);
    }

    /// A window shown, owned by the one it's of (the game's, unless it's another's: OwnedBy, or Apart: none's): Windows keeps it in front of
    /// that one, and minimizes it with it.
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void Show(ImGuiViewportPtr viewport)
    {
        const int owner = -8;
        if (ImGui.FindViewportByID(viewport.ParentViewportId) is var parent && !parent.IsNull())
            SetWindowLongPtrW(viewport.PlatformHandleRaw, owner,
                parent.ID == ImGui.GetMainViewport().ID ? Brutal.GlfwApi.Win32.Win32Extensions.GetWin32Window(_window) : parent.PlatformHandleRaw);
        _show(viewport);
    }

    [DllImport("user32")]
    private static extern nint SetWindowLongPtrW(nint window, int index, nint value);
}
