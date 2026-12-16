using System.Runtime.InteropServices;

namespace WinIsland.App.Dock;

/// <summary>Reading a string property (the AppUserModelID) from a shell property store: a window's, or a shortcut's.</summary>
internal static class PropertyStoreNative
{
    [StructLayout(LayoutKind.Sequential, Pack = 4)] public struct PROPERTYKEY { public Guid fmtid; public uint pid; }

    [StructLayout(LayoutKind.Sequential)]
    public struct PROPVARIANT { public ushort vt, r1, r2, r3; public IntPtr p; public IntPtr p2; }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PROPERTYKEY key);
        [PreserveSig] int GetValue(ref PROPERTYKEY key, out PROPVARIANT value);
        [PreserveSig] int SetValue(ref PROPERTYKEY key, ref PROPVARIANT value);
        [PreserveSig] int Commit();
    }

    [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PROPVARIANT value);

    public static readonly Guid AppUserModelFormat = new("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3");
    public const uint AppUserModelId = 5;
    private const ushort VtLpwstr = 31;

    public static string? GetString(IPropertyStore store, Guid format, uint pid)
    {
        try
        {
            var key = new PROPERTYKEY { fmtid = format, pid = pid };
            if (store.GetValue(ref key, out var value) != 0) return null;
            try { return value.vt == VtLpwstr && value.p != IntPtr.Zero ? Marshal.PtrToStringUni(value.p) : null; }
            finally { PropVariantClear(ref value); }
        }
        catch { return null; }
    }
}
