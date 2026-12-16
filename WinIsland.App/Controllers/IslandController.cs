using System.Windows;
using System.Windows.Threading;
using Microsoft.Extensions.Logging;
using WinIsland.App.ViewModels;
using WinIsland.App.Views;
using WinIsland.Core;
using WinIsland.Core.Events;
using WinIsland.Core.Input;
using WinIsland.Core.Interfaces;
using WinIsland.Core.Models;

namespace WinIsland.App.Controllers;

/// <summary>
/// State machine: Hidden ⇄ Collapsed ⇄ Expanded. Owns placement, hit regions, the global hotkey, the
/// arrow keys, and the rules for when the island may appear (fullscreen apps, typing, peeks).
/// While the top bar is shown the island is part of it: it sits in the middle of the bar, its pill is always there
/// (pinned), and it is reached through the pill instead of the screen-edge strip.
/// </summary>
public sealed class IslandController
{
    private static readonly TimeSpan Grace = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan ManualHold = TimeSpan.FromSeconds(4);

    private readonly ISettingsService _settings;
    private readonly IMonitorService _monitors;
    private readonly ICursorTrackingService _tracker;
    private readonly INavigationService _nav;
    private readonly IRotationService _rotation;
    private readonly IHotkeyService _hotkeys;
    private readonly IInteractionService _interaction;
    private readonly IIslandAlerts _alerts;
    private readonly ITopBarPlacement _bar;
    private readonly ILogger<IslandController> _log;
    private readonly IslandViewModel _vm;
    private readonly IslandWindow _window;
    private readonly Dispatcher _ui = Application.Current.Dispatcher;
    private readonly DispatcherTimer _idle;
    private readonly DispatcherTimer _follow;
    private readonly DispatcherTimer _probe;

    private MonitorInfo _monitor = null!;
    private IslandLayout _layout = IslandLayout.Classic;
    private ScreenRect _windowRect;
    private double _px = 1;      // physical pixels per island DIP (monitor DPI × widget scale)
    private bool _engaged;
    private bool _keysBound;
    private bool _edgeIgnoredLogged;
    private int _probesLeft = 8; // how many of the first transitions also log what Windows says about the window
    private IDisposable? _leftKey, _rightKey, _toggleKey;
    private string? _registeredHotkey;

    public IslandController(ISettingsService settings, IMonitorService monitors, ICursorTrackingService tracker,
        INavigationService nav, IRotationService rotation, IHotkeyService hotkeys, IInteractionService interaction,
        IIslandAlerts alerts, ITopBarPlacement bar, ILogger<IslandController> log, IslandViewModel vm, IslandWindow window)
    {
        _settings = settings; _monitors = monitors; _tracker = tracker; _nav = nav; _rotation = rotation;
        _hotkeys = hotkeys; _interaction = interaction; _alerts = alerts; _bar = bar; _log = log; _vm = vm; _window = window;

        _idle = new DispatcherTimer(DispatcherPriority.Background, _ui);
        _idle.Tick += OnIdle;

        _follow = new DispatcherTimer(DispatcherPriority.Background, _ui) { Interval = TimeSpan.FromSeconds(1) };
        _follow.Tick += (_, _) => { if (_vm.State != IslandState.Expanded) Reposition(); };

        // After a transition has had time to finish, write down what Windows reports for the window. When the
        // island "does not appear", this one line says whether it is missing, off-screen or just transparent.
        _probe = new DispatcherTimer(DispatcherPriority.Background, _ui)
        {
            Interval = TimeSpan.FromMilliseconds(IslandMetrics.ExpandMs + 500)
        };
        _probe.Tick += (_, _) =>
        {
            _probe.Stop();
            _log.LogInformation("Island window after the transition: {Probe}", _window.Describe());
        };
    }

