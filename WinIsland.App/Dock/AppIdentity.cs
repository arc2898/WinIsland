using System.IO;

namespace WinIsland.App.Dock;

/// <summary>Who a window really belongs to. For a Store app that is the app inside the frame, not the frame host.</summary>
internal sealed record AppIdentity(string? Aumid, string ExePath, bool Uwp);

/// <summary>
/// Works out the identity of a window: its AppUserModelID, the exe it really runs from, and whether it is a Store (UWP) window,
/// whose top-level window is a frame owned by ApplicationFrameHost with the real app in a CoreWindow inside it.
/// Answers are remembered per window handle (they do not change), so a window is looked at once.
/// </summary>
internal sealed class AppIdentityResolver
{
    private readonly Dictionary<IntPtr, AppIdentity?> _cache = new();

    public AppIdentity? Resolve(IntPtr hwnd, string frameExe)
    {
        if (_cache.TryGetValue(hwnd, out var known)) return known;
        var identity = Compute(hwnd, frameExe);
        // A window that is still starting may not show its app yet: do not remember an incomplete answer for Store windows.
        if (identity is not { Uwp: true, Aumid: null }) _cache[hwnd] = identity;
        return identity;
    }

    public void Forget(IntPtr hwnd) => _cache.Remove(hwnd);

    /// <summary>Drops answers for windows that no longer exist.</summary>
    public void Prune(ICollection<IntPtr> alive)
    {
        foreach (var gone in _cache.Keys.Where(k => !alive.Contains(k)).ToList()) _cache.Remove(gone);
    }

    private static AppIdentity? Compute(IntPtr hwnd, string frameExe)
    {
        string? aumid = ShellAppId.Get(hwnd);
        if (Win32.GetClass(hwnd) != WindowFilter.UwpFrameClass)
            return new AppIdentity(aumid, frameExe, Uwp: false);

        // A Store window: find the CoreWindow inside the frame, which belongs to the app's own process.
        IntPtr core = IntPtr.Zero;
        Win32.EnumChildWindows(hwnd, (child, _) =>
        {
            if (Win32.GetClass(child) == "Windows.UI.Core.CoreWindow") { core = child; return false; }
            return true;
        }, IntPtr.Zero);

        string exe = frameExe;
        if (core != IntPtr.Zero)
        {
            exe = Win32.GetExePath(core) ?? frameExe;
            aumid ??= ShellAppId.Get(core);
        }
        return new AppIdentity(aumid, exe, Uwp: true);
    }

    /// <summary>The exe file name without its extension (for display when nothing better is known).</summary>
    public static string Stem(string exePath) => Path.GetFileNameWithoutExtension(exePath);
}
