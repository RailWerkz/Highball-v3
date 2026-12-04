using System.Runtime.InteropServices;
using RailWerkz.Core.IO;

namespace Highball.App;

/// Our splash card from the moment the game starts, while the window, the GPU and its add-ons start (the game's own screens can't be
/// drawn till they have): a plain Windows window of its own, on a thread of its own, its pictures on black, each faded in and out over
/// Game.LogoFade at its times (from Game.SinceLaunch), and what's starting written small at its bottom (Status). Closed once the game's window is up, handing it the foreground as it goes (the splash, the window in front, is what has the right to give it; without that Windows puts
/// whatever was behind it in front, over the game's).
public static unsafe class Splash
{
    /// A picture (RGBA, so big), drawn so wide in the window's middle, from when to when (seconds from the start; faded in over
    /// Game.LogoFade from its start and out over it to its end).
    public readonly record struct Picture(byte[] Rgba, int Width, int Height, float DrawnWidth, double From, double Until);

    private static Thread? _thread;
    private static nint _window;
    private static volatile bool _closing;

    /// The game's window, given the foreground as the splash closes.
    private static nint _successor;

    /// Each picture as it's drawn: composited on black and brought to its drawn size once (its own bitmap), where it goes, when.
    private sealed class Layer
    {
        public required Picture Picture;
        public (int X, int Y, int W, int H) Area;
        public nint Dc, Bitmap;
        public byte Shown;
    }

    private static Layer[] _layers = [];

    /// What's starting now, and the font it's written in (made with the window).
    private static volatile string _status = "";
    private static nint _font;

    /// How far up from the card's bottom the status is written, and how tall (pixels); its font (Content/Fonts, loaded for the splash
    /// alone) and that font's name.
    private const int StatusFromBottom = 110, StatusHeight = 20;
    private const string StatusFontFile = "' Mono Regular.ttf", StatusFace = "' Mono Regular";
    private static (int W, int H) _size;
    private static WndProc? _proc;

    private const int Timer = 1;

    /// The splash shown over a screen rectangle, its pictures in turn.
    public static void Show((int X, int Y, int W, int H) rect, IReadOnlyList<Picture> pictures)
    {
        if (!OperatingSystem.IsWindows() || pictures.Count == 0)
            return;
        _size = (rect.W, rect.H);
        _layers = pictures.Where(p => p.Width > 0 && p.Height > 0).Select(p =>
        {
            var drawnHeight = p.DrawnWidth * p.Height / p.Width;
            return new Layer
            {
                Picture = p,
                Area = ((int)((rect.W - p.DrawnWidth) * 0.5f), (int)((rect.H - drawnHeight) * 0.5f), Math.Max((int)p.DrawnWidth, 1), Math.Max((int)drawnHeight, 1)),
            };
        }).ToArray();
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

    /// What's starting now, written at the card's bottom (from any thread).
    public static void Status(string text)
    {
        _status = text;
        if (_window != 0)
            InvalidateRect(_window, null, false);
    }

    /// How faded in a picture is at a moment (0 to 255).
    private static byte Alpha(Picture picture, double t) =>
        (byte)(Math.Clamp(Math.Min((t - picture.From) / Game.LogoFade, (picture.Until - t) / Game.LogoFade), 0.0, 1.0) * 255.0);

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
        Prepare();
        if (_closing)
            PostMessageW(_window, WM_CLOSE, 0, 0);
        SetTimer(_window, Timer, 16, 0);
        MSG msg;
        while (GetMessageW(&msg, 0, 0, 0) > 0)
        {
            TranslateMessage(&msg);
            DispatchMessageW(&msg);
        }

        if (_font != 0)
            DeleteObject(_font);
        foreach (var layer in _layers)
        {
            if (layer.Dc != 0)
                DeleteDC(layer.Dc);
            if (layer.Bitmap != 0)
                DeleteObject(layer.Bitmap);
        }
    }

    /// Each picture composited on black (BGRA, as Windows takes it) and brought to its drawn size in a bitmap of its own, so a frame only
    /// blends them.
    private static void Prepare()
    {
        fixed (char* file = ContentPath.Font(StatusFontFile))
            AddFontResourceExW(file, FR_PRIVATE, 0);
        fixed (char* face = StatusFace)
            _font = CreateFontW(-StatusHeight, 0, 0, 0, FW_NORMAL, 0, 0, 0, DEFAULT_CHARSET, 0, 0, CLEARTYPE_QUALITY, 0, face);
        var screen = GetDC(_window);
        foreach (var layer in _layers)
        {
            var (rgba, width, height) = (layer.Picture.Rgba, layer.Picture.Width, layer.Picture.Height);
            var bgra = new byte[width * height * 4];
            for (var i = 0; i < width * height; i++)
            {
                var a = rgba[i * 4 + 3];
                bgra[i * 4] = (byte)(rgba[i * 4 + 2] * a / 255);
                bgra[i * 4 + 1] = (byte)(rgba[i * 4 + 1] * a / 255);
                bgra[i * 4 + 2] = (byte)(rgba[i * 4] * a / 255);
            }

            var info = Header(width, height);
            layer.Dc = CreateCompatibleDC(screen);
            layer.Bitmap = CreateCompatibleBitmap(screen, layer.Area.W, layer.Area.H);
            SelectObject(layer.Dc, layer.Bitmap);
            SetStretchBltMode(layer.Dc, HALFTONE);
            fixed (byte* bits = bgra)
                StretchDIBits(layer.Dc, 0, 0, layer.Area.W, layer.Area.H, 0, 0, width, height, bits, &info, 0, SRCCOPY);
        }

        ReleaseDC(_window, screen);
    }

