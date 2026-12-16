using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using WinIsland.Core.Interfaces;
using WinIsland.Core.Models;

namespace WinIsland.App.Dock;

/// <summary>
/// The default way WinIsland works with the taskbar: it leaves the real Windows taskbar alone (so a Windhawk theme, the
/// tray, Store apps, jump lists and grouping all keep working) and adds behaviour on top of it:
/// <list type="bullet">
/// <item>Minimising a window parks it (still drawing, out of sight) instead, so the taskbar's own hover preview of it stays
/// live, and flies it into its taskbar button with the magic lamp.</item>
/// <item>Clicking that taskbar button (or Alt+Tab) pulls it back out with the lamp.</item>
/// <item>Stage Manager, if switched on.</item>
/// </list>
/// It draws nothing while idle: no dock window, no tiles. UI thread only.
/// </summary>
internal sealed class TaskbarCompanion
{
    private const int MaxParked = 8;

    private sealed record Key(bool Enabled, DockMode Mode, bool Lamp, bool Live, bool Stage, string Ignore)
    {
        public static Key From(AppSettings s) => new(s.DockEnabled, s.DockMode, s.DockMagicLamp, s.DockLiveMinimize,
            s.StageManager, string.Join('|', s.StageIgnoreExes));
    }

    private readonly ISettingsService _settings;
    private readonly IUiDispatcher _ui;
    private readonly ILogger<TaskbarCompanion> _log;
    private readonly List<IntPtr> _minimizeBatch = new();
    private readonly HashSet<IntPtr> _busy = new();

    private WindowTracker? _tracker;
    private WindowParker? _parker;
    private SystemTweaks? _tweaks;
    private StageController? _stage;
    private TaskbarLocator? _locator;
    private Key? _applied;
    private bool _started;
    private DateTime _lastWarm = DateTime.MinValue;

    public TaskbarCompanion(ISettingsService settings, IUiDispatcher ui, ILogger<TaskbarCompanion> log)
    {
        _settings = settings; _ui = ui; _log = log;
    }

    public void Start()
    {
        if (_started) return;
        _started = true;
        _settings.Changed += (_, _) => _ui.Post(OnSettingsChanged);
        Apply();
    }

    /// <summary>Gives every window back and restores Windows' animation. Used on exit.</summary>
    public void Stop()
    {
        if (!_started) return;
        _started = false;
        Teardown();
    }

    private void OnSettingsChanged()
    {
        if (_started && Key.From(_settings.Current) != _applied) Apply();
    }