    public void Start()
    {
        _rotation.Start();
        _tracker.EdgeActivated += (_, _) => _ui.InvokeAsync(OnEdge);
        _tracker.EngagedChanged += (_, e) => _ui.InvokeAsync(() => OnEngaged(e));
        _tracker.SuppressedChanged += (_, e) => _ui.InvokeAsync(() => OnSuppressed(e));
        _settings.Changed += (_, _) => _ui.InvokeAsync(ApplySettings);
        _interaction.ActiveChanged += (_, _) => OnInteractionChanged();
        _alerts.PeekRequested += (_, request) => _ui.InvokeAsync(() => OnPeek(request));
        _bar.Changed += (_, _) => _ui.InvokeAsync(OnBarChanged);
        _bar.Raised += (_, _) => _ui.InvokeAsync(OnBarRaised);

        ApplySettings();
        _tracker.Start();

        var s = _settings.Current;
        _log.LogInformation(
            "Island ready: position={Position}, monitor mode={MonitorMode}, always show pill={Pill}, on the top bar={OnBar}, " +
            "animations={Animations}, suppressed={Suppressed}, state={State}. Hover the pill or the top edge, press the hotkey " +
            "({Hotkey}) or use the tray icon.",
            s.Position, s.MonitorMode, s.AlwaysShowPill, _bar.Current is not null, s.AnimationsEnabled, _tracker.Suppressed,
            _vm.State, string.IsNullOrWhiteSpace(s.GlobalHotkey) ? "none" : s.GlobalHotkey);
    }

    public void Stop()
    {
        _tracker.Stop();
        _idle.Stop();
        _follow.Stop();
        _probe.Stop();
        _leftKey?.Dispose();
        _rightKey?.Dispose();
        _toggleKey?.Dispose();
        _leftKey = _rightKey = _toggleKey = null;
    }

    // Public API for the tray menu and the global hotkey. Safe to call from any thread.
    public void Show() => _ui.InvokeAsync(() => SetState(IslandState.Expanded, ManualHold));
    public void Hide() => _ui.InvokeAsync(() => SetState(IslandState.Hidden));
    public void Toggle() => _ui.InvokeAsync(() => SetState(
        _vm.State == IslandState.Expanded ? RestingState() : IslandState.Expanded, ManualHold));

    /// <summary>The pill stays on screen: because the user asked for it, or because it is part of the top bar.</summary>
    private bool Pinned => _settings.Current.AlwaysShowPill || _bar.Current is not null;

    /// <summary>Where the island goes when it is "closed": the pill if it is pinned, otherwise away.</summary>
    private IslandState RestingState() => Pinned && !_tracker.Suppressed ? IslandState.Collapsed : IslandState.Hidden;

    private void ApplySettings()
    {
        var s = _settings.Current;
        _window.ApplyAppearance(s);
        Reposition();
        _follow.IsEnabled = s.MonitorMode == MonitorMode.FollowActive;
        ApplyHotkey();

        if (Pinned && !_tracker.Suppressed && _vm.State == IslandState.Hidden) SetState(IslandState.Collapsed);
        else if (!Pinned && _vm.State == IslandState.Collapsed && !_engaged)
            Arm(TimeSpan.FromMilliseconds(s.CollapsedLingerMs));
    }

    // The bar appeared, moved or went away: the island follows it (or goes back to where its setting puts it).
    private void OnBarChanged()
    {
        Reposition();

        if (Pinned && !_tracker.Suppressed && _vm.State == IslandState.Hidden) SetState(IslandState.Collapsed);
        else if (!Pinned && _vm.State == IslandState.Collapsed && !_engaged)
            Arm(TimeSpan.FromMilliseconds(_settings.Current.CollapsedLingerMs));
    }

    // The bar was brought back to the front (a fullscreen app ended); the island sits on it and must go back above it.
    private void OnBarRaised()
    {
        if (_vm.State != IslandState.Hidden) _window.BringToTopmost();
    }

