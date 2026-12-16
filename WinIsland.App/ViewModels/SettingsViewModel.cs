using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WinIsland.App.ControlCenter;
using WinIsland.App.Dock;
using WinIsland.Core;
using WinIsland.Core.Input;
using WinIsland.Core.Interfaces;
using WinIsland.Core.Models;
using WinIsland.Services.Plugins;
using WinIsland.Services.Settings;

namespace WinIsland.App.ViewModels;

public sealed record Choice<T>(T Value, string Label);

public sealed record MonitorChoice(MonitorMode Mode, string? Device, string Label);

public sealed partial class ModuleToggle : ObservableObject
{
    private readonly Action<ModuleToggle> _changed;

    public ModuleToggle(string id, string name, bool enabled, Action<ModuleToggle> changed)
    {
        Id = id;
        Name = name;
        _isEnabled = enabled;       // field on purpose: loading must not report a change
        _changed = changed;
    }

    public string Id { get; }
    public string Name { get; }

    [ObservableProperty] private bool _isEnabled;

    partial void OnIsEnabledChanged(bool value) => _changed(this);
}

/// <summary>
/// Every control writes straight through to <see cref="ISettingsService"/>, which applies it at once and saves
/// shortly after; there is no Save button. Text boxes that hold a risky value (hotkey, colour) apply when they
/// lose focus, so half-typed values never reach the system.
/// </summary>
public sealed partial class SettingsViewModel : ObservableObject, IDisposable
{
    private readonly ISettingsService _settings;
    private readonly INavigationService _nav;
    private readonly IUiDispatcher _ui;
    private bool _syncing;
    private bool _selfUpdate;

    // Dock, Stage Manager, Control Center
    [ObservableProperty] private bool _dockEnabled = true;
    [ObservableProperty] private bool _dockOwnMode = true;            // WinIsland's own dock (true) or only effects on the Windows taskbar (false)
    [ObservableProperty] private double _dockIconSize = 48;
    [ObservableProperty] private double _dockMagnification = 160;     // per cent
    [ObservableProperty] private bool _dockReserveSpace = true;
    [ObservableProperty] private bool _dockMagicLamp = true;
    [ObservableProperty] private bool _dockLiveMinimize = true;
    [ObservableProperty] private bool _autoHideWindowsTaskbar;
    [ObservableProperty] private bool _stageManager;
    [ObservableProperty] private bool _showControlCenterButton = true;
    [ObservableProperty] private bool _showControlCenterInDock = true;
    [ObservableProperty] private string _controlCenterHotkey = "";
    [ObservableProperty] private string _controlCenterHotkeyStatus = "";
    [ObservableProperty] private string _dockActionStatus = "";

    public SettingsViewModel(ISettingsService settings, INavigationService nav, IMonitorService monitors, IUiDispatcher ui)
    {
        _settings = settings;
        _nav = nav;
        _ui = ui;

        var choices = new List<MonitorChoice>
        {
            new(MonitorMode.Primary, null, "Primary monitor"),
            new(MonitorMode.FollowActive, null, "Follow the active window"),
        };
        int number = 1;
        foreach (var m in monitors.GetMonitors())
        {
            choices.Add(new MonitorChoice(MonitorMode.Specific, m.DeviceName,
                $"Display {number++}: {m.Bounds.Width}\u00D7{m.Bounds.Height}" + (m.IsPrimary ? " (primary)" : "")));
        }
        Monitors = choices;

        Reload();
        _settings.Changed += OnSettingsChanged;
    }

    public IReadOnlyList<Choice<IslandPosition>> Positions { get; } = new Choice<IslandPosition>[]
    {
        new(IslandPosition.TopCenter, "Top center"), new(IslandPosition.TopLeft, "Top left"),
        new(IslandPosition.TopRight, "Top right"), new(IslandPosition.LeftEdge, "Left edge"),
        new(IslandPosition.RightEdge, "Right edge"),
    };

