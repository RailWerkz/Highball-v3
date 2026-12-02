using System.Runtime.InteropServices;

namespace Highball.App;

/// The BRUTAL logo on black from the moment the game starts, while the window, the GPU and its add-ons start (the game's own BRUTAL
/// screen can't be drawn till they have): a plain Windows window of its own, on a thread of its own, over where the game's window will
/// be, the logo as big and faded in as the BRUTAL screen has it at the same moment (both timed from Game.SinceLaunch), so the game's
/// window takes over from it seamlessly. Closed once the game's window is up, handing it the foreground as it goes (the splash, the
/// window in front, is what has the right to give it; without that Windows puts whatever was behind it in front, over the game's).
public static unsafe class Splash
{
    private static Thread? _thread;
    private static nint _window;
    private static volatile bool _closing;

    /// The game's window, given the foreground as the splash closes.
    private static nint _successor;

    /// The logo composited on black (BGRA, as Windows takes it), its size, and where it's drawn in the window.
    private static byte[] _logo = [];
    private static int _logoWidth, _logoHeight;
    private static (int X, int Y, int W, int H) _area;
    private static WndProc? _proc;

    private const int Timer = 1;

    /// The splash shown over a screen rectangle, the logo (RGBA, so big) drawn so wide in its middle.
    public static void Show((int X, int Y, int W, int H) rect, byte[] rgba, int width, int height, float drawnWidth)
    {
        if (!OperatingSystem.IsWindows() || width <= 0 || height <= 0)
            return;
        (_logoWidth, _logoHeight) = (width, height);
        _logo = new byte[width * height * 4];
        for (var i = 0; i < width * height; i++)
        {
            var a = rgba[i * 4 + 3];
            _logo[i * 4] = (byte)(rgba[i * 4 + 2] * a / 255);
            _logo[i * 4 + 1] = (byte)(rgba[i * 4 + 1] * a / 255);
            _logo[i * 4 + 2] = (byte)(rgba[i * 4] * a / 255);
        }

        var drawnHeight = drawnWidth * height / width;
        _area = ((int)((rect.W - drawnWidth) * 0.5f), (int)((rect.H - drawnHeight) * 0.5f), (int)drawnWidth, (int)drawnHeight);
        _thread = new Thread(() => Run(rect)) { IsBackground = true, Name = "Splash" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
    }

    /// The game's window shown at once when it's shown (Windows fades a window in; the splash would be gone before it was there).
    public static void ShowAtOnce(nint window)
    {
        if (!OperatingSystem.IsWindows())
            return;
        var on = 1;
        DwmSetWindowAttribute(window, DWMWA_TRANSITIONS_FORCEDISABLED, &on, sizeof(int));
    }

    /// The splash taken away (the game's window is up), the game's window put in front.
    public static void Close(nint successor)
    {
        if (_thread is null || _closing)
            return;
        _successor = successor;
        _closing = true;
        if (_window != 0)
            PostMessageW(_window, WM_CLOSE, 0, 0);
    }

    private static void Run((int X, int Y, int W, int H) rect)
    {
        var instance = GetModuleHandleW(null);
        _proc = Proc;
        fixed (char* name = "HighballSplash")
        {
            var cls = new WNDCLASSEXW
            {
                cbSize = (uint)sizeof(WNDCLASSEXW),
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_proc),
                hInstance = instance,
                hCursor = LoadCursorW(0, IDC_ARROW),
                hbrBackground = GetStockObject(BLACK_BRUSH),
                lpszClassName = name,
            };
            RegisterClassExW(&cls);
            _window = CreateWindowExW(WS_EX_TOOLWINDOW, name, name, WS_POPUP | WS_VISIBLE, rect.X, rect.Y, rect.W, rect.H, 0, 0, instance, 0);
        }

        if (_window == 0)
            return;
        if (_closing)
            PostMessageW(_window, WM_CLOSE, 0, 0);
        SetTimer(_window, Timer, 16, 0);
        MSG msg;
        while (GetMessageW(&msg, 0, 0, 0) > 0)
        {
            TranslateMessage(&msg);
            DispatchMessageW(&msg);
        }
    }

    private static nint Proc(nint hwnd, uint message, nint wParam, nint lParam)
    {
        switch (message)
        {
            case WM_TIMER:
                // (Repainted while the logo fades in; still after.)
                if (Game.SinceLaunch <= Game.LogoFade + 0.1)
                    InvalidateRect(hwnd, null, false);
                return 0;
            case WM_PAINT:
                Paint(hwnd);
                return 0;
            case WM_CLOSE:
                KillTimer(hwnd, Timer);
                SetForegroundWindow(_successor);
                DestroyWindow(hwnd);
                return 0;
            case WM_DESTROY:
                PostQuitMessage(0);
                return 0;
        }

        return DefWindowProcW(hwnd, message, wParam, lParam);
    }

