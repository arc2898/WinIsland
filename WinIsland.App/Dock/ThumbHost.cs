using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace WinIsland.App.Dock;

/// <summary>
/// A small native window (no WPF content, so it is light) that shows DWM thumbnails of other windows. It is not
/// layered, because DWM does not draw thumbnails into layered windows. Used for the live tiles of minimised windows
/// and for the Stage Manager strip. It never takes the focus.
/// </summary>
internal sealed class ThumbHost : IDisposable
{
    private const int WM_ERASEBKGND = 0x14, WM_MOUSEACTIVATE = 0x21, WM_MOUSEMOVE = 0x200, WM_LBUTTONUP = 0x202,
        WM_RBUTTONUP = 0x205, WM_MOUSELEAVE = 0x2A3;

    [StructLayout(LayoutKind.Sequential)]
    private struct TRACKMOUSEEVENT { public int cbSize; public uint dwFlags; public IntPtr hwndTrack; public uint dwHoverTime; }

    [DllImport("user32.dll")] private static extern bool TrackMouseEvent(ref TRACKMOUSEEVENT e);
    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hwnd, out Win32.RECT rect);

    private readonly HwndSource _source;
    private readonly IntPtr _brush;
    private bool _tracking, _visible;
    private (int X, int Y, int W, int H, int R) _placed;

    public ThumbHost(string className, byte r, byte g, byte b)
    {
        _brush = Win32.CreateSolidBrush(Win32.ColorRef(r, g, b));
        var p = new HwndSourceParameters(className)
        {
            WindowStyle = Win32.WS_POPUP,
            ExtendedWindowStyle = Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_NOACTIVATE | Win32.WS_EX_TOPMOST,
            PositionX = -20000, PositionY = -20000, Width = 8, Height = 8,
            UsesPerPixelOpacity = false,
        };
        _source = new HwndSource(p);
        _source.AddHook(WndProc);
        Thumbs = new ThumbnailSet(_source.Handle);
    }

    public ThumbnailSet Thumbs { get; }
    public IntPtr Handle => _source.Handle;

    /// <summary>Client x, y in pixels and the button (1 left, 2 right).</summary>
    public event Action<int, int, int>? Clicked;
    public event Action<int, int>? Moved;
    public event Action? Left;

    public (int Width, int Height) ClientSize
    {
        get { GetClientRect(Handle, out var r); return (r.Width, r.Height); }
    }

    /// <summary>Shows the window at the given screen rectangle with rounded corners, above the other topmost windows.</summary>
    public void Place(int x, int y, int w, int h, int radiusPx)
    {
        if (_visible && _placed == (x, y, w, h, radiusPx)) return;
        _placed = (x, y, w, h, radiusPx);
        Win32.SetWindowPos(Handle, Win32.HWND_TOPMOST, x, y, w, h, Win32.SWP_NOACTIVATE | Win32.SWP_SHOWWINDOW);
        Win32.SetWindowRgn(Handle, Win32.CreateRoundRectRgn(0, 0, w + 1, h + 1, radiusPx * 2, radiusPx * 2), true);
        _visible = true;
    }

    public void Hide()
    {
        if (!_visible) return;
        _visible = false;
        Win32.ShowWindow(Handle, Win32.SW_HIDE);
        Thumbs.Retain(new HashSet<IntPtr>());          // nothing is drawn (and nothing is composed) while hidden
    }

    public void Raise() => Win32.SetWindowPos(Handle, Win32.HWND_TOPMOST, 0, 0, 0, 0,
        Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE);

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        switch (msg)
        {
            case WM_ERASEBKGND:
                GetClientRect(hwnd, out var rc);
                Win32.FillRect(wParam, ref rc, _brush);
                handled = true;
                return (IntPtr)1;
            case WM_MOUSEACTIVATE:
                handled = true;
                return (IntPtr)3;                          // MA_NOACTIVATE
            case WM_MOUSEMOVE:
                if (!_tracking)
                {
                    var t = new TRACKMOUSEEVENT { cbSize = Marshal.SizeOf<TRACKMOUSEEVENT>(), dwFlags = 2, hwndTrack = hwnd };   // TME_LEAVE
                    _tracking = TrackMouseEvent(ref t);
                }
                Moved?.Invoke(X(lParam), Y(lParam));
                break;
            case WM_MOUSELEAVE:
                _tracking = false;
                Left?.Invoke();
                break;
            case WM_LBUTTONUP:
                Clicked?.Invoke(X(lParam), Y(lParam), 1);
                handled = true;
                break;
            case WM_RBUTTONUP:
                Clicked?.Invoke(X(lParam), Y(lParam), 2);
                handled = true;
                break;
        }
        return IntPtr.Zero;
    }

    private static int X(IntPtr l) => (short)(l.ToInt64() & 0xFFFF);
    private static int Y(IntPtr l) => (short)((l.ToInt64() >> 16) & 0xFFFF);

    public void Dispose()
    {
        Thumbs.Dispose();
        _source.RemoveHook(WndProc);
        _source.Dispose();
        Win32.DeleteObject(_brush);
    }
}
