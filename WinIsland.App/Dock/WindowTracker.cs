using Microsoft.Extensions.Logging;
using WinIsland.Core.Interfaces;

namespace WinIsland.App.Dock;

/// <summary>One app window. Equality ignores the title: browsers rename their windows constantly and that is no change of the list.</summary>
internal sealed record TrackedWindow(IntPtr Hwnd, string ExePath, string Title, bool Minimized)
{
    public bool Equals(TrackedWindow? other) =>
        other is not null && Hwnd == other.Hwnd && Minimized == other.Minimized &&
        string.Equals(ExePath, other.ExePath, StringComparison.OrdinalIgnoreCase);

    public override int GetHashCode() => HashCode.Combine(Hwnd, Minimized);
}

/// <summary>
/// Knows which app windows exist. It does not poll: Windows tells it (WinEvent hooks) when the foreground window
/// changes, a window is minimised, or a top-level window appears or goes; the list is then rebuilt once, a moment
/// later, however many events arrived. With nothing happening it costs nothing. UI thread only (the hooks are
/// installed on it and call back on it).
/// </summary>
internal sealed class WindowTracker : IDisposable
{
    private static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(180);

    private readonly ILogger _log;
    private readonly IUiDispatcher _ui;
    private readonly Win32.WinEventProc _proc;           // kept in a field: the GC must not collect the delegate
    private readonly List<IntPtr> _hooks = new();
    private readonly Dictionary<uint, string?> _exeByPid = new();
    private readonly HashSet<IntPtr> _known = new();
    private Timer? _debounce;
    private int _pending;
    private IReadOnlyList<TrackedWindow> _snapshot = Array.Empty<TrackedWindow>();
    private bool _disposed;

    public WindowTracker(ILogger log, IUiDispatcher ui)
    {
        _log = log; _ui = ui;
        _proc = OnWinEvent;
    }

    /// <summary>Top-most window first (the order EnumWindows gives), which is also "most recently used" first.</summary>
    public IReadOnlyList<TrackedWindow> Windows => _snapshot;

    public event Action? Changed;
    public event Action<IntPtr>? ForegroundChanged;
    public event Action<IntPtr>? MinimizeStarted;
    public event Action<IntPtr>? WindowGone;
    public event Action<string>? AppClosed;

    public void Start()
    {
        if (_hooks.Count > 0) return;
        Hook(Win32.EVENT_SYSTEM_FOREGROUND, Win32.EVENT_SYSTEM_FOREGROUND);
        Hook(Win32.EVENT_SYSTEM_MINIMIZESTART, Win32.EVENT_SYSTEM_MINIMIZEEND);
        Hook(Win32.EVENT_OBJECT_DESTROY, Win32.EVENT_OBJECT_HIDE);
        if (_hooks.Count == 0) _log.LogWarning("Windows refused the window-event hooks; the dock will not follow your windows");
        Refresh();
    }

    private void Hook(uint min, uint max)
    {
        var h = Win32.SetWinEventHook(min, max, IntPtr.Zero, _proc, 0, 0, Win32.WINEVENT_OUTOFCONTEXT | Win32.WINEVENT_SKIPOWNPROCESS);
        if (h != IntPtr.Zero) _hooks.Add(h);
    }

    private void OnWinEvent(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (_disposed || hwnd == IntPtr.Zero) return;
        try
        {
            switch (ev)
            {
                case Win32.EVENT_SYSTEM_FOREGROUND:
                {
                    var root = Win32.GetAncestor(hwnd, Win32.GA_ROOTOWNER);
                    if (root == IntPtr.Zero) root = hwnd;
                    if (WindowFilter.IsAppWindow(root)) ForegroundChanged?.Invoke(root);
                    Schedule();
                    break;
                }
                case Win32.EVENT_SYSTEM_MINIMIZESTART:
                    if (idObject == Win32.OBJID_WINDOW && WindowFilter.IsAppWindow(hwnd)) MinimizeStarted?.Invoke(hwnd);
                    Schedule();
                    break;
                case Win32.EVENT_SYSTEM_MINIMIZEEND:
                    Schedule();
                    break;
                default:    // object destroy / show / hide
                    if (idObject != Win32.OBJID_WINDOW || idChild != 0) return;
                    if (ev == Win32.EVENT_OBJECT_DESTROY ? _known.Contains(hwnd) : Win32.GetAncestor(hwnd, Win32.GA_ROOT) == hwnd)
                        Schedule();
                    break;
            }
        }
        catch (Exception ex) { _log.LogDebug(ex, "Window event {Event} was not handled", ev); }
    }

    private void Schedule()
    {
        if (Interlocked.Exchange(ref _pending, 1) == 1) return;      // a rebuild is already on its way
        _debounce ??= new Timer(_ => _ui.Post(() => { Interlocked.Exchange(ref _pending, 0); Refresh(); }));
        _debounce.Change(Settle, Timeout.InfiniteTimeSpan);
    }

    /// <summary>Rebuilds the list now.</summary>
    public void Refresh()
    {
        if (_disposed) return;
        var found = new List<TrackedWindow>();
        Win32.EnumWindows((h, _) =>
        {
            if (!WindowFilter.IsAppWindow(h)) return true;
            Win32.GetWindowThreadProcessId(h, out uint pid);
            if (!_exeByPid.TryGetValue(pid, out var exe)) _exeByPid[pid] = exe = Win32.GetExePath(h);
            if (exe is null) return true;
            found.Add(new TrackedWindow(h, exe, Win32.GetTitle(h), Win32.IsIconic(h)));
            return true;
        }, IntPtr.Zero);

        if (_exeByPid.Count > 400) _exeByPid.Clear();

        var before = _snapshot;
        bool same = before.Count == found.Count;
        for (int i = 0; same && i < found.Count; i++) same = before[i] == found[i];
        if (same) return;

        var nowSet = new HashSet<IntPtr>(found.Select(f => f.Hwnd));
        var gone = before.Where(b => !nowSet.Contains(b.Hwnd)).ToList();
        _snapshot = found;
        _known.Clear();
        foreach (var f in found) _known.Add(f.Hwnd);

        foreach (var g in gone)
        {
            WindowGone?.Invoke(g.Hwnd);
            if (!found.Any(f => string.Equals(f.ExePath, g.ExePath, StringComparison.OrdinalIgnoreCase)))
                AppClosed?.Invoke(g.ExePath);
        }
        Changed?.Invoke();
    }

    public void Dispose()
    {
        _disposed = true;
        foreach (var h in _hooks) Win32.UnhookWinEvent(h);
        _hooks.Clear();
        _debounce?.Dispose();
    }
}