    private static void Paint(nint hwnd)
    {
        PAINTSTRUCT paint;
        var dc = BeginPaint(hwnd, &paint);
        var alpha = (float)Math.Clamp(Game.SinceLaunch / Game.LogoFade, 0.0, 1.0);
        var pixels = _logo;
        if (alpha < 1f)
        {
            pixels = new byte[_logo.Length];
            var scale = (int)(alpha * 256f);
            for (var i = 0; i < pixels.Length; i++)
                pixels[i] = (byte)(_logo[i] * scale >> 8);
        }

        var info = new BITMAPINFOHEADER
        {
            biSize = (uint)sizeof(BITMAPINFOHEADER),
            biWidth = _logoWidth,
            biHeight = -_logoHeight,
            biPlanes = 1,
            biBitCount = 32,
        };
        SetStretchBltMode(dc, HALFTONE);
        fixed (byte* bits = pixels)
            StretchDIBits(dc, _area.X, _area.Y, _area.W, _area.H, 0, 0, _logoWidth, _logoHeight, bits, &info, 0, SRCCOPY);
        EndPaint(hwnd, &paint);
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate nint WndProc(nint hwnd, uint message, nint wParam, nint lParam);

    private const uint WS_POPUP = 0x80000000, WS_VISIBLE = 0x10000000, WS_EX_TOOLWINDOW = 0x80;
    private const uint WM_DESTROY = 0x2, WM_PAINT = 0xF, WM_CLOSE = 0x10, WM_TIMER = 0x113;
    private const int BLACK_BRUSH = 4, IDC_ARROW = 32512, HALFTONE = 4;
    private const uint SRCCOPY = 0xCC0020;
    private const int DWMWA_TRANSITIONS_FORCEDISABLED = 3;

    [StructLayout(LayoutKind.Sequential)]
    private struct WNDCLASSEXW
    {
        public uint cbSize, style;
        public nint lpfnWndProc;
        public int cbClsExtra, cbWndExtra;
        public nint hInstance, hIcon, hCursor, hbrBackground;
        public char* lpszMenuName, lpszClassName;
        public nint hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public nint hwnd;
        public uint message;
        public nint wParam, lParam;
        public uint time;
        public int x, y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PAINTSTRUCT
    {
        public nint hdc;
        public int fErase, left, top, right, bottom, fRestore, fIncUpdate;
        public fixed byte rgbReserved[32];
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth, biHeight;
        public ushort biPlanes, biBitCount;
        public uint biCompression, biSizeImage;
        public int biXPelsPerMeter, biYPelsPerMeter;
        public uint biClrUsed, biClrImportant;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandleW(string? name);
    [DllImport("user32.dll")] private static extern ushort RegisterClassExW(WNDCLASSEXW* cls);
    [DllImport("user32.dll")] private static extern nint CreateWindowExW(uint exStyle, char* cls, char* name, uint style, int x, int y, int w, int h, nint parent, nint menu, nint instance, nint param);
    [DllImport("user32.dll")] private static extern nint DefWindowProcW(nint hwnd, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern int GetMessageW(MSG* msg, nint hwnd, uint min, uint max);
    [DllImport("user32.dll")] private static extern int TranslateMessage(MSG* msg);
    [DllImport("user32.dll")] private static extern nint DispatchMessageW(MSG* msg);
    [DllImport("user32.dll")] private static extern int PostMessageW(nint hwnd, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern void PostQuitMessage(int code);
    [DllImport("user32.dll")] private static extern int DestroyWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern nint LoadCursorW(nint instance, nint name);
    [DllImport("user32.dll")] private static extern nint SetTimer(nint hwnd, nint id, uint ms, nint proc);
    [DllImport("user32.dll")] private static extern int KillTimer(nint hwnd, nint id);
    [DllImport("user32.dll")] private static extern int InvalidateRect(nint hwnd, void* rect, bool erase);
    [DllImport("user32.dll")] private static extern nint BeginPaint(nint hwnd, PAINTSTRUCT* paint);
    [DllImport("user32.dll")] private static extern int EndPaint(nint hwnd, PAINTSTRUCT* paint);
    [DllImport("user32.dll")] private static extern int SetForegroundWindow(nint hwnd);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(nint hwnd, int attribute, void* value, int size);
    [DllImport("gdi32.dll")] private static extern nint GetStockObject(int index);
    [DllImport("gdi32.dll")] private static extern int SetStretchBltMode(nint dc, int mode);
    [DllImport("gdi32.dll")] private static extern int StretchDIBits(nint dc, int x, int y, int w, int h, int sx, int sy, int sw, int sh, void* bits, BITMAPINFOHEADER* info, uint usage, uint rop);
}
