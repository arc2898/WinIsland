using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using WinIsland.Core.Dock;

namespace WinIsland.App.Dock;

/// <summary>
/// Moves another program's window out of sight (a long way to the right of the last monitor) without minimising it,
/// so that it keeps drawing and DWM can show a live thumbnail of it; and puts it back exactly. Everything parked is
/// written to a journal, so that a crash or an uninstall can still return the windows. UI thread only.
/// </summary>
internal sealed class WindowParker
{
    public const string ReasonMinimized = "minimized", ReasonStage = "stage";

    private sealed record Entry(IntPtr Hwnd, Win32.WINDOWPLACEMENT Saved, int RestoreCmd, string Reason, Win32.RECT Original, uint ProcessId);

    private static readonly string JournalPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinIsland", "parked.txt");

    private readonly ILogger _log;
    private readonly Dictionary<IntPtr, Entry> _parked = new();
    private readonly HashSet<IntPtr> _refused = new();     // windows that did not let themselves be moved (elevated, ...)

    public WindowParker(ILogger log) => _log = log;

    public event Action? Changed;

    public int Count => _parked.Count;
    public IEnumerable<IntPtr> Handles => _parked.Keys.ToList();
    public bool IsParked(IntPtr h) => _parked.ContainsKey(h);
    public string? ReasonOf(IntPtr h) => _parked.TryGetValue(h, out var e) ? e.Reason : null;
    public Win32.RECT? OriginalRectOf(IntPtr h) => _parked.TryGetValue(h, out var e) ? e.Original : null;
    public bool WasRefused(IntPtr h) => _refused.Contains(h);

    /// <summary>Where "out of sight" is: right of every monitor, at the top of the virtual screen.</summary>
    private static (int X, int Y) Hideout() =>
        (Win32.GetSystemMetrics(Win32.SM_XVIRTUALSCREEN) + Win32.GetSystemMetrics(Win32.SM_CXVIRTUALSCREEN) + 200,
         Win32.GetSystemMetrics(Win32.SM_YVIRTUALSCREEN) + 40);

    public bool Park(IntPtr hwnd, string reason)
    {
        if (_parked.ContainsKey(hwnd)) return true;
        if (_refused.Contains(hwnd) || !WindowFilter.CanPark(hwnd)) return false;

        var wp = new Win32.WINDOWPLACEMENT { length = Marshal.SizeOf<Win32.WINDOWPLACEMENT>() };
        if (!Win32.GetWindowPlacement(hwnd, ref wp)) return false;

        bool iconic = Win32.IsIconic(hwnd);
        bool maximized = iconic ? (wp.flags & Win32.WPF_RESTORETOMAXIMIZED) != 0 : wp.showCmd == Win32.SW_SHOWMAXIMIZED;
        int restoreCmd = maximized ? Win32.SW_SHOWMAXIMIZED : Win32.SW_SHOWNORMAL;

        Win32.RECT original;
        if (maximized)
            original = new Win32.RECT { Left = 0, Top = 0, Right = Win32.GetSystemMetrics(0), Bottom = Win32.GetSystemMetrics(1) };
        else if (iconic) original = wp.rcNormalPosition;
        else if (!Win32.GetWindowRect(hwnd, out original)) return false;

        Win32.GetWindowThreadProcessId(hwnd, out uint pid);

        if (iconic)
        {
            Win32.ShowWindow(hwnd, Win32.SW_SHOWNOACTIVATE);
            if (Win32.IsIconic(hwnd))
            {
                _log.LogDebug("Window {Hwnd} stayed minimised after SW_SHOWNOACTIVATE; leaving it alone", hwnd);
                _refused.Add(hwnd);
                return false;
            }
        }

        var (x, y) = Hideout();
        if (!Win32.SetWindowPos(hwnd, IntPtr.Zero, x, y, 0, 0, Win32.SWP_NOSIZE | Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE))
        {
            _log.LogInformation("Window {Hwnd} ({Title}) cannot be moved by WinIsland (probably elevated); it stays as it is",
                hwnd, Win32.GetTitle(hwnd));
            _refused.Add(hwnd);
            if (iconic) Win32.ShowWindow(hwnd, Win32.SW_MINIMIZE);
            return false;
        }

        _parked[hwnd] = new Entry(hwnd, wp, restoreCmd, reason, original, pid);
        WriteJournal();
        Changed?.Invoke();
        return true;
    }

