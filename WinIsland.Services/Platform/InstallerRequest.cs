using Microsoft.Win32;

namespace WinIsland.Services.Platform;

/// <summary>
/// What setup leaves for the app to pick up. The "Start WinIsland when I sign in" task cannot simply write the Run key:
/// the settings file is the source of truth for that switch, so the app would take the key out again at its next start.
/// Setup therefore also leaves a one-shot request here, and the app turns it into the setting.
/// </summary>
public static class InstallerRequest
{
    public const string DefaultKeyPath = @"Software\WinIsland";
    public const string StartWithWindowsValue = "EnableStartWithWindows";

    /// <summary>
    /// True when setup asked for "Start with Windows". The request is removed whatever it said, so it is applied
    /// once and a later change of mind in the settings is not overruled at every start.
    /// </summary>
    public static bool TakeStartWithWindows(string keyPath = DefaultKeyPath)
    {
        using var key = Registry.CurrentUser.OpenSubKey(keyPath, writable: true);
        if (key is null) return false;

        object? value = key.GetValue(StartWithWindowsValue);
        if (value is null) return false;

        key.DeleteValue(StartWithWindowsValue, throwOnMissingValue: false);
        return value is int requested && requested != 0;
    }
}
