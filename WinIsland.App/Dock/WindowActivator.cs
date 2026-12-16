namespace WinIsland.App.Dock;

/// <summary>Brings another program's window to the front, restoring it first when it is minimised.</summary>
internal static class WindowActivator
{
    public static void Activate(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !Win32.IsWindow(hwnd)) return;
        if (Win32.IsIconic(hwnd)) Win32.ShowWindow(hwnd, Win32.SW_RESTORE);

        if (Win32.SetForegroundWindow(hwnd) && Win32.GetForegroundWindow() == hwnd) return;

        // Windows refused (it protects the foreground window): borrow the foreground thread's right to change it.
        var fg = Win32.GetForegroundWindow();
        uint fgThread = fg == IntPtr.Zero ? 0 : Win32.GetWindowThreadProcessId(fg, out _);
        uint me = Win32.GetCurrentThreadId();
        if (fgThread != 0 && fgThread != me && Win32.AttachThreadInput(me, fgThread, true))
        {
            try { Win32.BringWindowToTop(hwnd); Win32.SetForegroundWindow(hwnd); }
            finally { Win32.AttachThreadInput(me, fgThread, false); }
        }
        else Win32.SwitchToThisWindow(hwnd, true);
    }
}