    // The toggle hotkey follows the setting; an invalid or taken combination just stays unbound (and is logged).
    private void ApplyHotkey()
    {
        string? wanted = _settings.Current.GlobalHotkey;
        if (string.Equals(wanted, _registeredHotkey, StringComparison.Ordinal)) return;

        _toggleKey?.Dispose();
        _toggleKey = null;
        _registeredHotkey = wanted;
        if (string.IsNullOrWhiteSpace(wanted)) return;

        if (!HotkeyParser.TryParse(wanted, out var gesture))
        {
            _log.LogWarning("The hotkey '{Hotkey}' is not valid; expected something like Ctrl+Alt+I", wanted);
            return;
        }

        _toggleKey = _hotkeys.Register(gesture, Toggle);
        if (_toggleKey is null) _log.LogWarning("The hotkey {Hotkey} is already used by another program", wanted);
    }

    private void OnEdge()
    {
        if (_tracker.Suppressed)
        {
            if (!_edgeIgnoredLogged)      // once per suppression, so a game cannot flood the log
            {
                _edgeIgnoredLogged = true;
                _log.LogInformation("Top-edge hover ignored: Windows reports a fullscreen app or presentation is in front");
            }
            return;
        }
        if (_vm.State != IslandState.Expanded) SetState(IslandState.Expanded);
    }

    private void OnEngaged(bool engaged)
    {
        _engaged = engaged;
        if (engaged)
        {
            _idle.Stop();
            if (_vm.State == IslandState.Collapsed) SetState(IslandState.Expanded);
        }
        else if (_vm.State == IslandState.Expanded) Arm(Grace);
        else if (_vm.State == IslandState.Collapsed && !Pinned)
            Arm(TimeSpan.FromMilliseconds(_settings.Current.CollapsedLingerMs));

        UpdateNavKeys();
    }

    // A fullscreen app or game took the screen: get out of the way, even from a pinned pill.
    private void OnSuppressed(bool suppressed)
    {
        _edgeIgnoredLogged = false;
        _log.LogInformation("Fullscreen check: the island is {State}",
            suppressed ? "held back (a fullscreen app or presentation is in front)" : "allowed again");

        if (suppressed)
        {
            _idle.Stop();
            if (_vm.State != IslandState.Hidden) SetState(IslandState.Hidden);
        }
        else if (Pinned && _vm.State == IslandState.Hidden)
            SetState(IslandState.Collapsed);
    }

    // A module asked to be seen for a moment (a new track started). Never over a fullscreen app.
    private void OnPeek(PeekRequest request)
    {
        if (_tracker.Suppressed) return;
        if (!_nav.NavigateTo(request.ModuleId)) return;      // the module is switched off

        if (_vm.State == IslandState.Expanded)
        {
            if (!_engaged && !_interaction.IsActive) Arm(request.Duration);
            return;
        }
        SetState(IslandState.Expanded, request.Duration);
    }

    // Typing into the Todo box: stay open, let the window take focus, release the arrow keys to the text box.
    private void OnInteractionChanged()
    {
        bool active = _interaction.IsActive;
        _window.SetInteractive(active);
        if (active) _idle.Stop();
        else if (!_engaged && _vm.State == IslandState.Expanded) Arm(Grace);
        UpdateNavKeys();
    }

    private void OnIdle(object? sender, EventArgs e)
    {
        _idle.Stop();
        if (_engaged || _interaction.IsActive) return; // re-armed when the pointer leaves or typing ends
        if (_vm.State == IslandState.Expanded) SetState(IslandState.Collapsed);
        else if (_vm.State == IslandState.Collapsed) SetState(IslandState.Hidden);
    }

    private void SetState(IslandState next, TimeSpan? holdIfIdle = null)
    {
        if (_vm.State == next) return;
        _log.LogInformation("Island {From} -> {To} (engaged={Engaged}, suppressed={Suppressed})",
            _vm.State, next, _engaged, _tracker.Suppressed);
        _idle.Stop();
        if (_vm.State == IslandState.Hidden) Reposition(); // pick up monitor changes before showing

        _vm.State = next; // the window reacts to this and animates
        PushRegions();

        if (_probesLeft > 0)
        {
            _probesLeft--;
            _probe.Stop();
            _probe.Start();
        }

        // Only the current module of a visible island does any work; hidden means idle.
        bool visible = next != IslandState.Hidden;
        _nav.SetIslandVisible(visible);
        _rotation.SetIslandVisible(visible);
        UpdateNavKeys();

        switch (next)
        {
            case IslandState.Expanded when !_engaged && !_interaction.IsActive:
                Arm(holdIfIdle ?? Grace);
                break;
            case IslandState.Collapsed when !Pinned:
                Arm(TimeSpan.FromMilliseconds(_settings.Current.CollapsedLingerMs));
                break;
        }
    }

