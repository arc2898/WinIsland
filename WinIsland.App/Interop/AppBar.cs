using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using WinIsland.Core;
using WinIsland.Core.Models;

namespace WinIsland.App.Interop;

/// <summary>
/// The shell's "application desktop toolbar" protocol (SHAppBarMessage) for one window along the top edge of a monitor.
/// A window that registers this way gets a strip of the screen of its own: maximized windows stop below it and the
/// work area shrinks. The order the documentation asks for is: register (once), query the position with the whole
/// monitor as the proposal, put the thickness back on whatever the shell returned, set the position, then move the window
/// there. UI thread only.
/// </summary>
internal sealed class AppBar
{
    private const uint ABM_NEW = 0, ABM_REMOVE = 1, ABM_QUERYPOS = 2, ABM_SETPOS = 3, ABM_ACTIVATE = 6, ABM_WINDOWPOSCHANGED = 9;
    private const uint ABE_TOP = 1;

    // What the shell says in wParam of the callback message.
    public const int NotifyStateChange = 0, NotifyPosChanged = 1, NotifyFullscreenApp = 2, NotifyWindowArrange = 3;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct APPBARDATA
    {
        public int cbSize;
        public IntPtr hWnd;
        public uint uCallbackMessage;
        public uint uEdge;
        public RECT rc;
        public IntPtr lParam;
    }

    [DllImport("shell32.dll")]
    private static extern UIntPtr SHAppBarMessage(uint message, ref APPBARDATA data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessageW(string name);

    private readonly IntPtr _hwnd;
    private readonly ILogger _log;
    private bool _registered;

    public AppBar(IntPtr hwnd, ILogger log)
    {
        _hwnd = hwnd;
        _log = log;
        CallbackMessage = RegisterWindowMessageW("WinIsland.AppBar");
    }

    /// <summary>The window message the shell sends this window to tell it about changes (see the Notify constants).</summary>
    public uint CallbackMessage { get; }

    public bool IsRegistered => _registered;

    private APPBARDATA NewData() => new()
    {
        cbSize = Marshal.SizeOf<APPBARDATA>(),
        hWnd = _hwnd,
        uCallbackMessage = CallbackMessage,
        uEdge = ABE_TOP,
    };

    /// <summary>
    /// Claims a strip along the top of the monitor, <paramref name="heightPx"/> thick, registering the window first when
    /// that has not happened yet. Returns the rectangle the shell approved (the window belongs exactly there), or null
    /// when the shell would not take the window as an app bar.
    /// </summary>
    public ScreenRect? ReserveTop(ScreenRect monitorBounds, int heightPx)
    {
        if (!_registered)
        {
            var add = NewData();
            if (SHAppBarMessage(ABM_NEW, ref add) == UIntPtr.Zero)
            {
                _log.LogWarning("Windows did not accept the top bar as an app bar; it is shown without reserving space");
                return null;
            }
            _registered = true;
        }

        var query = NewData();
        query.rc = ToNative(monitorBounds);
        SHAppBarMessage(ABM_QUERYPOS, ref query);

        // The shell only subtracts what other app bars already use ("no effort to preserve the initial size"),
        // so the thickness is put back on the top edge it returned.
        var proposed = TopBarGeometry.ApproveTop(FromNative(query.rc), heightPx);
        if (proposed.Top > monitorBounds.Top)
        {
            _log.LogWarning(
                "Something else already reserves {Pixels} px at the top of this monitor; the bar sits below it (bar at {Rect})",
                proposed.Top - monitorBounds.Top, proposed);
        }

        var set = NewData();
        set.rc = ToNative(proposed);
        SHAppBarMessage(ABM_SETPOS, ref set);
        return TopBarGeometry.ApproveTop(FromNative(set.rc), heightPx);
    }

    /// <summary>Gives the strip back (the work area grows again). Safe to call when nothing is reserved.</summary>
    public void Remove()
    {
        if (!_registered) return;
        _registered = false;
        var data = NewData();
        SHAppBarMessage(ABM_REMOVE, ref data);
    }

    /// <summary>The shell lost its list of app bars (Explorer restarted): the next reservation registers again.</summary>
    public void Forget() => _registered = false;

    /// <summary>The window moved or changed size; the shell wants to know (WM_WINDOWPOSCHANGED).</summary>
    public void WindowPosChanged()
    {
        if (!_registered) return;
        var data = NewData();
        SHAppBarMessage(ABM_WINDOWPOSCHANGED, ref data);
    }

    /// <summary>The window was activated (WM_ACTIVATE).</summary>
    public void Activate()
    {
        if (!_registered) return;
        var data = NewData();
        SHAppBarMessage(ABM_ACTIVATE, ref data);
    }

    private static RECT ToNative(ScreenRect r) => new() { Left = r.Left, Top = r.Top, Right = r.Right, Bottom = r.Bottom };
    private static ScreenRect FromNative(RECT r) => new(r.Left, r.Top, r.Right, r.Bottom);
}