    private static nint Proc(nint hwnd, uint message, nint wParam, nint lParam)
    {
        switch (message)
        {
            case WM_TIMER:
                // (Repainted as a picture fades; still between.)
                var t = Game.SinceLaunch;
                if (_layers.Any(l => Alpha(l.Picture, t) != l.Shown))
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

    /// The window drawn off screen first (black, each picture blended in as faded as it is now), then shown whole: no flicker.
    private static void Paint(nint hwnd)
    {
        PAINTSTRUCT paint;
        var dc = BeginPaint(hwnd, &paint);
        var back = CreateCompatibleDC(dc);
        var bitmap = CreateCompatibleBitmap(dc, _size.W, _size.H);
        var old = SelectObject(back, bitmap);
        PatBlt(back, 0, 0, _size.W, _size.H, BLACKNESS);
        var t = Game.SinceLaunch;
        foreach (var layer in _layers)
        {
            layer.Shown = Alpha(layer.Picture, t);
            if (layer.Shown == 0 || layer.Dc == 0)
                continue;
            var blend = new BLENDFUNCTION { BlendOp = AC_SRC_OVER, SourceConstantAlpha = layer.Shown };
            AlphaBlend(back, layer.Area.X, layer.Area.Y, layer.Area.W, layer.Area.H, layer.Dc, 0, 0, layer.Area.W, layer.Area.H, blend);
        }

        // (What's starting, grey, faded in with the card's picture.)
        if (_status is { Length: > 0 } status && _font != 0)
        {
            var shown = _layers.Length > 0 ? _layers.Max(l => l.Shown) / 255f : 1f;
            var grey = (uint)(150 * shown);
            var oldFont = SelectObject(back, _font);
            SetBkMode(back, TRANSPARENT);
            SetTextColor(back, grey | grey << 8 | grey << 16);
            var area = new RECT { Left = 0, Top = _size.H - StatusFromBottom - StatusHeight, Right = _size.W, Bottom = _size.H - StatusFromBottom };
            fixed (char* text = status)
                DrawTextW(back, text, status.Length, &area, DT_CENTER | DT_SINGLELINE | DT_VCENTER | DT_NOPREFIX);
            SelectObject(back, oldFont);
        }

        BitBlt(dc, 0, 0, _size.W, _size.H, back, 0, 0, SRCCOPY);
        SelectObject(back, old);
        DeleteObject(bitmap);
        DeleteDC(back);
        EndPaint(hwnd, &paint);
    }

    private static BITMAPINFOHEADER Header(int width, int height) => new()
    {
        biSize = (uint)sizeof(BITMAPINFOHEADER),
        biWidth = width,
        biHeight = -height,
        biPlanes = 1,
        biBitCount = 32,
    };

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate nint WndProc(nint hwnd, uint message, nint wParam, nint lParam);

    private const uint WS_POPUP = 0x80000000, WS_VISIBLE = 0x10000000, WS_EX_TOOLWINDOW = 0x80;
    private const uint WM_DESTROY = 0x2, WM_PAINT = 0xF, WM_CLOSE = 0x10, WM_TIMER = 0x113;
    private const int BLACK_BRUSH = 4, IDC_ARROW = 32512, HALFTONE = 4;
    private const uint SRCCOPY = 0xCC0020, BLACKNESS = 0x42;
    private const byte AC_SRC_OVER = 0;
    private const uint FR_PRIVATE = 0x10;
    private const int FW_NORMAL = 400, DEFAULT_CHARSET = 1, CLEARTYPE_QUALITY = 5, TRANSPARENT = 1;
    private const uint DT_CENTER = 0x1, DT_VCENTER = 0x4, DT_SINGLELINE = 0x20, DT_NOPREFIX = 0x800;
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
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BLENDFUNCTION
    {
        public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat;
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
    [DllImport("user32.dll")] private static extern nint GetDC(nint hwnd);
    [DllImport("user32.dll")] private static extern int DrawTextW(nint dc, char* text, int length, RECT* rect, uint format);
    [DllImport("gdi32.dll")] private static extern nint CreateFontW(int height, int width, int escapement, int orientation, int weight, uint italic, uint underline, uint strikeOut, uint charSet, uint outPrecision, uint clipPrecision, uint quality, uint pitchAndFamily, char* face);
    [DllImport("gdi32.dll")] private static extern int AddFontResourceExW(char* file, uint flags, nint reserved);
    [DllImport("gdi32.dll")] private static extern int SetBkMode(nint dc, int mode);
    [DllImport("gdi32.dll")] private static extern uint SetTextColor(nint dc, uint color);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint hwnd, nint dc);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleBitmap(nint dc, int w, int h);
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint dc, nint obj);
    [DllImport("gdi32.dll")] private static extern int DeleteObject(nint obj);
    [DllImport("gdi32.dll")] private static extern int DeleteDC(nint dc);
    [DllImport("gdi32.dll")] private static extern int PatBlt(nint dc, int x, int y, int w, int h, uint rop);
    [DllImport("gdi32.dll")] private static extern int BitBlt(nint dc, int x, int y, int w, int h, nint src, int sx, int sy, uint rop);
    [DllImport("msimg32.dll")] private static extern int AlphaBlend(nint dc, int x, int y, int w, int h, nint src, int sx, int sy, int sw, int sh, BLENDFUNCTION blend);
    [DllImport("gdi32.dll")] private static extern int StretchDIBits(nint dc, int x, int y, int w, int h, int sx, int sy, int sw, int sh, void* bits, BITMAPINFOHEADER* info, uint usage, uint rop);
}
