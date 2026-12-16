using System.Windows;
using System.Windows.Threading;
using Microsoft.Extensions.Logging;
using WinIsland.App.ViewModels;
using WinIsland.App.Views;
using WinIsland.Core;
using WinIsland.Core.Interfaces;
using WinIsland.Core.Models;
using WinIsland.Services.Shell;

namespace WinIsland.App.Controllers;

/// <summary>
/// Owns the top bar: whether it is shown, where it goes, and what it does when a fullscreen app comes. The island
/// controller learns where the bar is from the placement this controller publishes, never the other way round.
/// UI thread only (everything that arrives from elsewhere is moved there first).
/// </summary>
public sealed class TopBarController
{
    // A burst of changes (a slider being dragged, a monitor being plugged in) is answered once.
    private static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(150);

    // The shell should report a changed position now and then. A flood of reports is a loop between it and us.
    private const long BurstWindowMs = 2000;
    private const int BurstLimit = 6;

    /// <summary>The settings that decide what the bar looks like and where it is. Everything else is not its business.</summary>
    private sealed record BarKey(
        bool Enabled, int Height, double Opacity, bool Reserve, bool Stats, AppTheme Theme,
        MonitorMode MonitorMode, string? Monitor, double Scale, bool StayAway)
    {
        public static BarKey From(AppSettings s) => new(
            s.TopBarEnabled, s.TopBarHeight, s.TopBarOpacity, s.TopBarReserveSpace, s.TopBarShowStats, s.Theme,
            s.MonitorMode, s.MonitorDeviceName, s.Scale, s.SuppressInFullscreen);
    }

    private readonly ISettingsService _settings;
    private readonly IMonitorService _monitors;
    private readonly ICursorTrackingService _tracker;
    private readonly ISystemStatsService _stats;
    private readonly TopBarPlacementHolder _placement;
    private readonly TopBarViewModel _vm;
    private readonly TopBarWindow _window;
    private readonly ILogger<TopBarController> _log;
    private readonly Dispatcher _ui = Application.Current.Dispatcher;
    private readonly DispatcherTimer _replace;

    private BarKey? _applied;
    private bool _started;
    private bool _active;               // the bar is shown
    private bool _force;                // the next re-placement must run even if the settings did not change
    private readonly TopBarStacking _stacking = new();   // what the shell said about fullscreen apps, and what that means
    private bool _lowered;              // the bar sits at the bottom of the z-order because of it
    private long _burstStart;
    private int _burstCount;

    public TopBarController(ISettingsService settings, IMonitorService monitors, ICursorTrackingService tracker,
        ISystemStatsService stats, TopBarPlacementHolder placement, TopBarViewModel vm, TopBarWindow window,
        ILogger<TopBarController> log)
    {
        _settings = settings; _monitors = monitors; _tracker = tracker; _stats = stats;
        _placement = placement; _vm = vm; _window = window; _log = log;

        _replace = new DispatcherTimer(DispatcherPriority.Background, _ui) { Interval = Settle };
        _replace.Tick += (_, _) =>
        {
            _replace.Stop();
            bool force = _force;
            _force = false;
            Apply(force);
        };
    }

    public void Start()
    {
        if (_started) return;
        _started = true;

        _settings.Changed += (_, _) => _ui.InvokeAsync(() => Schedule(force: false));
        _tracker.SuppressedChanged += (_, _) => _ui.InvokeAsync(UpdateStacking);
        _window.Signalled += OnSignal;

        Apply(force: true);
    }

    /// <summary>Gives the screen back: the strip is released and the bar is hidden. Used on exit.</summary>
    public void Stop()
    {
        if (!_started) return;
        _started = false;
        _replace.Stop();
        Deactivate();
    }

    private void Schedule(bool force)
    {
        if (!_started) return;
        _force |= force;
        _replace.Stop();
        _replace.Start();
    }

    private void Apply(bool force)
    {
        if (!_started) return;

        var s = _settings.Current;
        var key = BarKey.From(s);
        if (!force && key == _applied && _active == s.TopBarEnabled) return;     // nothing that matters changed
        _applied = key;

        if (s.TopBarEnabled) Place(s);
        else Deactivate();
    }

