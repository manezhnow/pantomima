using Pantomima.Ports;
using Pantomima.Platform.Windows.Native;

namespace Pantomima.Platform.Windows;

/// PrintWindow(PW_RENDERFULLCONTENT) of a top-level window: works when other windows cover it and
/// does not bring it forward.
internal static unsafe class WindowCapture
{
    public static Png Capture(IntPtr hwnd)
    {
        if (User32.IsIconic(hwnd)) throw new PlatformException(PlatformFailure.NotActionable, "the window is minimized");
        if (!User32.GetWindowRect(hwnd, out var r)) throw new PlatformException(PlatformFailure.Gone, "the window is gone");
        int w = r.Right - r.Left, h = r.Bottom - r.Top;
        if (w <= 0 || h <= 0) throw new PlatformException(PlatformFailure.Other, "the window has no size");

        var screen = User32.GetDC(IntPtr.Zero);
        var memory = Gdi32.CreateCompatibleDC(screen);
        var bitmap = Gdi32.CreateCompatibleBitmap(screen, w, h);
        var previous = Gdi32.SelectObject(memory, bitmap);
        try
        {
            if (!User32.PrintWindow(hwnd, memory, User32.PW_RENDERFULLCONTENT))
                throw new PlatformException(PlatformFailure.Other, "PrintWindow failed");
            Gdi32.SelectObject(memory, previous); // GetDIBits needs the bitmap unselected
            var bgra = new byte[w * h * 4];
            var info = new Gdi32.BITMAPINFOHEADER
            {
                biSize = (uint)sizeof(Gdi32.BITMAPINFOHEADER),
                biWidth = w,
                biHeight = -h, // negative: top-down rows
                biPlanes = 1,
                biBitCount = 32,
                biCompression = Gdi32.BI_RGB,
            };
            int rows;
            fixed (byte* p = bgra) rows = Gdi32.GetDIBits(memory, bitmap, 0, (uint)h, p, &info, Gdi32.DIB_RGB_COLORS);
            if (rows != h) throw new PlatformException(PlatformFailure.Other, $"GetDIBits copied {rows} of {h} rows");
            for (var i = 0; i < bgra.Length; i += 4)
            {
                (bgra[i], bgra[i + 2]) = (bgra[i + 2], bgra[i]); // BGRA to RGBA
                bgra[i + 3] = 255;
            }
            return new Png(PngEncoder.EncodeRgba(bgra, w, h), w, h);
        }
        finally
        {
            Gdi32.SelectObject(memory, previous);
            Gdi32.DeleteObject(bitmap);
            Gdi32.DeleteDC(memory);
            _ = User32.ReleaseDC(IntPtr.Zero, screen);
        }
    }
}
