using Microsoft.Win32;
using WinIsland.Core.Models;

namespace WinIsland.App.Shell;

/// <summary>Light or dark: the one place that decides it, for the island and the top bar alike.</summary>
internal static class Appearance
{
    public static bool IsDark(AppTheme theme) => theme == AppTheme.Dark || (theme == AppTheme.System && IsSystemDark());

    public static bool IsSystemDark() =>
        Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                          "AppsUseLightTheme", 1) is int v && v == 0;
}
