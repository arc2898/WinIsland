using System.Diagnostics;
using System.IO;
using System.Windows.Automation;

namespace WinIsland.App.Dock;

/// <summary>
/// Finds where a window's button is on the real Windows taskbar (whatever Windhawk has done to it), so the magic lamp
/// can fly into the right icon. The taskbar is asked through UI Automation on a background thread; the answer is kept for
/// half a minute, because buttons hardly ever move. If anything fails the lamp simply aims at the taskbar itself.
/// </summary>
internal sealed class TaskbarLocator
{
    private sealed record Button(string Name, string Id, Win32.RECT Rect);
    private sealed record Keys(string? AppId, string ExeStem, string? Description);

    private static readonly TimeSpan MaxAge = TimeSpan.FromSeconds(30);
    private readonly object _gate = new();
    private readonly Dictionary<string, string?> _descriptions = new(StringComparer.OrdinalIgnoreCase);
    private List<Button> _buttons = new();
    private DateTime _stamp = DateTime.MinValue;

    /// <summary>Reads the taskbar now in the background so the next lookup is instant.</summary>
    public void Warm() => Task.Run(Refresh);

    /// <summary>The window's taskbar button (pixels), or null when it cannot be found in time.</summary>
    public async Task<Win32.RECT?> FindAsync(IntPtr hwnd, int timeoutMs = 250)
    {
        var keys = KeysFor(hwnd);                    // quick; on the calling (UI) thread
        var work = Task.Run(() =>
        {
            if (DateTime.UtcNow - _stamp > MaxAge) Refresh();
            return Match(keys);
        });
        var first = await Task.WhenAny(work, Task.Delay(timeoutMs));
        return first == work ? await work : Match(keys);       // too slow: use what is already known
    }

    private Keys KeysFor(IntPtr hwnd)
    {
        string? exe = Win32.GetExePath(hwnd);
        string stem = exe is null ? "" : Path.GetFileNameWithoutExtension(exe);
        string? description = null;
        if (exe is not null && !_descriptions.TryGetValue(exe, out description))
        {
            try { description = FileVersionInfo.GetVersionInfo(exe).FileDescription; } catch { description = null; }
            _descriptions[exe] = description;
        }
        return new Keys(ShellAppId.Get(hwnd), stem, description);
    }

    private void Refresh()
    {
        var found = new List<Button>();
        try
        {
            Win32.EnumWindows((h, _) =>
            {
                var cls = Win32.GetClass(h);
                if (cls is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") Collect(h, found);
                return true;
            }, IntPtr.Zero);
        }
        catch { /* keep what we had */ }

        lock (_gate)
        {
            if (found.Count > 0) _buttons = found;
            _stamp = DateTime.UtcNow;
        }
    }

    private static void Collect(IntPtr tray, List<Button> into)
    {
        try
        {
            var root = AutomationElement.FromHandle(tray);
            var all = root.FindAll(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button));
            foreach (AutomationElement b in all)
            {
                var info = b.Current;
                var r = info.BoundingRectangle;
                if (r.IsEmpty || r.Width < 8 || r.Height < 8) continue;
                into.Add(new Button(info.Name ?? "", info.AutomationId ?? "", new Win32.RECT
                {
                    Left = (int)r.Left, Top = (int)r.Top, Right = (int)r.Right, Bottom = (int)r.Bottom,
                }));
            }
        }
        catch { /* the taskbar did not answer */ }
    }

    private Win32.RECT? Match(Keys k)
    {
        List<Button> buttons;
        lock (_gate) buttons = _buttons;

        Button? best = null;
        int bestScore = 0;
        foreach (var b in buttons)
        {
            int score = 0;
            if (!string.IsNullOrEmpty(k.AppId) && b.Id.Contains(k.AppId, StringComparison.OrdinalIgnoreCase)) score += 4;
            if (k.ExeStem.Length > 1 && b.Id.Contains(k.ExeStem, StringComparison.OrdinalIgnoreCase)) score += 2;
            if (k.ExeStem.Length > 1 && b.Name.Contains(k.ExeStem, StringComparison.OrdinalIgnoreCase)) score += 2;
            if (!string.IsNullOrWhiteSpace(k.Description) && b.Name.Contains(k.Description, StringComparison.OrdinalIgnoreCase)) score += 2;
            if (score > bestScore) { best = b; bestScore = score; }
        }
        return best?.Rect;
    }
}
