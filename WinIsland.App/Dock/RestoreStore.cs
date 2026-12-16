using Microsoft.Win32;

namespace WinIsland.App.Dock;

/// <summary>
/// The "how it was before" values for the few system settings WinIsland changes while it runs (the taskbar's
/// auto-hide flag, the minimise animation). They live in HKCU\Software\WinIsland\Restore so that a crash, the
/// uninstaller or <c>WinIsland.exe --restore-all</c> can put things back. The first value written wins: a second start
/// after a crash must not record the already-changed state as the original.
/// </summary>
internal static class RestoreStore
{
    private const string KeyPath = @"Software\WinIsland\Restore";

    public static void SetIfAbsent(string name, int value)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(KeyPath);
            if (key.GetValue(name) is null) key.SetValue(name, value, RegistryValueKind.DWord);
        }
        catch { /* best effort */ }
    }

    public static int? Get(string name)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(KeyPath);
            return key?.GetValue(name) is int v ? v : null;
        }
        catch { return null; }
    }

    public static void Remove(string name)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(KeyPath, writable: true);
            key?.DeleteValue(name, throwOnMissingValue: false);
        }
        catch { /* best effort */ }
    }
}
