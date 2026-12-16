using Microsoft.Extensions.Logging;
using WinIsland.Core.Interfaces;
using WinIsland.Core.Models;

namespace WinIsland.App.Shell;

/// <summary>
/// Applies the settings that live outside the app: "Start with Windows". The settings file is the source of
/// truth, so at startup the registry (or StartupTask) is brought in line with it, not the other way round.
/// </summary>
internal sealed class SettingsEffects
{
    private readonly ISettingsService _settings;
    private readonly IAutostartService _autostart;
    private readonly ILogger<SettingsEffects> _log;
    private bool _lastAutostart;

    public SettingsEffects(ISettingsService settings, IAutostartService autostart, ILogger<SettingsEffects> log)
    {
        _settings = settings;
        _autostart = autostart;
        _log = log;
    }

    public async Task StartAsync()
    {
        _lastAutostart = _settings.Current.StartWithWindows;
        await ApplyAutostartAsync(_lastAutostart, onlyIfDifferent: true);
        _settings.Changed += OnChanged;
    }

    private void OnChanged(object? sender, AppSettings s)
    {
        if (s.StartWithWindows == _lastAutostart) return;
        _lastAutostart = s.StartWithWindows;
        _ = ApplyAutostartAsync(s.StartWithWindows, onlyIfDifferent: false);
    }

    private async Task ApplyAutostartAsync(bool enabled, bool onlyIfDifferent)
    {
        try
        {
            if (onlyIfDifferent && await _autostart.IsEnabledAsync() == enabled) return;
            await _autostart.SetEnabledAsync(enabled);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Could not {Action} start with Windows", enabled ? "enable" : "disable");
        }
    }
}
