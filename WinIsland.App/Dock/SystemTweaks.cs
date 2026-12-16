using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;

namespace WinIsland.App.Dock;

/// <summary>
/// The two things WinIsland changes about Windows itself: the real taskbar (hidden while the dock runs) and Windows'
/// own minimise animation (off while the magic lamp plays instead). Both remember the original in
/// <see cref="RestoreStore"/> and are undone on exit, by the next start after a crash, and by <c>--restore-all</c>.
/// </summary>
internal sealed class SystemTweaks
{
    private const string TaskbarKey = "TaskbarWasAutoHide", AnimKey = "MinAnimate";
    private readonly ILogger _log;
    private static int s_animUsers;                     // the companion and the own dock never run together, but may swap
    private bool _taskbarHidden, _animOff;

    public SystemTweaks(ILogger log) => _log = log;

    // ---- the real taskbar -------------------------------------------------------------------

    /// <summary>
    /// Switches on Windows' own "Automatically hide the taskbar" (the original state is remembered). The taskbar's window is
    /// never hidden or moved: hiding it breaks the flyouts that hang off it (Wi-Fi, volume, notifications, Start), which is
    /// how an older build left it. With auto-hide the taskbar comes back when the pointer touches the screen's edge, and
    /// everything keeps working.
    /// </summary>
    public void HideTaskbar()
    {
        if (_taskbarHidden) return;
        try
        {
            var tray = Win32.FindWindow("Shell_TrayWnd", null);
            if (tray == IntPtr.Zero) { _log.LogWarning("The Windows taskbar was not found; nothing to auto-hide"); return; }

            var data = AppBarData(tray);
            int state = (int)(ulong)Win32.SHAppBarMessage(Win32.ABM_GETSTATE, ref data);
            bool wasAuto = (state & Win32.ABS_AUTOHIDE) != 0;
            RestoreStore.SetIfAbsent(TaskbarKey, wasAuto ? 1 : 0);
            if (!wasAuto) SetTaskbarState(tray, state | Win32.ABS_AUTOHIDE);
            _taskbarHidden = true;
            _log.LogInformation("Windows taskbar set to auto-hide (it was {Was})", wasAuto ? "already on" : "off");
        }
        catch (Exception ex) { _log.LogWarning(ex, "Could not set the Windows taskbar to auto-hide"); }
    }

    public void ShowTaskbar()
    {
        if (!_taskbarHidden) return;
        RestoreTaskbar(_log);
        _taskbarHidden = false;
    }

    /// <summary>
    /// Makes sure the Windows taskbar is on screen: shows its windows (an older build hid them) and puts its auto-hide setting back
    /// as the store says. For the tray menu's and the settings' "Repair the Windows taskbar".
    /// </summary>
    public static void RepairTaskbar(ILogger? log)
    {
        try { ShowTrays(visible: true); } catch (Exception ex) { log?.LogWarning(ex, "Could not show the taskbar windows"); }
        RestoreTaskbar(log);
    }

    /// <summary>Puts the taskbar back the way the store says it was. Static: <c>--restore-all</c> runs without the app.</summary>
    public static void RestoreTaskbar(ILogger? log)
    {
        try
        {
            // Only when WinIsland changed the taskbar (an older build did): never touch a taskbar it did not hide.
            if (RestoreStore.Get(TaskbarKey) is not int wasAuto) return;
            ShowTrays(visible: true);
            var tray = Win32.FindWindow("Shell_TrayWnd", null);
            if (tray != IntPtr.Zero && wasAuto == 0)
            {
                var data = AppBarData(tray);
                int state = (int)(ulong)Win32.SHAppBarMessage(Win32.ABM_GETSTATE, ref data);
                SetTaskbarState(tray, state & ~Win32.ABS_AUTOHIDE);
            }
            RestoreStore.Remove(TaskbarKey);
            log?.LogInformation("Windows taskbar restored");
        }
        catch (Exception ex) { log?.LogWarning(ex, "Could not restore the Windows taskbar"); }
    }

    private static Win32.APPBARDATA AppBarData(IntPtr hwnd) =>
        new() { cbSize = Marshal.SizeOf<Win32.APPBARDATA>(), hWnd = hwnd };

    private static void SetTaskbarState(IntPtr tray, int flags)
    {
        var data = AppBarData(tray);
        data.lParam = (IntPtr)flags;
        Win32.SHAppBarMessage(Win32.ABM_SETSTATE, ref data);
    }

    private static void ShowTrays(bool visible)
    {
        Win32.EnumWindows((h, _) =>
        {
            string cls = Win32.GetClass(h);
            if (cls is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd")
            {
                if (visible) Win32.ShowWindow(h, Win32.SW_SHOWNA);
                else if (Win32.IsWindowVisible(h)) Win32.ShowWindow(h, Win32.SW_HIDE);
            }
            return true;
        }, IntPtr.Zero);
    }

    // ---- Windows' own minimise animation ----------------------------------------------------

    public void DisableMinimizeAnimation()
    {
        if (_animOff) return;
        try
        {
            var info = new Win32.ANIMATIONINFO { cbSize = (uint)Marshal.SizeOf<Win32.ANIMATIONINFO>() };
            if (!Win32.SystemParametersInfo(Win32.SPI_GETANIMATION, info.cbSize, ref info, 0)) return;
            RestoreStore.SetIfAbsent(AnimKey, info.iMinAnimate);
            info.iMinAnimate = 0;
            // No SPIF_UPDATEINIFILE: the change lasts for this session only, so even a crash cannot leave it behind.
            Win32.SystemParametersInfo(Win32.SPI_SETANIMATION, info.cbSize, ref info, 0);
            _animOff = true;
            Interlocked.Increment(ref s_animUsers);
        }
        catch (Exception ex) { _log.LogWarning(ex, "Could not turn Windows' minimise animation off"); }
    }

    public void RestoreMinimizeAnimation()
    {
        if (!_animOff) return;
        _animOff = false;
        if (Interlocked.Decrement(ref s_animUsers) <= 0) RestoreAnimation(_log);
    }

    public static void RestoreAnimation(ILogger? log)
    {
        try
        {
            if (RestoreStore.Get(AnimKey) is not int original) return;
            var info = new Win32.ANIMATIONINFO { cbSize = (uint)Marshal.SizeOf<Win32.ANIMATIONINFO>(), iMinAnimate = original };
            Win32.SystemParametersInfo(Win32.SPI_SETANIMATION, info.cbSize, ref info, 0);
            RestoreStore.Remove(AnimKey);
        }
        catch (Exception ex) { log?.LogWarning(ex, "Could not restore Windows' minimise animation"); }
    }
}