    private void Apply()
    {
        var s = _settings.Current;
        _applied = Key.From(s);
        if (!s.DockEnabled || s.DockMode != DockMode.Taskbar) { Teardown(); return; }

        try
        {
            EnsureCreated();

            // Parking a window while Windows animates its minimising would glitch: our own lamp (or none) replaces it.
            if (s.DockLiveMinimize) _tweaks!.DisableMinimizeAnimation(); else _tweaks!.RestoreMinimizeAnimation();
            if (!s.DockLiveMinimize) ReleaseParked();

            if (s.StageManager) _stage!.Enable(); else _stage!.Disable();
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "The taskbar effects could not start; switching them off so Windows is left as it was");
            Teardown();
        }
    }

    private void EnsureCreated()
    {
        if (_tracker is not null) return;

        _parker = new WindowParker(_log);
        _tweaks = new SystemTweaks(_log);
        _locator = new TaskbarLocator();
        _tracker = new WindowTracker(_log, _ui);
        _stage = new StageController(_tracker, _parker, _log, () => Math.Max(1.0, Win32.GetDpiForSystem() / 96.0),
            () => _settings.Current.StageIgnoreExes.ToHashSet(StringComparer.OrdinalIgnoreCase));

        _tracker.MinimizeStarted += OnMinimizeStarted;
        _tracker.ForegroundChanged += OnForeground;
        _tracker.WindowGone += h => { _stage?.OnWindowGone(h); _parker?.Forget(h); };
        _tracker.Start();
    }

    private void Teardown()
    {
        try
        {
            _stage?.Dispose();
            _parker?.RestoreAll();
            _tracker?.Dispose();
            _tweaks?.RestoreMinimizeAnimation();
        }
        catch (Exception ex) { _log.LogWarning(ex, "The taskbar effects did not shut down cleanly"); }
        finally
        {
            _stage = null; _parker = null; _tracker = null; _tweaks = null; _locator = null;
            _minimizeBatch.Clear();
            _busy.Clear();
        }
    }

    private void ReleaseParked()
    {
        if (_parker is null) return;
        foreach (var h in _parker.Handles.Where(h => _parker.ReasonOf(h) == WindowParker.ReasonMinimized).ToList())
            _parker.Restore(h, activate: false);
    }

    // ---- minimise: park it, then the lamp ---------------------------------------------------

    private async void OnMinimizeStarted(IntPtr hwnd)
    {
        try
        {
            var s = _settings.Current;
            if (!s.DockLiveMinimize || _parker is null || _stage is { Enabled: true }) return;

            bool first = _minimizeBatch.Count == 0;
            _minimizeBatch.Add(hwnd);
            if (!first) return;

            // "Show desktop" and Win+M minimise many windows at once: those are left to Windows, which restores them
            // together again. Only a single window being minimised is parked.
            await Task.Delay(45);
            var batch = _minimizeBatch.ToList();
            _minimizeBatch.Clear();
            if (batch.Count == 1) await MinimizeOne(batch[0], s);
        }
        catch (Exception ex)
        {
            _minimizeBatch.Clear();
            _log.LogWarning(ex, "Minimising a window failed");
        }
    }

    private async Task MinimizeOne(IntPtr hwnd, AppSettings s)
    {
        var parker = _parker;
        if (parker is null || parker.IsParked(hwnd) || parker.Count >= MaxParked) return;
        if (!WindowFilter.CanPark(hwnd) || !Win32.IsIconic(hwnd)) return;

        var targetTask = s.DockMagicLamp && _locator is not null ? _locator.FindAsync(hwnd) : null;   // runs while it is parked
        if (!parker.Park(hwnd, WindowParker.ReasonMinimized)) return;                               // it stays minimised the normal way
        if (targetTask is null) return;

        await Task.Delay(35);                                                                     // let the window paint where it is now
        if (!parker.IsParked(hwnd)) return;
        var image = WindowCapture.Grab(hwnd);
        var from = parker.OriginalRectOf(hwnd);
        var target = await targetTask ?? TaskbarFallback();
        if (image is not null && from is { } f && OnPrimaryMonitor(f))
            GenieOverlay.Play(image, f, target, reverse: false, done: () => { });
    }

    // ---- coming back: a click on the taskbar button, Alt+Tab, or the app itself -------------

    private void OnForeground(IntPtr hwnd)
    {
        if (_stage is { Enabled: true }) { _stage.OnForeground(hwnd); return; }

        if (_parker?.ReasonOf(hwnd) == WindowParker.ReasonMinimized)
        {
            _ = Unpark(hwnd);
            return;
        }
        // Read the taskbar once in a while (not on every switch) so the first lamp already knows where the buttons are.
        if (_locator is not null && DateTime.UtcNow - _lastWarm > TimeSpan.FromSeconds(60))
        {
            _lastWarm = DateTime.UtcNow;
            _locator.Warm();
        }
    }

    private async Task Unpark(IntPtr hwnd)
    {
        var parker = _parker;
        if (parker is null || !_busy.Add(hwnd)) return;

        void Finish()
        {
            _busy.Remove(hwnd);
            _parker?.Restore(hwnd, activate: true);
        }

        try
        {
            var s = _settings.Current;
            var from = parker.OriginalRectOf(hwnd);
            if (!s.DockMagicLamp || from is not { } f || !OnPrimaryMonitor(f)) { Finish(); return; }

            var image = WindowCapture.Grab(hwnd);
            var target = _locator is null ? TaskbarFallback() : await _locator.FindAsync(hwnd, 200) ?? TaskbarFallback();
            if (image is null) { Finish(); return; }
            GenieOverlay.Play(image, f, target, reverse: true, done: Finish);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Restoring {Window} failed", hwnd);
            Finish();
        }
    }

    // ---- helpers ----------------------------------------------------------------------------

    /// <summary>Where the lamp aims when the button cannot be found: the middle of the taskbar.</summary>
    private static Win32.RECT TaskbarFallback()
    {
        var d = new Win32.APPBARDATA { cbSize = Marshal.SizeOf<Win32.APPBARDATA>() };
        if (Win32.SHAppBarMessage(Win32.ABM_GETTASKBARPOS, ref d) != UIntPtr.Zero && d.rc.Width > 0 && d.rc.Height > 0)
        {
            int cx = (d.rc.Left + d.rc.Right) / 2, cy = (d.rc.Top + d.rc.Bottom) / 2;
            return new Win32.RECT { Left = cx - 28, Top = cy - 28, Right = cx + 28, Bottom = cy + 28 };
        }
        int w = Win32.GetSystemMetrics(0), h = Win32.GetSystemMetrics(1);
        return new Win32.RECT { Left = w / 2 - 28, Top = h - 64, Right = w / 2 + 28, Bottom = h - 8 };
    }

    private static bool OnPrimaryMonitor(Win32.RECT r)
    {
        int cx = (r.Left + r.Right) / 2, cy = (r.Top + r.Bottom) / 2;
        return cx >= 0 && cy >= 0 && cx < Win32.GetSystemMetrics(0) && cy < Win32.GetSystemMetrics(1);
    }
}
