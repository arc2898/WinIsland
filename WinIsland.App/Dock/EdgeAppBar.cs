using System.Runtime.InteropServices;

namespace WinIsland.App.Dock;

/// <summary>
/// The shell's "application desktop toolbar" protocol for one window along the bottom or left edge of a monitor, the same
/// sequence the top bar uses (and which is known to work on real machines): register once, query the position with the
/// whole monitor as the proposal, put the thickness back on the edge the shell returned, set the position, then place the
/// window there. Because the query subtracts what other bars (the Windows taskbar, the top bar) already use, the strip stacks
/// next to them instead of covering them. The shell also wants to hear when the window is activated or moved
/// (<see cref="Activate"/>, <see cref="WindowPosChanged"/>). UI thread only.
/// </summary>
internal sealed class EdgeAppBar
{
    private const uint ABM_ACTIVATE = 6, ABM_WINDOWPOSCHANGED = 9;

    private readonly IntPtr _hwnd;
    private readonly uint _edge;
    private bool _registered, _hasSet;
    private Win32.RECT _lastSet;

    public EdgeAppBar(IntPtr hwnd, uint edge, string callbackName)
    {
        _hwnd = hwnd;
        _edge = edge;
        CallbackMessage = Win32.RegisterWindowMessage(callbackName);
    }

    /// <summary>The window message the shell sends the window about changes (position changed, a fullscreen app, ...).</summary>
    public uint CallbackMessage { get; }

    public bool IsRegistered => _registered;

    private Win32.APPBARDATA New() => new()
    {
        cbSize = Marshal.SizeOf<Win32.APPBARDATA>(), hWnd = _hwnd, uEdge = _edge, uCallbackMessage = CallbackMessage,
    };

    /// <summary>
    /// Claims <paramref name="thickness"/> pixels along the edge of <paramref name="monitor"/>. Returns the strip the shell
    /// approved (the window belongs next to it), or null when the shell would not take the window as an app bar.
    /// </summary>
    public Win32.RECT? Reserve(Win32.RECT monitor, int thickness)
    {
        if (!_registered)
        {
            var add = New();
            if (Win32.SHAppBarMessage(Win32.ABM_NEW, ref add) == UIntPtr.Zero) return null;
            _registered = true;
        }

        var query = New();
        query.rc = monitor;
        Win32.SHAppBarMessage(Win32.ABM_QUERYPOS, ref query);

        var rc = query.rc;
        PutThicknessBack(ref rc, thickness);

        // Setting the same strip again makes the shell tell every other bar, which then answers in kind: do it only when it changed.
        if (_hasSet && rc.Left == _lastSet.Left && rc.Top == _lastSet.Top && rc.Right == _lastSet.Right && rc.Bottom == _lastSet.Bottom)
            return rc;

        var set = New();
        set.rc = rc;
        Win32.SHAppBarMessage(Win32.ABM_SETPOS, ref set);

        rc = set.rc;
        PutThicknessBack(ref rc, thickness);
        _lastSet = rc;
        _hasSet = true;
        return rc;
    }

    /// <summary>The shell only subtracts what other bars use and does not keep the proposed size: the thickness goes back on the edge.</summary>
    private void PutThicknessBack(ref Win32.RECT rc, int thickness)
    {
        if (_edge == Win32.ABE_BOTTOM) rc.Top = rc.Bottom - thickness;
        else rc.Right = rc.Left + thickness;
    }

    public void Remove()
    {
        if (!_registered) return;
        _registered = false;
        _hasSet = false;
        var d = New();
        Win32.SHAppBarMessage(Win32.ABM_REMOVE, ref d);
    }

    /// <summary>The shell lost its list of bars (Explorer restarted): the next reservation registers again.</summary>
    public void Forget() { _registered = false; _hasSet = false; }

    public void WindowPosChanged()
    {
        if (!_registered) return;
        var d = New();
        Win32.SHAppBarMessage(ABM_WINDOWPOSCHANGED, ref d);
    }

    public void Activate()
    {
        if (!_registered) return;
        var d = New();
        Win32.SHAppBarMessage(ABM_ACTIVATE, ref d);
    }
}
