using Microsoft.Extensions.Logging;
using WinIsland.Core.Events;
using WinIsland.Core.Interfaces;
using WinIsland.Core.Models;

namespace WinIsland.Services.Navigation;

/// <summary>
/// Owns the enabled-module list, the current selection and which module is active.
/// UI-thread only: call every member on the UI thread. Only the current module of a visible
/// island is active. Activation runs on the thread pool, one operation at a time, so a module
/// never sees overlapping Activate/Deactivate calls.
/// </summary>
public sealed class NavigationService : INavigationService, IDisposable
{
    private readonly IReadOnlyList<IIslandModule> _registered;
    private readonly ISettingsService _settings;
    private readonly IUiDispatcher _ui;
    private readonly ILogger<NavigationService> _log;

    private IIslandModule[] _modules = Array.Empty<IIslandModule>();
    private int _index = -1;
    private bool _visible;

    private IIslandModule? _active;
    private CancellationTokenSource? _activeCts;
    private Task _lifecycle = Task.CompletedTask;

    public NavigationService(IEnumerable<IIslandModule> modules, ISettingsService settings,
        IUiDispatcher ui, ILogger<NavigationService> log)
    {
        _settings = settings;
        _ui = ui;
        _log = log;
        _registered = Deduplicate(modules);
        Rebuild();
        _settings.Changed += OnSettingsChanged;
    }

    public IReadOnlyList<IIslandModule> AllModules => _registered;
    public IReadOnlyList<IIslandModule> Modules => _modules;
    public IIslandModule? Current => (uint)_index < (uint)_modules.Length ? _modules[_index] : null;

    public event EventHandler<ModuleChangedEventArgs>? CurrentChanged;
    public event EventHandler? ModulesChanged;

    public void Next() => Move(+1);
    public void Previous() => Move(-1);

    public bool NavigateTo(string moduleId)
    {
        int target = Array.FindIndex(_modules,
            m => string.Equals(m.Id, moduleId, StringComparison.OrdinalIgnoreCase));
        if (target < 0) return false;
        if (target == _index) return true;

        var previous = Current;
        var direction = target > _index ? NavigationDirection.Forward : NavigationDirection.Backward;
        _index = target;
        Publish(previous, direction);
        return true;
    }

    public void SetIslandVisible(bool visible)
    {
        if (_visible == visible) return;
        _visible = visible;
        SyncLifecycle();
    }

    public void Dispose()
    {
        _settings.Changed -= OnSettingsChanged;
        SetIslandVisible(false);
        try { _lifecycle.Wait(TimeSpan.FromSeconds(2)); }
        catch (AggregateException) { /* failures are already logged in Enqueue */ }
    }

    private void Move(int step)
    {
        int count = _modules.Length;
        if (count < 2) return;

        var previous = Current;
        _index = ((_index + step) % count + count) % count;
        Publish(previous, step > 0 ? NavigationDirection.Forward : NavigationDirection.Backward);
    }

    private void Publish(IIslandModule? previous, NavigationDirection direction)
    {
        CurrentChanged?.Invoke(this, new ModuleChangedEventArgs(previous, Current, direction));
        SyncLifecycle();
    }

    private IReadOnlyList<IIslandModule> Deduplicate(IEnumerable<IIslandModule> all)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<IIslandModule>();
        foreach (var module in all.OrderBy(m => m.Order))
        {
            if (seen.Add(module.Id)) result.Add(module);
            else _log.LogWarning("Ignoring module {Type}: duplicate id '{Id}'", module.GetType().Name, module.Id);
        }
        return result;
    }

    // Enabled modules, ordered; keeps the current module selected when it is still enabled.
    private void Rebuild()
    {
        var wanted = new HashSet<string>(
            _settings.Current.EnabledModuleIds ?? new List<string>(), StringComparer.OrdinalIgnoreCase);
        var previous = Current;

        _modules = _registered.Where(m => wanted.Contains(m.Id)).ToArray();

        int keep = previous is null ? -1 : Array.IndexOf(_modules, previous);
        _index = keep >= 0 ? keep : (_modules.Length > 0 ? 0 : -1);
    }

    private void OnSettingsChanged(object? sender, AppSettings settings) => _ui.Post(ApplyEnabledModules);

    private void ApplyEnabledModules()
    {
        var before = _modules;
        var previous = Current;
        Rebuild();
        if (before.SequenceEqual(_modules)) return;

        ModulesChanged?.Invoke(this, EventArgs.Empty);
        if (!ReferenceEquals(previous, Current))
        {
            CurrentChanged?.Invoke(this, new ModuleChangedEventArgs(previous, Current, NavigationDirection.None));
            SyncLifecycle();
        }
    }

    // Desired state: exactly one active module, and only while the island is visible.
    private void SyncLifecycle()
    {
        var desired = _visible ? Current : null;
        if (ReferenceEquals(desired, _active)) return;

        var leaving = _active;
        var leavingCts = _activeCts;

        _active = desired;
        _activeCts = desired is null ? null : new CancellationTokenSource();

        // Cancel right away so a slow ActivateAsync can bail out; DeactivateAsync still runs after it.
        leavingCts?.Cancel();

        if (leaving is not null)
        {
            Enqueue(leaving, "deactivate", async () =>
            {
                try { await leaving.DeactivateAsync().ConfigureAwait(false); }
                finally { leavingCts?.Dispose(); }
            });
        }

        if (desired is not null)
        {
            var token = _activeCts!.Token;
            Enqueue(desired, "activate", () => desired.ActivateAsync(token));
        }
    }

    private void Enqueue(IIslandModule module, string operation, Func<Task> work)
    {
        _lifecycle = _lifecycle.ContinueWith(async _ =>
        {
            try { await work().ConfigureAwait(false); }
            catch (OperationCanceledException) { }
            catch (Exception ex) { _log.LogError(ex, "Module '{Module}' failed to {Operation}", module.Id, operation); }
        }, TaskScheduler.Default).Unwrap();
    }
}
