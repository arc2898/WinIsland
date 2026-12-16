using Microsoft.Extensions.Logging;
using WinIsland.Core.Dock;

namespace WinIsland.App.Dock;

/// <summary>
/// "Stage Manager": one window in the centre, every other window parked out of sight and shown as a live thumbnail
/// in a strip at the left edge; clicking a thumbnail (or bringing a parked window forward in any way) swaps it with the
/// centre window. The strip reserves its own space, so maximised windows start to its right. UI thread only.
/// </summary>
internal sealed class StageController
{
    private const int StripWidthDip = 176, ThumbHeightDip = 108, GapDip = 12;
    private static readonly TimeSpan Settling = TimeSpan.FromMilliseconds(450);

    private readonly WindowTracker _tracker;
    private readonly WindowParker _parker;
    private readonly ILogger _log;
    private readonly Func<double> _dpiScale;
    private readonly Func<IReadOnlySet<string>> _ignoredExes;
    private readonly StageModel _model = new(6);
    private ThumbHost? _strip;
    private EdgeAppBar? _bar;
    private bool _enabled;
    private DateTime _ignoreOthersUntil;

    public StageController(WindowTracker tracker, WindowParker parker, ILogger log, Func<double> dpiScale, Func<IReadOnlySet<string>> ignoredExes)
    {
        _tracker = tracker; _parker = parker; _log = log; _dpiScale = dpiScale; _ignoredExes = ignoredExes;
    }

    public bool Enabled => _enabled;

    public void Enable()
    {
        if (_enabled) return;
        _enabled = true;
        _model.Clear();

        var fg = CurrentForegroundRoot();
        var others = _tracker.Windows.Where(w => !w.Minimized && w.Hwnd != fg && !_parker.IsParked(w.Hwnd) && Eligible(w.Hwnd)).ToList();
        if (fg != IntPtr.Zero && Eligible(fg))
        {
            // Oldest first, so the most recently used window ends up first in the strip.
            foreach (var o in Enumerable.Reverse(others)) _model.Activate(o.Hwnd.ToInt64());
            _model.Activate(fg.ToInt64());
            foreach (var h in _model.Side.ToList())
                if (!_parker.Park(new IntPtr(h), WindowParker.ReasonStage)) _model.Drop(h);
        }
        _log.LogInformation("Stage Manager on: {Count} window(s) set aside", _model.Side.Count);
        UpdateStrip();
    }

    public void Disable()
    {
        if (!_enabled) return;
        _enabled = false;
        foreach (var h in _parker.Handles.Where(h => _parker.ReasonOf(h) == WindowParker.ReasonStage).ToList())
            _parker.Restore(h, activate: false);
        _model.Clear();
        HideStrip();
        _log.LogInformation("Stage Manager off");
    }

    /// <summary>A different window came to the front: it becomes the centre window and the old one steps aside.</summary>
    public void OnForeground(IntPtr hwnd)
    {
        if (!_enabled || !Eligible(hwnd)) return;

        if (DateTime.UtcNow < _ignoreOthersUntil && hwnd.ToInt64() != _model.Center)
        {
            // Windows picked "the next window" by itself while we were moving things around: put the focus back.
            if (_model.Center != 0) Win32.SetForegroundWindow(new IntPtr(_model.Center));
            return;
        }
        Switch(hwnd, userInitiated: false);
    }

    /// <summary>A click on a strip thumbnail (or a dock entry of a parked app).</summary>
    public void Select(IntPtr hwnd) => Switch(hwnd, userInitiated: true);

    public void OnWindowGone(IntPtr hwnd)
    {
        if (!_enabled) return;
        _parker.Forget(hwnd);
        long? promote = _model.Remove(hwnd.ToInt64());
        if (promote is long next)
        {
            _ignoreOthersUntil = DateTime.UtcNow + Settling;
            _parker.Restore(new IntPtr(next), activate: true);
        }
        UpdateStrip();
    }

