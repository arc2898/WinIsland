using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using WinIsland.Core.Dock;

namespace WinIsland.App.Dock;

/// <summary>
/// The apps the user keeps in the dock. They are stored as plain text: the path of an exe or of a shortcut, or
/// "uwp:" and the AppUserModelID of a Store app. This turns that text into something the dock can use (how to recognise
/// the app's windows, its icon, how to start it) and starts apps.
/// </summary>
internal sealed class PinnedStore
{
    public sealed record Resolved(PinnedRef Ref, IconSpec Icon, string LaunchPath, bool ViaAppsFolder);

    private const string UwpPrefix = "uwp:";
    private readonly Dictionary<string, Resolved?> _resolved = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _exeTitles = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _aumidTitles = new(StringComparer.OrdinalIgnoreCase);

    public static string UwpId(string aumid) => UwpPrefix + aumid;

    public static string PinsFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinIsland", "pins");

    public void Clear() => _resolved.Clear();

    /// <summary>Null when the thing no longer exists (the dock then simply leaves it out).</summary>
    public Resolved? Resolve(string id)
    {
        if (_resolved.TryGetValue(id, out var known)) return known;
        Resolved? r = null;
        try { r = Compute(id); } catch { r = null; }
        // A shortcut or exe that is missing right now may come back (a drive): do not remember a miss.
        if (r is not null) _resolved[id] = r;
        return r;
    }

    private Resolved? Compute(string id)
    {
        if (id.StartsWith(UwpPrefix, StringComparison.OrdinalIgnoreCase))
        {
            string aumid = id[UwpPrefix.Length..];
            return Store(id, aumid);
        }

        if (id.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
        {
            if (!File.Exists(id)) return null;
            var info = ShortcutReader.Read(id);
            if (info is null) return null;
            string title = Path.GetFileNameWithoutExtension(id);

            bool hasExe = info.Target is not null && info.Target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(info.Target);
            if (!hasExe)
                return info.Aumid is not null ? Store(id, info.Aumid, title) : null;

            var candidates = new List<string>();
            if (info.IconPath is not null && File.Exists(info.IconPath)) candidates.Add($"icon:{info.IconPath},{info.IconIndex}");
            candidates.Add(info.Target!);
            if (info.Aumid is not null) candidates.Add(AppsFolder(info.Aumid));
            return new Resolved(new PinnedRef(id, title, info.Aumid, info.Target), new IconSpec("pin:" + id, candidates), id, ViaAppsFolder: false);
        }

        if (id.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            if (!File.Exists(id)) return null;
            return new Resolved(new PinnedRef(id, ExeTitle(id), null, id), new IconSpec("exe:" + id.ToLowerInvariant(), new[] { id }), id, ViaAppsFolder: false);
        }
        return null;
    }

    private Resolved Store(string id, string aumid, string? title = null) =>
        new(new PinnedRef(id, title ?? AumidTitle(aumid), aumid, null),
            new IconSpec("aumid:" + aumid, new[] { AppsFolder(aumid) }), aumid, ViaAppsFolder: true);

    private static string AppsFolder(string aumid) => @"shell:AppsFolder\" + aumid;

    // ---- names ------------------------------------------------------------------------------

    public string ExeTitle(string exe)
    {
        if (_exeTitles.TryGetValue(exe, out var t)) return t;
        string title;
        try
        {
            var d = FileVersionInfo.GetVersionInfo(exe).FileDescription;
            title = string.IsNullOrWhiteSpace(d) ? Path.GetFileNameWithoutExtension(exe) : d.Trim();
        }
        catch { title = Path.GetFileNameWithoutExtension(exe); }
        return _exeTitles[exe] = title;
    }

    /// <summary>A Store app's name as the Start menu shows it; the id's last part when the shell does not know it.</summary>
    public string AumidTitle(string aumid)
    {
        if (_aumidTitles.TryGetValue(aumid, out var t)) return t;
        string? name = ShellNames.DisplayName(AppsFolder(aumid));
        if (string.IsNullOrWhiteSpace(name))
        {
            string tail = aumid.Contains('!') ? aumid[..aumid.IndexOf('!')] : aumid;
            name = tail.Contains('.') ? tail[(tail.LastIndexOf('.') + 1)..] : tail;
            int us = name.IndexOf('_');
            if (us > 0) name = name[..us];
        }
        return _aumidTitles[aumid] = name;
    }

    // ---- making and starting pins -----------------------------------------------------------

    /// <summary>The text to store when the user keeps this app in the dock.</summary>
    public static string? IdFor(AppGroup g)
    {
        if (g.Pin is not null) return g.Pin.Id;
        bool hostExe = g.ExePath is null || g.ExePath.EndsWith("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase);
        bool store = g.ExePath is not null && g.ExePath.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase);
        bool usableExe = !hostExe && File.Exists(g.ExePath);

        // A Store app is started by its id (its exe inside WindowsApps cannot be started directly); a classic app by its exe.
        if (!string.IsNullOrEmpty(g.Aumid) && (store || !usableExe)) return UwpId(g.Aumid);
        return usableExe ? g.ExePath : null;
    }

    public void Launch(Resolved r)
    {
        try
        {
            if (r.ViaAppsFolder)
                Process.Start(new ProcessStartInfo("explorer.exe", AppsFolder(r.LaunchPath)) { UseShellExecute = true });
            else
                Process.Start(new ProcessStartInfo(r.LaunchPath) { UseShellExecute = true });
        }
        catch { /* the app could not be started: nothing to do */ }
    }

    /// <summary>
    /// The shortcuts Windows keeps for the apps pinned to its taskbar, copied into WinIsland's own folder (so removing a pin
    /// in Windows does not remove it here), as the ids to store. Called once.
    /// </summary>
    public static List<string> ImportTaskbarPins()
    {
        var result = new List<string>();
        try
        {
            string source = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar");
            if (!Directory.Exists(source)) return result;
            Directory.CreateDirectory(PinsFolder);
            foreach (var lnk in Directory.EnumerateFiles(source, "*.lnk").OrderBy(f => File.GetCreationTimeUtc(f)))
            {
                string copy = Path.Combine(PinsFolder, Path.GetFileName(lnk));
                File.Copy(lnk, copy, overwrite: true);
                result.Add(copy);
            }
        }
        catch { /* the dock starts with what it got */ }
        return result;
    }
}

/// <summary>Display names from the shell (a Store app's name as the Start menu shows it).</summary>
internal static class ShellNames
{
    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        void BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
        void GetParent(out IShellItem parent);
        void GetDisplayName(uint sigdn, out IntPtr name);
        void GetAttributes(uint mask, out uint attributes);
        void Compare(IShellItem item, uint hint, out int order);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int SHCreateItemFromParsingName([MarshalAs(UnmanagedType.LPWStr)] string path, IntPtr bind, ref Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItem item);

    [DllImport("ole32.dll")] private static extern void CoTaskMemFree(IntPtr p);

    private static readonly Guid IidShellItem = new("43826D1E-E718-42EE-BC55-A1E261C37BFE");

    public static string? DisplayName(string parsingName)
    {
        try
        {
            var iid = IidShellItem;
            if (SHCreateItemFromParsingName(parsingName, IntPtr.Zero, ref iid, out var item) != 0 || item is null) return null;
            try
            {
                item.GetDisplayName(0, out var p);                          // SIGDN_NORMALDISPLAY
                try { return p == IntPtr.Zero ? null : Marshal.PtrToStringUni(p); }
                finally { if (p != IntPtr.Zero) CoTaskMemFree(p); }
            }
            finally { Marshal.ReleaseComObject(item); }
        }
        catch { return null; }
    }
}
