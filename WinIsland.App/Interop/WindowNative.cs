using System.Runtime.InteropServices;
using WinIsland.Core.Models;

namespace WinIsland.App.Interop;

internal static class WindowNative
{
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TOOLWINDOW = 0x00000080;   // no Alt-Tab entry
    private const int WS_EX_NOACTIVATE = 0x08000000;   // never takes focus
    private const uint SWP_NOSIZE = 0x0001, SWP_NOMOVE = 0x0002, SWP_NOZORDER = 0x0004, SWP_NOACTIVATE = 0x0010;
    private static readonly IntPtr HWND_TOPMOST = new(-1), HWND_BOTTOM = new(1);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(IntPtr h, int i);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")] private static extern int SetWindowLong(IntPtr h, int i, int v);
    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }

    /// <summary>One line for the log: what Windows itself reports for the window (not what WPF believes).</summary>
    public static string Describe(IntPtr hwnd)
    {
        bool visible = IsWindowVisible(hwnd);
        int exStyle = GetWindowLong(hwnd, GWL_EXSTYLE);
        return GetWindowRect(hwnd, out var r)
            ? $"native visible={visible} rect=({r.Left},{r.Top})-({r.Right},{r.Bottom}) exstyle=0x{exStyle:X8}"
            : $"native visible={visible} rect=unknown exstyle=0x{exStyle:X8}";
    }

    public static void MakeToolWindowNoActivate(IntPtr hwnd) =>
        SetWindowLong(hwnd, GWL_EXSTYLE, GetWindowLong(hwnd, GWL_EXSTYLE) | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE);

    /// <summary>A window that stays out of the taskbar and Alt+Tab but can still be activated (a panel with a text box).</summary>
    public static void MakeToolWindow(IntPtr hwnd) =>
        SetWindowLong(hwnd, GWL_EXSTYLE, GetWindowLong(hwnd, GWL_EXSTYLE) | WS_EX_TOOLWINDOW);

    /// <summary>Lets the island take keyboard focus while the user types (and stops it again afterwards).</summary>
    public static void SetNoActivate(IntPtr hwnd, bool noActivate)
    {
        int style = GetWindowLong(hwnd, GWL_EXSTYLE);
        int updated = noActivate ? style | WS_EX_NOACTIVATE : style & ~WS_EX_NOACTIVATE;
        if (updated != style) SetWindowLong(hwnd, GWL_EXSTYLE, updated);
    }

    /// <summary>Raises the window above every other topmost window, without activating it.</summary>
    public static void BringToTopmost(IntPtr hwnd) =>
        SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);

    /// <summary>Puts the window below every other window; a topmost window loses its topmost status.</summary>
    public static void SendToBottom(IntPtr hwnd) =>
        SetWindowPos(hwnd, HWND_BOTTOM, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);

    /// <summary>
    /// Two steps on purpose: the move may cross monitors with different DPI, which makes WPF
    /// rescale the window (WM_DPICHANGED, handled synchronously). The second call then
    /// sets the exact physical size.
    /// </summary>
    public static void MoveAndSize(IntPtr hwnd, ScreenRect r)
    {
        SetWindowPos(hwnd, IntPtr.Zero, r.Left, r.Top, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
        SetWindowPos(hwnd, IntPtr.Zero, r.Left, r.Top, r.Width, r.Height, SWP_NOZORDER | SWP_NOACTIVATE);
    }
}