    public IReadOnlyList<Choice<AppTheme>> Themes { get; } = new Choice<AppTheme>[]
    {
        new(AppTheme.System, "Follow Windows"), new(AppTheme.Dark, "Dark"), new(AppTheme.Light, "Light"),
    };

    public IReadOnlyList<Choice<int>> RotationChoices { get; } = new Choice<int>[]
    {
        new(5, "Every 5 seconds"), new(10, "Every 10 seconds"), new(30, "Every 30 seconds"), new(60, "Every 60 seconds"),
    };

    public IReadOnlyList<Choice<ClockHourFormat>> ClockFormats { get; } = new Choice<ClockHourFormat>[]
    {
        new(ClockHourFormat.System, "Follow Windows"), new(ClockHourFormat.Hour12, "12-hour"), new(ClockHourFormat.Hour24, "24-hour"),
    };

    public IReadOnlyList<MonitorChoice> Monitors { get; }
    public ObservableCollection<ModuleToggle> Modules { get; } = new();

    public string VersionText { get; } =
        "WinIsland " + (typeof(SettingsViewModel).Assembly.GetName().Version?.ToString(3) ?? "1.0.0");

    [ObservableProperty] private IslandPosition _position;
    [ObservableProperty] private AppTheme _theme;
    [ObservableProperty] private MonitorChoice? _selectedMonitor;
    [ObservableProperty] private double _opacityPercent;
    [ObservableProperty] private double _scalePercent;
    [ObservableProperty] private double _cornerRadius;
    [ObservableProperty] private string _accentText = "";
    [ObservableProperty] private string _accentStatus = "";
    [ObservableProperty] private bool _animationsEnabled;
    [ObservableProperty] private bool _alwaysShowPill;
    [ObservableProperty] private bool _autoRotate;
    [ObservableProperty] private int _rotationSeconds;
    [ObservableProperty] private double _activationZonePx;
    [ObservableProperty] private double _activationDwellMs;
    [ObservableProperty] private bool _alwaysOnTop;
    [ObservableProperty] private bool _suppressInFullscreen;
    [ObservableProperty] private bool _notificationsEnabled;
    [ObservableProperty] private string _hotkey = "";
    [ObservableProperty] private string _hotkeyStatus = "";
    [ObservableProperty] private ClockHourFormat _clockFormat;
    [ObservableProperty] private bool _clockShowSeconds;
    [ObservableProperty] private bool _startWithWindows;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(IslandIsFree))] private bool _topBarEnabled;
    [ObservableProperty] private double _topBarHeight;
    [ObservableProperty] private double _topBarOpacityPercent;
    [ObservableProperty] private bool _topBarReserveSpace;
    [ObservableProperty] private bool _topBarShowClock;
    [ObservableProperty] private bool _topBarShowMusic;
    [ObservableProperty] private bool _topBarShowStats;

    /// <summary>
    /// True while the island floats free on the screen. On the top bar its position, its edge strip and its pill setting
    /// do not apply (the island sits in the middle of the bar, its pill always there), so those controls are disabled.
    /// </summary>
    public bool IslandIsFree => !TopBarEnabled;

    partial void OnPositionChanged(IslandPosition value) => Push(s => s with { Position = value });
    partial void OnThemeChanged(AppTheme value) => Push(s => s with { Theme = value });
    partial void OnOpacityPercentChanged(double value) => Push(s => s with { Opacity = value / 100.0 });
    partial void OnScalePercentChanged(double value) => Push(s => s with { Scale = value / 100.0 });
    partial void OnCornerRadiusChanged(double value) => Push(s => s with { CornerRadius = Math.Round(value) });
    partial void OnAnimationsEnabledChanged(bool value) => Push(s => s with { AnimationsEnabled = value });
    partial void OnAlwaysShowPillChanged(bool value) => Push(s => s with { AlwaysShowPill = value });
    partial void OnAutoRotateChanged(bool value) => Push(s => s with { AutoRotate = value });
    partial void OnRotationSecondsChanged(int value) => Push(s => s with { RotationSeconds = value });
    partial void OnActivationZonePxChanged(double value) => Push(s => s with { ActivationZonePx = (int)Math.Round(value) });
    partial void OnActivationDwellMsChanged(double value) => Push(s => s with { ActivationDwellMs = (int)Math.Round(value) });
    partial void OnAlwaysOnTopChanged(bool value) => Push(s => s with { AlwaysOnTop = value });
    partial void OnSuppressInFullscreenChanged(bool value) => Push(s => s with { SuppressInFullscreen = value });
    partial void OnNotificationsEnabledChanged(bool value) => Push(s => s with { NotificationsEnabled = value });
    partial void OnClockFormatChanged(ClockHourFormat value) => Push(s => s with { ClockFormat = value });
    partial void OnClockShowSecondsChanged(bool value) => Push(s => s with { ClockShowSeconds = value });
    partial void OnStartWithWindowsChanged(bool value) => Push(s => s with { StartWithWindows = value });
    partial void OnTopBarEnabledChanged(bool value) => Push(s => s with { TopBarEnabled = value });
    partial void OnTopBarHeightChanged(double value) => Push(s => s with { TopBarHeight = (int)Math.Round(value) });
    partial void OnTopBarOpacityPercentChanged(double value) => Push(s => s with { TopBarOpacity = value / 100.0 });
    partial void OnTopBarReserveSpaceChanged(bool value) => Push(s => s with { TopBarReserveSpace = value });

    partial void OnDockEnabledChanged(bool value) => Push(s => s with { DockEnabled = value });
    partial void OnDockOwnModeChanged(bool value) => Push(s => s with { DockMode = value ? DockMode.Own : DockMode.Taskbar });
    partial void OnDockIconSizeChanged(double value) => Push(s => s with { DockIconSize = (int)Math.Round(value) });
    partial void OnDockMagnificationChanged(double value) => Push(s => s with { DockMagnification = Math.Round(value) / 100.0 });
    partial void OnDockReserveSpaceChanged(bool value) => Push(s => s with { DockReserveSpace = value });
    partial void OnDockMagicLampChanged(bool value) => Push(s => s with { DockMagicLamp = value });
    partial void OnDockLiveMinimizeChanged(bool value) => Push(s => s with { DockLiveMinimize = value });
    partial void OnAutoHideWindowsTaskbarChanged(bool value) => Push(s => s with { AutoHideWindowsTaskbar = value });
    partial void OnStageManagerChanged(bool value) => Push(s => s with { StageManager = value });
    partial void OnShowControlCenterButtonChanged(bool value) => Push(s => s with { ShowControlCenterButton = value });
    partial void OnShowControlCenterInDockChanged(bool value) => Push(s => s with { ShowControlCenterInDock = value });

    partial void OnControlCenterHotkeyChanged(string value)
    {
        if (_syncing) return;
        if (string.IsNullOrWhiteSpace(value))
        {
            ControlCenterHotkeyStatus = "Off";
            Push(s => s with { ControlCenterHotkey = null });
        }
        else if (HotkeyParser.TryParse(value, out _))
        {
            string text = value.Trim();
            ControlCenterHotkeyStatus = "Applied";
            Push(s => s with { ControlCenterHotkey = text });
        }
        else ControlCenterHotkeyStatus = "Use at least one modifier and a key, like Ctrl+Alt+C";
    }

    [RelayCommand]
    private void OpenControlCenter() => ControlCenterController.Current?.Toggle();

    /// <summary>Writes everything about the dock that helps when it misbehaves into a text file and opens it.</summary>
    [RelayCommand]
    private void WriteDockReport()
    {
        try
        {
            var dock = DockController.Current;
            if (dock is null) { DockActionStatus = "The dock is not running."; return; }
            Start("notepad.exe", $"\"{dock.WriteReport()}\"");
            DockActionStatus = "Report written.";
        }
        catch (Exception ex) { DockActionStatus = "Could not write the report: " + ex.Message; }
    }

    /// <summary>Shows the Windows taskbar again if an older build hid it, and puts its auto-hide setting back.</summary>
    [RelayCommand]
    private void RepairTaskbar()
    {
        SystemTweaks.RepairTaskbar(null);
        DockActionStatus = "The Windows taskbar was put back on screen.";
    }

    /// <summary>Fills the dock again with the apps pinned to the Windows taskbar.</summary>
    [RelayCommand]
    private void ReimportPinnedApps()
    {
        _ = _settings.UpdateAsync(s => s with { DockSeeded = false, DockPinned = new List<string>() });
        DockActionStatus = "Pinned apps are being imported from the Windows taskbar.";
    }
    partial void OnTopBarShowClockChanged(bool value) => Push(s => s with { TopBarShowClock = value });
    partial void OnTopBarShowMusicChanged(bool value) => Push(s => s with { TopBarShowMusic = value });
    partial void OnTopBarShowStatsChanged(bool value) => Push(s => s with { TopBarShowStats = value });

    partial void OnSelectedMonitorChanged(MonitorChoice? value)
    {
        if (value is not null) Push(s => s with { MonitorMode = value.Mode, MonitorDeviceName = value.Device });
    }

    partial void OnAccentTextChanged(string value)
    {
        if (_syncing) return;
        if (string.IsNullOrWhiteSpace(value))
        {
            AccentStatus = "Using the Windows accent colour";
            Push(s => s with { CustomAccentHex = null });
        }
        else if (ColorParser.TryParseHex(value, out _, out byte r, out byte g, out byte b))
        {
            string hex = $"#{r:X2}{g:X2}{b:X2}";
            AccentStatus = "Custom colour " + hex;
            Push(s => s with { CustomAccentHex = hex });
        }
        else AccentStatus = "Not a colour. Use something like #4CC2FF";
    }

    partial void OnHotkeyChanged(string value)
    {
        if (_syncing) return;
        if (string.IsNullOrWhiteSpace(value))
        {
            HotkeyStatus = "Off";
            Push(s => s with { GlobalHotkey = null });
        }
        else if (HotkeyParser.TryParse(value, out _))
        {
            string text = value.Trim();
            HotkeyStatus = "Applied";
            Push(s => s with { GlobalHotkey = text });
        }
        else HotkeyStatus = "Use at least one modifier and a key, like Ctrl+Alt+I";
    }

    [RelayCommand] private void OpenPluginsFolder() => OpenFolder(PluginLoader.DefaultDirectory);

    [RelayCommand]
    private void OpenLogsFolder() => OpenFolder(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinIsland", "logs"));

    [RelayCommand]
    private void OpenSettingsFile()
    {
        string path = JsonSettingsService.DefaultPath;
        if (File.Exists(path)) Start("explorer.exe", $"/select,\"{path}\"");
        else OpenFolder(Path.GetDirectoryName(path)!);
    }

    [RelayCommand]
    private void ResetToDefaults()
    {
        var answer = MessageBox.Show("Reset every setting to its default?", "WinIsland",
            MessageBoxButton.OKCancel, MessageBoxImage.Question);
        if (answer != MessageBoxResult.OK) return;

        _ = _settings.UpdateAsync(_ => new AppSettings());   // Changed fires, and Reload runs from it
    }

    private static void OpenFolder(string path)
    {
        Directory.CreateDirectory(path);
        Start(path, null);
    }

    private static void Start(string file, string? arguments)
    {
        try { Process.Start(new ProcessStartInfo(file, arguments ?? "") { UseShellExecute = true }); }
        catch (Exception) { /* nothing sensible to do: no handler for folders, or Explorer is gone */ }
    }

    private void Push(Func<AppSettings, AppSettings> change)
    {
        if (_syncing) return;
        _selfUpdate = true;      // UpdateAsync raises Changed before it returns; ignore our own echo
        try { _ = _settings.UpdateAsync(change); }
        finally { _selfUpdate = false; }
    }

    private void OnSettingsChanged(object? sender, AppSettings settings)
    {
        if (_selfUpdate) return;
        _ui.Post(Reload);
    }

    /// <summary>Copies the current settings into the controls without writing anything back.</summary>
    private void Reload()
    {
        _syncing = true;
        try
        {
            var s = _settings.Current;
            Position = s.Position;
            Theme = s.Theme;
            SelectedMonitor = Monitors.FirstOrDefault(m => m.Mode == s.MonitorMode
                                  && (m.Mode != MonitorMode.Specific || m.Device == s.MonitorDeviceName))
                              ?? Monitors[0];
            OpacityPercent = Math.Round(s.Opacity * 100);
            ScalePercent = Math.Round(s.Scale * 100);
            CornerRadius = s.CornerRadius;
            AccentText = s.CustomAccentHex ?? "";
            AccentStatus = s.CustomAccentHex is null ? "Using the Windows accent colour" : "Custom colour " + s.CustomAccentHex;
            AnimationsEnabled = s.AnimationsEnabled;
            AlwaysShowPill = s.AlwaysShowPill;
            AutoRotate = s.AutoRotate;
            RotationSeconds = RotationChoices.Any(c => c.Value == s.RotationSeconds) ? s.RotationSeconds : 10;
            ActivationZonePx = s.ActivationZonePx;
            ActivationDwellMs = s.ActivationDwellMs;
            AlwaysOnTop = s.AlwaysOnTop;
            SuppressInFullscreen = s.SuppressInFullscreen;
            NotificationsEnabled = s.NotificationsEnabled;
            Hotkey = s.GlobalHotkey ?? "";
            HotkeyStatus = string.IsNullOrEmpty(s.GlobalHotkey) ? "Off" : "Applied";
            ClockFormat = s.ClockFormat;
            ClockShowSeconds = s.ClockShowSeconds;
            StartWithWindows = s.StartWithWindows;
            TopBarEnabled = s.TopBarEnabled;
            TopBarHeight = s.TopBarHeight;
            TopBarOpacityPercent = Math.Round(s.TopBarOpacity * 100);
            TopBarReserveSpace = s.TopBarReserveSpace;
            DockEnabled = s.DockEnabled;
            DockOwnMode = s.DockMode == DockMode.Own;
            DockIconSize = s.DockIconSize;
            DockMagnification = Math.Round(s.DockMagnification * 100);
            DockReserveSpace = s.DockReserveSpace;
            DockMagicLamp = s.DockMagicLamp;
            DockLiveMinimize = s.DockLiveMinimize;
            AutoHideWindowsTaskbar = s.AutoHideWindowsTaskbar;
            StageManager = s.StageManager;
            ShowControlCenterButton = s.ShowControlCenterButton;
            ShowControlCenterInDock = s.ShowControlCenterInDock;
            ControlCenterHotkey = s.ControlCenterHotkey ?? "";
            ControlCenterHotkeyStatus = string.IsNullOrEmpty(s.ControlCenterHotkey) ? "Off" : "Applied";
            TopBarShowClock = s.TopBarShowClock;
            TopBarShowMusic = s.TopBarShowMusic;
            TopBarShowStats = s.TopBarShowStats;

            Modules.Clear();
            var enabled = new HashSet<string>(s.EnabledModuleIds, StringComparer.OrdinalIgnoreCase);
            foreach (var module in _nav.AllModules)
                Modules.Add(new ModuleToggle(module.Id, module.DisplayName, enabled.Contains(module.Id), OnModuleToggled));
        }
        finally { _syncing = false; }
    }

    private void OnModuleToggled(ModuleToggle toggle)
    {
        if (_syncing) return;
        var ids = Modules.Where(m => m.IsEnabled).Select(m => m.Id).ToList();
        Push(s => s with { EnabledModuleIds = ids });
    }

    public void Dispose() => _settings.Changed -= OnSettingsChanged;
}
