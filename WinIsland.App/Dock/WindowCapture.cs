using System.Runtime.InteropServices;

namespace WinIsland.App.Dock;

/// <summary>A picture of a window: top-down 32-bit pixels (B, G, R, unused).</summary>
internal sealed record CapturedImage(byte[] Pixels, int Width, int Height);

/// <summary>Takes one picture of a window for the magic lamp. Nothing is kept: the animation owns the result.</summary>
internal static class WindowCapture
{
    private const int MaxPixels = 1280 * 800;     // bigger windows are shrunk: the lamp is on screen for under half a second

    public static CapturedImage? Grab(IntPtr hwnd)
    {
        if (!Win32.GetWindowRect(hwnd, out var r) || r.Width < 8 || r.Height < 8 || r.Width > 16000 || r.Height > 16000) return null;
        IntPtr screen = Win32.GetDC(IntPtr.Zero);
        IntPtr fullDc = IntPtr.Zero, smallDc = IntPtr.Zero, fullBmp = IntPtr.Zero, smallBmp = IntPtr.Zero;
        try
        {
            fullDc = Win32.CreateCompatibleDC(screen);
            fullBmp = CreateDib(screen, r.Width, r.Height, out _);
            if (fullDc == IntPtr.Zero || fullBmp == IntPtr.Zero) return null;
            var oldFull = Win32.SelectObject(fullDc, fullBmp);
            bool ok = Win32.PrintWindow(hwnd, fullDc, Win32.PW_RENDERFULLCONTENT);

            double k = Math.Min(1.0, Math.Sqrt((double)MaxPixels / ((double)r.Width * r.Height)));
            int w = Math.Max(8, (int)(r.Width * k)), h = Math.Max(8, (int)(r.Height * k));
            smallDc = Win32.CreateCompatibleDC(screen);
            smallBmp = CreateDib(screen, w, h, out var bits);
            if (smallDc == IntPtr.Zero || smallBmp == IntPtr.Zero || bits == IntPtr.Zero) return null;
            var oldSmall = Win32.SelectObject(smallDc, smallBmp);
            Win32.SetStretchBltMode(smallDc, Win32.HALFTONE);
            Win32.StretchBlt(smallDc, 0, 0, w, h, fullDc, 0, 0, r.Width, r.Height, Win32.SRCCOPY);

            var pixels = new byte[w * h * 4];
            Marshal.Copy(bits, pixels, 0, pixels.Length);
            Win32.SelectObject(smallDc, oldSmall);
            Win32.SelectObject(fullDc, oldFull);
            if (!ok || LooksEmpty(pixels)) return null;
            return new CapturedImage(pixels, w, h);
        }
        finally
        {
            if (smallBmp != IntPtr.Zero) Win32.DeleteObject(smallBmp);
            if (fullBmp != IntPtr.Zero) Win32.DeleteObject(fullBmp);
            if (smallDc != IntPtr.Zero) Win32.DeleteDC(smallDc);
            if (fullDc != IntPtr.Zero) Win32.DeleteDC(fullDc);
            Win32.ReleaseDC(IntPtr.Zero, screen);
        }
    }

    private static IntPtr CreateDib(IntPtr hdc, int w, int h, out IntPtr bits)
    {
        var info = new Win32.BITMAPINFO
        {
            bmiHeader = new Win32.BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<Win32.BITMAPINFOHEADER>(), biWidth = w, biHeight = -h,   // negative: top-down
                biPlanes = 1, biBitCount = 32, biCompression = 0,
            },
        };
        return Win32.CreateDIBSection(hdc, ref info, 0, out bits, IntPtr.Zero, 0);
    }

    /// <summary>All black (or all one value) means the window would not paint into our bitmap.</summary>
    private static bool LooksEmpty(byte[] px)
    {
        if (px.Length < 64) return true;
        int step = Math.Max(4, (px.Length / 4 / 200) * 4);
        byte b0 = px[0], g0 = px[1], r0 = px[2];
        for (int i = step; i + 2 < px.Length; i += step)
            if (px[i] != b0 || px[i + 1] != g0 || px[i + 2] != r0) return false;
        return true;
    }
}
