using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace WinIsland.App.Dock;

internal sealed record ShortcutInfo(string? Target, string? Arguments, string? IconPath, int IconIndex, string? Aumid, string? Description);

/// <summary>Reads a .lnk file: where it points, which icon it names and, for Store apps, their AppUserModelID.</summary>
internal static class ShortcutReader
{
    public static ShortcutInfo? Read(string lnkPath)
    {
        object? com = null;
        try
        {
            com = new ShellLinkCom();
            ((IPersistFile)com).Load(lnkPath, 0);
            var link = (IShellLinkW)com;

            var sb = new StringBuilder(2048);
            link.GetPath(sb, sb.Capacity, IntPtr.Zero, 0);
            string? target = Clean(sb.ToString());

            sb.Clear();
            link.GetArguments(sb, sb.Capacity);
            string? args = Clean(sb.ToString());

            sb.Clear();
            link.GetIconLocation(sb, sb.Capacity, out int index);
            string? iconPath = Clean(sb.ToString());

            sb.Clear();
            link.GetDescription(sb, sb.Capacity);
            string? description = Clean(sb.ToString());

            string? aumid = com is PropertyStoreNative.IPropertyStore store
                ? PropertyStoreNative.GetString(store, PropertyStoreNative.AppUserModelFormat, PropertyStoreNative.AppUserModelId)
                : null;
            return new ShortcutInfo(target, args, iconPath, index, aumid, description);
        }
        catch { return null; }
        finally { if (com is not null && Marshal.IsComObject(com)) Marshal.ReleaseComObject(com); }
    }

    private static string? Clean(string s) => string.IsNullOrWhiteSpace(s) ? null : Environment.ExpandEnvironmentVariables(s.Trim());

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")] private class ShellLinkCom { }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int cch, IntPtr findData, uint flags);
        void GetIDList(out IntPtr pidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder name, int cch);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder dir, int cch);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder args, int cch);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);
        void GetHotkey(out short hotkey);
        void SetHotkey(short hotkey);
        void GetShowCmd(out int showCmd);
        void SetShowCmd(int showCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int cch, out int icon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path, int icon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, uint reserved);
        void Resolve(IntPtr hwnd, uint flags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("0000010b-0000-0000-C000-000000000046")]
    private interface IPersistFile
    {
        void GetClassID(out Guid classId);
        [PreserveSig] int IsDirty();
        void Load([MarshalAs(UnmanagedType.LPWStr)] string fileName, uint mode);
        void Save([MarshalAs(UnmanagedType.LPWStr)] string fileName, [MarshalAs(UnmanagedType.Bool)] bool remember);
        void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string fileName);
        void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string fileName);
    }
}