    // Left/Right are system-wide hotkeys, so they are held only while the pointer is on an expanded island
    // and nobody is typing; the moment either stops being true they go back to the app in front.
    private void UpdateNavKeys()
    {
        bool want = _vm.State == IslandState.Expanded && _engaged && !_interaction.IsActive;
        if (want == _keysBound) return;
        _keysBound = want;

        if (want)
        {
            _leftKey = _hotkeys.Register(HotkeyGesture.Left, _vm.Previous);
            _rightKey = _hotkeys.Register(HotkeyGesture.Right, _vm.Next);
        }
        else
        {
            _leftKey?.Dispose();
            _rightKey?.Dispose();
            _leftKey = _rightKey = null;
        }
    }

    private void Arm(TimeSpan delay)
    {
        _idle.Stop();
        _idle.Interval = delay;
        _idle.Start();
    }

    private void Reposition()
    {
        var s = _settings.Current;
        var bar = _bar.Current;

        // On the bar, the island lives on the bar's monitor, whatever the monitor setting says.
        _monitor = bar?.Monitor ?? _monitors.Resolve(s);
        _layout = IslandLayout.For(s, attachedToBar: bar is not null);

        double dpi = _monitor.Dpi / 96.0;
        _px = dpi * s.Scale;

        int w = (int)Math.Ceiling(_layout.ExpandedWidth * _px);
        int h = (int)Math.Ceiling(_layout.ExpandedHeight * _px);

        ScreenRect rect;
        if (bar is not null)
        {
            // centred on the bar, its top a few pixels below the bar's top edge
            rect = TopBarGeometry.IslandWindowRect(bar.Bar, w, h, TopBarGeometry.GapPx(_monitor.Dpi));
        }
        else
        {
            int margin = (int)Math.Round(IslandMetrics.EdgeMargin * dpi);
            rect = IslandGeometry.Anchor(s.Position, _monitor.WorkArea, w, h, margin);
        }

        _window.SetLayout(_layout, attached: bar is not null);
        if (rect != _windowRect)
        {
            _windowRect = rect;
            _window.PlaceAt(rect);
            _log.LogInformation(
                "Island window placed at {Rect} on monitor {Monitor} (work area {WorkArea}, {Dpi} dpi, scale {Scale}, on the top bar: {OnBar})",
                rect, _monitor.DeviceName, _monitor.WorkArea, _monitor.Dpi, s.Scale, bar is not null);
        }
        PushRegions();
    }

    private void PushRegions()
    {
        var s = _settings.Current;
        bool onBar = _bar.Current is not null;
        double dpi = _monitor.Dpi / 96.0;

        // On the bar the island is reached through its pill; an edge strip would fire along the whole bar.
        ScreenRect zone = onBar
            ? default
            : IslandGeometry.ActivationRegion(s.Position, _monitor.Bounds,
                Math.Max(1, s.ActivationZonePx), (int)(IslandMetrics.ActivationBand * dpi));

        ScreenRect? island = null;
        if (_vm.State != IslandState.Hidden)
        {
            bool ex = _vm.State == IslandState.Expanded;
            int w = (int)Math.Ceiling((ex ? _layout.ExpandedWidth : _layout.CollapsedWidth) * _px);
            int h = (int)Math.Ceiling((ex ? _layout.ExpandedHeight : _layout.CollapsedHeight) * _px);
            var anchor = onBar ? IslandPosition.TopCenter : s.Position;
            island = IslandGeometry.Anchor(anchor, _windowRect, w, h, 0)
                                   .Inflate((int)Math.Ceiling(IslandMetrics.HoverPadding * dpi));
        }
        _tracker.SetRegions(zone, island);
    }
}
