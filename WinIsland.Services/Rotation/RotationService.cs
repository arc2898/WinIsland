using WinIsland.Core.Events;
using WinIsland.Core.Interfaces;
using WinIsland.Core.Models;

namespace WinIsland.Services.Rotation;

/// <summary>
/// Moves to the next module every <see cref="AppSettings.RotationSeconds"/> while the island is
/// visible and the user is not typing. Any navigation (manual or automatic) restarts the countdown.
/// UI-thread only, except the timer callback, which only posts back to the UI thread.
/// </summary>
public sealed class RotationService : IRotationService, IDisposable
{
    private readonly INavigationService _nav;
    private readonly ISettingsService _settings;
    private readonly IInteractionService _interaction;
    private readonly IUiDispatcher _ui;
    private readonly TimeProvider _time;

    private ITimer? _timer;
    private TimeSpan _period;
    private bool _started;
    private bool _visible;
    private int _generation;

    public RotationService(INavigationService nav, ISettingsService settings, IInteractionService interaction,
        IUiDispatcher ui, TimeProvider time)
    {
        _nav = nav;
        _settings = settings;
        _interaction = interaction;
        _ui = ui;
        _time = time;
    }

    public void Start()
    {
        if (_started) return;
        _started = true;
        _nav.CurrentChanged += OnCurrentChanged;
        _nav.ModulesChanged += OnModulesChanged;
        _settings.Changed += OnSettingsChanged;
        _interaction.ActiveChanged += OnInteractionChanged;
        Reconcile(restart: false);
    }

    public void SetIslandVisible(bool visible)
    {
        if (_visible == visible) return;
        _visible = visible;
        Reconcile(restart: true);   // shown again: a full interval before the next switch
    }

    public void Dispose()
    {
        if (_started)
        {
            _nav.CurrentChanged -= OnCurrentChanged;
            _nav.ModulesChanged -= OnModulesChanged;
            _settings.Changed -= OnSettingsChanged;
            _interaction.ActiveChanged -= OnInteractionChanged;
        }
        _started = false;
        StopTimer();
    }

    private void OnCurrentChanged(object? sender, ModuleChangedEventArgs e) => Reconcile(restart: true);
    private void OnModulesChanged(object? sender, EventArgs e) => Reconcile(restart: false);
    private void OnInteractionChanged(object? sender, EventArgs e) => Reconcile(restart: true);
    private void OnSettingsChanged(object? sender, AppSettings s) => _ui.Post(() => Reconcile(restart: false));

    private void Reconcile(bool restart)
    {
        var s = _settings.Current;
        bool shouldRun = _started && _visible && s.AutoRotate && !_interaction.IsActive && _nav.Modules.Count > 1;
        if (!shouldRun)
        {
            StopTimer();
            return;
        }

        var period = TimeSpan.FromSeconds(Math.Clamp(s.RotationSeconds, 1, 3600));
        if (_timer is null)
        {
            _period = period;
            _timer = _time.CreateTimer(OnTimer, null, period, period);
        }
        else if (restart || period != _period)
        {
            _period = period;
            Interlocked.Increment(ref _generation);   // drop a tick that is already queued
            _timer.Change(period, period);
        }
    }

    private void StopTimer()
    {
        Interlocked.Increment(ref _generation);
        _timer?.Dispose();
        _timer = null;
    }

    // Runs on a thread-pool thread: only marshal, never touch navigation from here.
    private void OnTimer(object? state)
    {
        int generation = Volatile.Read(ref _generation);
        _ui.Post(() =>
        {
            if (_timer is not null && generation == Volatile.Read(ref _generation)) _nav.Next();
        });
    }
}
