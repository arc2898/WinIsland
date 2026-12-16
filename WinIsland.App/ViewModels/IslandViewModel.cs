using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using WinIsland.Core.Events;
using WinIsland.Core.Interfaces;
using WinIsland.Core.Models;

namespace WinIsland.App.ViewModels;

/// <summary>What the module host shows: a view (or a message) and which way to animate into it.</summary>
public sealed record ModulePage(object? View, int Direction, string? Message = null);

public partial class IslandViewModel : ObservableObject
{
    private const string DefaultPillText = "WinIsland";

    private readonly INavigationService _nav;
    private readonly IUiDispatcher _ui;
    private readonly ILogger<IslandViewModel> _log;
    private IIslandModule? _observed;

    [ObservableProperty] private IslandState _state = IslandState.Hidden;
    [ObservableProperty] private string _collapsedText = DefaultPillText;
    [ObservableProperty] private ModulePage _currentPage = new(null, 0);
    [ObservableProperty] private string _currentTitle = "";

    public IslandViewModel(INavigationService nav, IUiDispatcher ui, ILogger<IslandViewModel> log)
    {
        _nav = nav;
        _ui = ui;
        _log = log;
        _nav.CurrentChanged += (_, e) => ShowModule(e.Current, e.Direction);
        ShowModule(_nav.Current, NavigationDirection.None);
    }

    /// <summary>The gear on the expanded island was pressed: whoever owns the settings window should open it.</summary>
    public event EventHandler? SettingsRequested;

    [RelayCommand] public void Next() => _nav.Next();
    [RelayCommand] public void Previous() => _nav.Previous();
    [RelayCommand] private void OpenSettings() => SettingsRequested?.Invoke(this, EventArgs.Empty);

    private void ShowModule(IIslandModule? module, NavigationDirection direction)
    {
        if (_observed is not null) _observed.CollapsedTextChanged -= OnCollapsedTextChanged;
        _observed = module;
        if (module is not null) module.CollapsedTextChanged += OnCollapsedTextChanged;

        CollapsedText = module?.CollapsedText ?? DefaultPillText;
        CurrentTitle = module?.DisplayName ?? "";
        CurrentPage = BuildPage(module, direction);
    }

    private ModulePage BuildPage(IIslandModule? module, NavigationDirection direction)
    {
        int dir = (int)direction;
        if (module is null) return new ModulePage(null, dir, "No modules enabled. Turn some on in Settings.");

        try { return new ModulePage(module.CreateView(), dir); }
        catch (Exception ex)
        {
            _log.LogError(ex, "Module {Id} failed to create its view", module.Id);
            return new ModulePage(null, dir, module.DisplayName + " failed to load");
        }
    }

    // Raised from any thread by the module.
    private void OnCollapsedTextChanged(object? sender, EventArgs e)
    {
        if (sender is not IIslandModule module) return;
        _ui.Post(() =>
        {
            if (ReferenceEquals(module, _observed)) CollapsedText = module.CollapsedText;
        });
    }
}