    private void Switch(IntPtr hwnd, bool userInitiated)
    {
        var change = _model.Activate(hwnd.ToInt64());
        if (change.ToPark is null && change.ToRestore is null && !userInitiated) return;

        _ignoreOthersUntil = DateTime.UtcNow + Settling;
        if (_parker.IsParked(hwnd)) _parker.Restore(hwnd, activate: true);     // before the old one goes: the focus never lands on a third window
        else if (userInitiated) Win32.SetForegroundWindow(hwnd);

        if (change.ToPark is long old && !_parker.Park(new IntPtr(old), WindowParker.ReasonStage))
            _model.Drop(old);                                                  // elevated, UWP, ...: it just stays where it is
        UpdateStrip();
    }

    private bool Eligible(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !WindowFilter.IsAppWindow(hwnd) || WindowFilter.IsFullscreen(hwnd)) return false;
        var exe = Win32.GetExePath(hwnd);
        return exe is not null && !_ignoredExes().Contains(System.IO.Path.GetFileName(exe));
    }

    private static IntPtr CurrentForegroundRoot()
    {
        var fg = Win32.GetForegroundWindow();
        if (fg == IntPtr.Zero) return IntPtr.Zero;
        var root = Win32.GetAncestor(fg, Win32.GA_ROOTOWNER);
        return root == IntPtr.Zero ? fg : root;
    }

    // ---- the strip --------------------------------------------------------------------------

    private void UpdateStrip()
    {
        var visible = _model.Visible.Select(h => new IntPtr(h)).Where(Win32.IsWindow).ToList();
        if (!_enabled || visible.Count == 0) { HideStrip(); return; }

        double s = _dpiScale();
        int stripW = (int)(StripWidthDip * s), gap = (int)(GapDip * s);
        int screenW = Win32.GetSystemMetrics(0), screenH = Win32.GetSystemMetrics(1);
        int thumbH = Math.Min((int)(ThumbHeightDip * s), (screenH - gap * (visible.Count + 1) - (int)(120 * s)) / visible.Count);
        thumbH = Math.Max(thumbH, (int)(48 * s));
        int stripH = gap + visible.Count * (thumbH + gap);
        int top = Math.Max(gap, (screenH - stripH) / 2 - (int)(30 * s));

        if (_strip is null)
        {
            _strip = new ThumbHost("WinIslandStage", 0x1E, 0x20, 0x24);
            _strip.Clicked += OnStripClick;
            _bar = new EdgeAppBar(_strip.Handle, Win32.ABE_LEFT, "WinIsland.StageBar");
        }
        _strip.Place(gap / 2, top, stripW, stripH, (int)(16 * s));

        var keep = new HashSet<IntPtr>(visible);
        _strip.Thumbs.Retain(keep);
        for (int i = 0; i < visible.Count; i++)
        {
            int y = gap + i * (thumbH + gap);
            var src = _strip.Thumbs.SourceSize(visible[i]);
            int boxW = stripW - gap * 2, boxH = thumbH;
            int w = boxW, h = boxH;
            if (src is { } sz)
            {
                double k = Math.Min((double)boxW / sz.Width, (double)boxH / sz.Height);
                w = Math.Max(8, (int)(sz.Width * k)); h = Math.Max(8, (int)(sz.Height * k));
            }
            int x = gap + (boxW - w) / 2, yy = y + (boxH - h) / 2;
            _strip.Thumbs.Show(visible[i], x, yy, x + w, yy + h);
        }

        // Keep other windows from sliding under the strip.
        _bar?.Reserve(new Win32.RECT { Left = 0, Top = 0, Right = screenW, Bottom = screenH }, stripW + gap);
        _strip.Raise();
    }

    private void OnStripClick(int x, int y, int button)
    {
        if (button != 1) return;
        double s = _dpiScale();
        int gap = (int)(GapDip * s);
        var visible = _model.Visible;
        var (_, h) = _strip!.ClientSize;
        int rows = Math.Max(1, visible.Count);
        int thumbH = (h - gap) / rows - gap;
        int index = (y - gap) / Math.Max(1, thumbH + gap);
        if (index >= 0 && index < visible.Count) Select(new IntPtr(visible[index]));
    }

    private void HideStrip()
    {
        _bar?.Remove();
        _strip?.Hide();
    }

    public void Dispose()
    {
        Disable();
        _bar?.Remove();
        _strip?.Dispose();
        _strip = null;
    }
}