    /// <summary>Puts the window back where it was and (optionally) gives it the focus.</summary>
    public bool Restore(IntPtr hwnd, bool activate = true)
    {
        if (!_parked.Remove(hwnd, out var e)) return false;
        WriteJournal();
        if (Win32.IsWindow(hwnd))
        {
            var wp = e.Saved;
            wp.showCmd = activate ? e.RestoreCmd : (e.RestoreCmd == Win32.SW_SHOWMAXIMIZED ? Win32.SW_SHOWMAXIMIZED : Win32.SW_SHOWNOACTIVATE);
            Win32.SetWindowPlacement(hwnd, ref wp);
            if (activate) WindowActivator.Activate(hwnd);
        }
        Changed?.Invoke();
        return true;
    }

    /// <summary>The window no longer exists.</summary>
    public void Forget(IntPtr hwnd)
    {
        if (!_parked.Remove(hwnd)) return;
        WriteJournal();
        Changed?.Invoke();
    }

    /// <summary>
    /// Gives every parked window back. Windows that were minimised before they were parked go back to being
    /// minimised (that is what their owner asked for); the rest come back as they were.
    /// </summary>
    public void RestoreAll()
    {
        foreach (var e in _parked.Values.ToList())
        {
            if (!Win32.IsWindow(e.Hwnd)) continue;
            var wp = e.Saved;
            if (e.Reason == ReasonMinimized)
            {
                wp.showCmd = Win32.SW_SHOWMINIMIZED;
                wp.flags = e.RestoreCmd == Win32.SW_SHOWMAXIMIZED ? Win32.WPF_RESTORETOMAXIMIZED : 0;
            }
            else wp.showCmd = e.RestoreCmd == Win32.SW_SHOWMAXIMIZED ? Win32.SW_SHOWMAXIMIZED : Win32.SW_SHOWNOACTIVATE;
            Win32.SetWindowPlacement(e.Hwnd, ref wp);
        }
        _parked.Clear();
        DeleteJournal();
    }

    // ---- the journal ------------------------------------------------------------------------

    private void WriteJournal()
    {
        try
        {
            if (_parked.Count == 0) { DeleteJournal(); return; }
            Directory.CreateDirectory(Path.GetDirectoryName(JournalPath)!);
            File.WriteAllText(JournalPath, ParkJournal.Format(_parked.Values.Select(e => new ParkedWindow(
                e.Hwnd.ToInt64(), e.Saved.rcNormalPosition.Left, e.Saved.rcNormalPosition.Top,
                e.Saved.rcNormalPosition.Right, e.Saved.rcNormalPosition.Bottom, e.RestoreCmd, e.Reason, e.ProcessId))));
        }
        catch (Exception ex) { _log.LogDebug(ex, "Could not write the parked-windows journal"); }
    }

    private static void DeleteJournal()
    {
        try { if (File.Exists(JournalPath)) File.Delete(JournalPath); } catch { /* best effort */ }
    }

    /// <summary>
    /// Brings back windows a previous run left out of sight (it crashed or was killed). A window is only touched when
    /// it still belongs to the same process and is still sitting in the hideout, so a reused handle is never moved.
    /// Static: <c>--restore-all</c> and the start-up check run it without a parker.
    /// </summary>
    public static int RestoreFromJournal(ILogger? log)
    {
        int restored = 0;
        try
        {
            if (!File.Exists(JournalPath)) return 0;
            var items = ParkJournal.Parse(File.ReadAllText(JournalPath));
            var (hideX, _) = Hideout();
            foreach (var p in items)
            {
                var h = new IntPtr(p.Handle);
                if (!Win32.IsWindow(h)) continue;
                Win32.GetWindowThreadProcessId(h, out uint pid);
                if (p.ProcessId != 0 && pid != p.ProcessId) continue;
                if (!Win32.GetWindowRect(h, out var now) || now.Left < hideX - 400) continue;   // not in the hideout any more

                var wp = new Win32.WINDOWPLACEMENT { length = Marshal.SizeOf<Win32.WINDOWPLACEMENT>() };
                if (!Win32.GetWindowPlacement(h, ref wp)) continue;
                wp.rcNormalPosition = new Win32.RECT { Left = p.Left, Top = p.Top, Right = p.Right, Bottom = p.Bottom };
                if (p.Reason == ReasonMinimized)
                {
                    wp.showCmd = Win32.SW_SHOWMINIMIZED;
                    wp.flags = p.ShowCmd == Win32.SW_SHOWMAXIMIZED ? Win32.WPF_RESTORETOMAXIMIZED : 0;
                }
                else wp.showCmd = p.ShowCmd == Win32.SW_SHOWMAXIMIZED ? Win32.SW_SHOWMAXIMIZED : Win32.SW_SHOWNOACTIVATE;
                if (Win32.SetWindowPlacement(h, ref wp)) restored++;
            }
            DeleteJournal();
            if (restored > 0) log?.LogInformation("Brought back {Count} window(s) a previous run had left out of sight", restored);
        }
        catch (Exception ex) { log?.LogWarning(ex, "Could not read the parked-windows journal"); }
        return restored;
    }
}
