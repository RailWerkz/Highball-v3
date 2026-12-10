using System.IO.Compression;
using System.Runtime.InteropServices;

namespace Highball.Tests;

/// A picture of the game's window as Windows shows it (PrintWindow, its whole content as composed), saved as a PNG.
internal static partial class Screenshot
{
    [LibraryImport("user32.dll")] private static partial nint GetDC(nint window);
    [LibraryImport("user32.dll")] private static partial int ReleaseDC(nint window, nint dc);
    [LibraryImport("gdi32.dll")] private static partial nint CreateCompatibleDC(nint dc);
    [LibraryImport("gdi32.dll")] private static partial nint CreateCompatibleBitmap(nint dc, int width, int height);
    [LibraryImport("gdi32.dll")] private static partial nint SelectObject(nint dc, nint thing);
    [LibraryImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DeleteObject(nint thing);
    [LibraryImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DeleteDC(nint dc);
    [LibraryImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool BitBlt(nint to, int x, int y, int width, int height, nint from, int fromX, int fromY, int op);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool PrintWindow(nint window, nint dc, int flags);
    [LibraryImport("gdi32.dll")] private static unsafe partial int GetDIBits(nint dc, nint bitmap, uint start, uint lines, byte* bits, Header* info, uint usage);

    [StructLayout(LayoutKind.Sequential)]
    private struct Header
    {
        public int Size, Width, Height;
        public short Planes, BitCount;
        public int Compression, SizeImage, XPelsPerMeter, YPelsPerMeter, ClrUsed, ClrImportant;
    }

    private const int RenderFullContent = 2, ClientOnly = 1, SourceCopy = 0x00CC0020;

    /// Why there's none, or null once it's saved.
    public static unsafe string? Take(string path, nint window = 0)
    {
        if (window == 0)
            window = Window.Find();
        if (window == 0 || !Window.IsWindowVisible(window))
            return "the window isn't up";
        var (at, width, height) = Window.Client(window);
        if (width <= 0 || height <= 0)
            return "the window has no size";

        var bgra = Grab(window, width, height, true);
        // (All black: drawn where PrintWindow can't see it; taken off the screen instead, the window in front.)
        if (bgra.All(b => b == 0 || b == 255))
        {
            Window.SetForegroundWindow(window);
            Thread.Sleep(100);
            bgra = Grab(0, width, height, false, at.X, at.Y);
        }

        File.WriteAllBytes(path, Png(bgra, width, height));
        return null;
    }

    private static unsafe byte[] Grab(nint window, int width, int height, bool print, int x = 0, int y = 0)
    {
        var screen = GetDC(0);
        var dc = CreateCompatibleDC(screen);
        var bitmap = CreateCompatibleBitmap(screen, width, height);
        var old = SelectObject(dc, bitmap);
        if (print)
            PrintWindow(window, dc, RenderFullContent | ClientOnly);
        else
            BitBlt(dc, 0, 0, width, height, screen, x, y, SourceCopy);
        SelectObject(dc, old);
        var pixels = new byte[width * height * 4];
        var header = new Header { Size = sizeof(Header), Width = width, Height = -height, Planes = 1, BitCount = 32 };
        fixed (byte* p = pixels)
            GetDIBits(dc, bitmap, 0, (uint)height, p, &header, 0);
        DeleteObject(bitmap);
        DeleteDC(dc);
        ReleaseDC(0, screen);
        return pixels;
    }

    private static byte[] Png(byte[] bgra, int width, int height)
    {
        var raw = new byte[height * (width * 3 + 1)];
        for (var row = 0; row < height; row++)
        {
            var o = row * (width * 3 + 1);
            for (var col = 0; col < width; col++)
            {
                var i = (row * width + col) * 4;
                (raw[o + 1 + col * 3], raw[o + 2 + col * 3], raw[o + 3 + col * 3]) = (bgra[i + 2], bgra[i + 1], bgra[i]);
            }
        }

        using var packed = new MemoryStream();
        using (var z = new ZLibStream(packed, CompressionLevel.Fastest, true))
            z.Write(raw);
        using var png = new MemoryStream();
        png.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var head = new byte[13];
        BigEndian(head, 0, width);
        BigEndian(head, 4, height);
        (head[8], head[9]) = (8, 2);
        Chunk(png, "IHDR", head);
        Chunk(png, "IDAT", packed.ToArray());
        Chunk(png, "IEND", []);
        return png.ToArray();
    }

    private static void BigEndian(byte[] to, int at, int value)
    {
        (to[at], to[at + 1], to[at + 2], to[at + 3]) = ((byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value);
    }

    private static void Chunk(Stream png, string type, byte[] data)
    {
        var head = new byte[8];
        BigEndian(head, 0, data.Length);
        for (var i = 0; i < 4; i++)
            head[4 + i] = (byte)type[i];
        png.Write(head);
        png.Write(data);
        var crc = 0xFFFFFFFFu;
        foreach (var b in head.AsSpan(4).ToArray().Concat(data))
        {
            crc ^= b;
            for (var k = 0; k < 8; k++)
                crc = (crc & 1) != 0 ? 0xEDB88320u ^ (crc >> 1) : crc >> 1;
        }

        var tail = new byte[4];
        BigEndian(tail, 0, (int)~crc);
        png.Write(tail);
    }
}
