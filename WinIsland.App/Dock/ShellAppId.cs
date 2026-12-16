using System.Runtime.InteropServices;

namespace WinIsland.App.Dock;

/// <summary>
/// The AppUserModelID of a window: the id the Windows taskbar groups its buttons by (a Store app has one, so do many
/// classic apps).
/// </summary>
internal static class ShellAppId
{
    [DllImport("shell32.dll")]
    private static extern int SHGetPropertyStoreForWindow(IntPtr hwnd, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out PropertyStoreNative.IPropertyStore store);

    private static readonly Guid IidPropertyStore = new("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99");

    public static string? Get(IntPtr hwnd)
    {
        try
        {
            var iid = IidPropertyStore;
            if (SHGetPropertyStoreForWindow(hwnd, ref iid, out var store) != 0 || store is null) return null;
            try { return PropertyStoreNative.GetString(store, PropertyStoreNative.AppUserModelFormat, PropertyStoreNative.AppUserModelId); }
            finally { Marshal.ReleaseComObject(store); }
        }
        catch { return null; }
    }
}
