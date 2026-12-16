namespace WinIsland.App.Dock;

/// <summary>Decides which top-level windows count as "an app's window" for the dock and Stage Manager.</summary>
internal static class WindowFilter
{
    private static readonly HashSet<string> ShellClasses = new(StringComparer.Ordinal)
    {
        "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "Windows.UI.Core.CoreWindow",
        "XamlExplorerHostIslandWindow", "TopLevelWindowForOverflowXamlIsland", "NotifyIconOverflowWindow",
        "ForegroundStaging", "MultitaskingViewFrame", "TaskListThumbnailWnd",
    };

    /// <summary>UWP frames can neither be moved reliably nor kept alive off-screen: they are tracked but never parked.</summary>
    public const string UwpFrameClass = "ApplicationFrameWindow";

    public static readonly uint OwnProcessId = (uint)Environment.ProcessId;

    public static bool IsAppWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !Win32.IsWindow(hwnd) || !Win32.IsWindowVisible(hwnd)) return false;
        if (Win32.GetWindow(hwnd, Win32.GW_OWNER) != IntPtr.Zero) return false;
        int ex = Win32.GetWindowLong(hwnd, Win32.GWL_EXSTYLE);
        if ((ex & Win32.WS_EX_TOOLWINDOW) != 0 && (ex & Win32.WS_EX_APPWINDOW) == 0) return false;
        if (Win32.GetWindowTextLength(hwnd) <= 0) return false;
        if (Win32.IsCloaked(hwnd)) return false;
        if (ShellClasses.Contains(Win32.GetClass(hwnd))) return false;
        Win32.GetWindowThreadProcessId(hwnd, out uint pid);
        return pid != OwnProcessId;
    }

    /// <summary>A window WinIsland may move out of sight: an ordinary window of a process it is allowed to touch.</summary>
    public static bool CanPark(IntPtr hwnd)
    {
        if (!IsAppWindow(hwnd)) return false;
        if (Win32.GetClass(hwnd) == UwpFrameClass) return false;
        // A window without a title-bar frame is usually a fullscreen game or video (or a custom-drawn shell). Games rely on being
        // truly minimised when you switch away from them, so they are never parked.
        int style = Win32.GetWindowLong(hwnd, Win32.GWL_STYLE);
        return (style & 0x00C00000) != 0;                           // WS_CAPTION
    }

    public static bool IsFullscreen(IntPtr hwnd)
    {
        if (!Win32.GetWindowRect(hwnd, out var r)) return false;
        int style = Win32.GetWindowLong(hwnd, Win32.GWL_STYLE);
        bool caption = (style & 0x00C00000) != 0;                 // WS_CAPTION
        return !caption && r.Left <= 0 && r.Top <= 0 &&
               r.Width >= Win32.GetSystemMetrics(0) && r.Height >= Win32.GetSystemMetrics(1);
    }
}