    private void Place(AppSettings s)
    {
        try
        {
            var monitor = ResolveMonitor(s);
            int heightPx = TopBarGeometry.BarHeightPx(s.TopBarHeight, monitor.Dpi);

            _window.ApplyAppearance(s);
            _window.SetCenterReserve(TopBarGeometry.CenterReserveDip(IslandMetrics.CollapsedWidth, s.Scale));

            ScreenRect rect;
            bool reserved = false;
            if (s.TopBarReserveSpace && _window.ReserveTop(monitor.Bounds, heightPx) is { } approved)
            {
                rect = approved;
                reserved = true;
            }
            else
            {
                _window.ReleaseSpace();
                _stacking.ShellLost();      // the shell reports fullscreen apps only to a bar that is registered with it
                rect = TopBarGeometry.ProposeBar(monitor.Bounds, heightPx);
            }

            bool appears = !_active;
            if (appears)
            {
                _active = true;
                _vm.Start();
                _window.ShowAt(rect);
            }
            else _window.MoveTo(rect);

            if (s.TopBarShowStats) _stats.Start();
            else _stats.Stop();

            UpdateStacking();
            _placement.Publish(new TopBarPlacement(rect, monitor));

            // A window that has just been shown lands on top of the other topmost windows, the island included when it
            // was already up (the pill kept on screen, or the bar switched on again a moment after it was switched off).
            // Telling the island that the bar was raised makes it put itself back above.
            if (appears) _placement.Raise();

            _log.LogInformation(
                "Top bar placed at {Rect} on monitor {Monitor} ({Dpi} dpi, {Height} px thick, space reserved: {Reserved})",
                rect, monitor.DeviceName, monitor.Dpi, heightPx, reserved);
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Placing the top bar failed ({Probe})", _window.Describe());
        }
    }

    private void Deactivate()
    {
        bool wasActive = _active;
        _active = false;
        _lowered = false;
        _stacking.ShellLost();

        _stats.Stop();
        _vm.Stop();
        _window.ReleaseSpace();
        _window.HideBar();
        _placement.Publish(null);

        if (wasActive) _log.LogInformation("Top bar switched off; the space it held is free again");
    }

    // The bar belongs to one monitor. Following the active window would mean moving an app bar from monitor to monitor
    // every time the focus changes, so that mode keeps the bar on the primary monitor.
    private MonitorInfo ResolveMonitor(AppSettings s) =>
        _monitors.Resolve(s.MonitorMode == MonitorMode.FollowActive ? s with { MonitorMode = MonitorMode.Primary } : s);

    /// <summary>
    /// A fullscreen app (reported by the shell or by the cursor tracker's own check) takes the bar's place at the top
    /// of the stack; when it ends, the bar comes back and whatever sits on it is told to raise itself again.
    /// </summary>
    private void UpdateStacking()
    {
        if (!_active) return;

        bool low = _stacking.ShouldStepBack(_settings.Current.SuppressInFullscreen, _tracker.Suppressed);
        if (low == _lowered) return;
        _lowered = low;

        if (low)
        {
            _window.SendToBottom();
            _log.LogInformation("Top bar stepped back: a fullscreen app is in front");
        }
        else
        {
            _window.BringToTopmost();
            _placement.Raise();
            _log.LogInformation("Top bar is back in front");
        }
    }

    private void OnSignal(object? sender, BarSignal signal)
    {
        if (!_started) return;

        switch (signal)
        {
            case BarSignal.FullscreenAppStarted:
                _stacking.ShellReported(true);
                UpdateStacking();
                break;

            case BarSignal.FullscreenAppEnded:
                _stacking.ShellReported(false);
                UpdateStacking();
                break;

            case BarSignal.ShellPositionChanged:
                if (!IsFlood()) Schedule(force: true);
                break;

            case BarSignal.DisplayChanged:
                Schedule(force: true);
                break;

            case BarSignal.ExplorerRestarted:
                _log.LogInformation("Explorer restarted: the top bar registers with the shell again");
                _stacking.ShellLost();      // the new shell knows nothing of what the old one reported
                _window.ForgetShellRegistration();
                Schedule(force: true);
                break;
        }
    }

    private bool IsFlood()
    {
        long now = Environment.TickCount64;
        if (now - _burstStart > BurstWindowMs)
        {
            _burstStart = now;
            _burstCount = 0;
        }

        _burstCount++;
        if (_burstCount == BurstLimit + 1)
            _log.LogWarning("The shell keeps reporting position changes for the top bar; the extra reports are ignored");
        return _burstCount > BurstLimit;
    }
}
