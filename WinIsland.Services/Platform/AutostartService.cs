using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using Windows.ApplicationModel;
using WinIsland.Core.Interfaces;

namespace WinIsland.Services.Platform;

/// <summary>
/// "Start with Windows". Unpackaged builds use the per-user Run key; the MSIX build uses its declared
/// StartupTask (Windows owns that switch, and the user can also flip it in Settings > Apps > Startup).
/// </summary>
public sealed class AutostartService : IAutostartService
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "WinIsland";
    internal const string StartupTaskId = "WinIslandStartup";

    private readonly ILogger<AutostartService> _log;

    public AutostartService(ILogger<AutostartService> log) => _log = log;

    public async Task<bool> IsEnabledAsync()
    {
        try
        {
            if (PackageIdentity.IsPackaged)
            {
                var task = await StartupTask.GetAsync(StartupTaskId);
                return task.State is StartupTaskState.Enabled or StartupTaskState.EnabledByPolicy;
            }

            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(ValueName) is string command && !string.IsNullOrWhiteSpace(command);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Reading the autostart state failed");
            return false;
        }
    }

    public async Task SetEnabledAsync(bool enabled)
    {
        if (PackageIdentity.IsPackaged)
        {
            var task = await StartupTask.GetAsync(StartupTaskId);
            if (enabled) await task.RequestEnableAsync();
            else task.Disable();
            return;
        }

        using var key = Registry.CurrentUser.CreateSubKey(RunKey)
            ?? throw new InvalidOperationException("Cannot open the Run registry key.");

        if (!enabled)
        {
            key.DeleteValue(ValueName, throwOnMissingValue: false);
            return;
        }

        string? exe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe) || string.Equals(Path.GetFileNameWithoutExtension(exe), "dotnet", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Autostart needs the published WinIsland.exe (this process is hosted by dotnet.exe).");

        key.SetValue(ValueName, $"\"{exe}\"");
    }
}
