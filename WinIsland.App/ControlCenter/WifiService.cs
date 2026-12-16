using System.Runtime.InteropServices;
using System.Text;
using WinIsland.Core.ControlCenter;

namespace WinIsland.App.ControlCenter;

internal sealed record WifiSnapshot(bool Available, string? ConnectedSsid, IReadOnlyList<WifiNetworkInfo> Networks)
{
    public static WifiSnapshot None => new(false, null, Array.Empty<WifiNetworkInfo>());
}

/// <summary>
/// Wi-Fi through the native WLAN API (not the text of netsh, which changes with the language of Windows): the networks in range,
/// the one you are on, joining a network that has a saved profile, joining a new one with its password, disconnecting.
/// Every call opens and closes its own handle on a pool thread and never throws.
/// </summary>
internal sealed class WifiService
{
    private const int FlagConnected = 1, FlagHasProfile = 2;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct WLAN_INTERFACE_INFO
    {
        public Guid InterfaceGuid;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string strInterfaceDescription;
        public int isState;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct DOT11_SSID
    {
        public uint uSSIDLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] ucSSID;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct WLAN_AVAILABLE_NETWORK
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string strProfileName;
        public DOT11_SSID dot11Ssid;
        public int dot11BssType;
        public uint uNumberOfBssids;
        public int bNetworkConnectable;
        public uint wlanNotConnectableReason;
        public uint uNumberOfPhyTypes;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8, ArraySubType = UnmanagedType.I4)] public int[] dot11PhyTypes;
        public int bMorePhyTypes;
        public uint wlanSignalQuality;
        public int bSecurityEnabled;
        public uint dot11DefaultAuthAlgorithm;
        public uint dot11DefaultCipherAlgorithm;
        public uint dwFlags;
        public uint dwReserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WLAN_CONNECTION_PARAMETERS
    {
        public int wlanConnectionMode;
        public IntPtr strProfile;
        public IntPtr pDot11Ssid;
        public IntPtr pDesiredBssidList;
        public int dot11BssType;
        public uint dwFlags;
    }

    [DllImport("wlanapi.dll")] private static extern uint WlanOpenHandle(uint clientVersion, IntPtr reserved, out uint negotiatedVersion, out IntPtr clientHandle);
    [DllImport("wlanapi.dll")] private static extern uint WlanCloseHandle(IntPtr clientHandle, IntPtr reserved);
    [DllImport("wlanapi.dll")] private static extern uint WlanEnumInterfaces(IntPtr clientHandle, IntPtr reserved, out IntPtr interfaceList);
    [DllImport("wlanapi.dll")] private static extern uint WlanGetAvailableNetworkList(IntPtr clientHandle, ref Guid interfaceGuid, uint flags, IntPtr reserved, out IntPtr list);
    [DllImport("wlanapi.dll")] private static extern uint WlanScan(IntPtr clientHandle, ref Guid interfaceGuid, IntPtr ssid, IntPtr rawData, IntPtr reserved);
    [DllImport("wlanapi.dll")] private static extern uint WlanConnect(IntPtr clientHandle, ref Guid interfaceGuid, ref WLAN_CONNECTION_PARAMETERS parameters, IntPtr reserved);
    [DllImport("wlanapi.dll")] private static extern uint WlanDisconnect(IntPtr clientHandle, ref Guid interfaceGuid, IntPtr reserved);
    [DllImport("wlanapi.dll", CharSet = CharSet.Unicode)]
    private static extern uint WlanSetProfile(IntPtr clientHandle, ref Guid interfaceGuid, uint flags, string profileXml, string? allUserSecurity,
        [MarshalAs(UnmanagedType.Bool)] bool overwrite, IntPtr reserved, out uint reasonCode);
    [DllImport("wlanapi.dll")] private static extern void WlanFreeMemory(IntPtr memory);

    /// <summary>An open WLAN session on the first Wi-Fi adapter.</summary>
    private sealed class Session : IDisposable
    {
        public IntPtr Handle;
        public Guid Adapter;

        public static Session? Open()
        {
            if (WlanOpenHandle(2, IntPtr.Zero, out _, out var handle) != 0 || handle == IntPtr.Zero) return null;
            var s = new Session { Handle = handle };
            if (WlanEnumInterfaces(handle, IntPtr.Zero, out var list) != 0 || list == IntPtr.Zero) { s.Dispose(); return null; }
            try
            {
                int count = Marshal.ReadInt32(list);
                if (count < 1) { s.Dispose(); return null; }
                int size = Marshal.SizeOf<WLAN_INTERFACE_INFO>();
                // Prefer the adapter that is connected, else the first.
                for (int i = 0; i < count; i++)
                {
                    var info = Marshal.PtrToStructure<WLAN_INTERFACE_INFO>(list + 8 + i * size);
                    if (i == 0 || info.isState == 1) s.Adapter = info.InterfaceGuid;
                    if (info.isState == 1) break;
                }
                return s;
            }
            finally { WlanFreeMemory(list); }
        }

        public void Dispose() { if (Handle != IntPtr.Zero) { WlanCloseHandle(Handle, IntPtr.Zero); Handle = IntPtr.Zero; } }
    }

    public Task<WifiSnapshot> ScanAsync(bool rescan) => Task.Run(() =>
    {
        try
        {
            using var s = Session.Open();
            if (s is null) return WifiSnapshot.None;
            var adapter = s.Adapter;
            if (rescan) WlanScan(s.Handle, ref adapter, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);

            if (WlanGetAvailableNetworkList(s.Handle, ref adapter, 0, IntPtr.Zero, out var list) != 0 || list == IntPtr.Zero)
                return new WifiSnapshot(true, null, Array.Empty<WifiNetworkInfo>());
            try
            {
                int count = Marshal.ReadInt32(list);
                int size = Marshal.SizeOf<WLAN_AVAILABLE_NETWORK>();
                var raw = new List<WifiNetworkInfo>();
                string? connected = null;
                for (int i = 0; i < count && i < 256; i++)
                {
                    var n = Marshal.PtrToStructure<WLAN_AVAILABLE_NETWORK>(list + 8 + i * size);
                    int len = (int)Math.Min(n.dot11Ssid.uSSIDLength, 32);
                    string ssid = len > 0 && n.dot11Ssid.ucSSID is not null ? Encoding.UTF8.GetString(n.dot11Ssid.ucSSID, 0, len) : "";
                    bool isConnected = (n.dwFlags & FlagConnected) != 0;
                    if (isConnected) connected = ssid;
                    raw.Add(new WifiNetworkInfo(ssid, string.IsNullOrEmpty(n.strProfileName) ? null : n.strProfileName,
                        (int)n.wlanSignalQuality, n.bSecurityEnabled != 0, isConnected, (n.dwFlags & FlagHasProfile) != 0, (int)n.dot11DefaultAuthAlgorithm));
                }
                return new WifiSnapshot(true, connected, WifiModel.Clean(raw));
            }
            finally { WlanFreeMemory(list); }
        }
        catch { return WifiSnapshot.None; }
    });

    /// <summary>Joins a network Windows already has a profile for.</summary>
    public Task<bool> ConnectKnownAsync(string profileName) => Task.Run(() =>
    {
        try
        {
            using var s = Session.Open();
            return s is not null && ConnectProfile(s, profileName);
        }
        catch { return false; }
    });

    /// <summary>Saves a profile for a new network (for the current user) and joins it.</summary>
    public Task<bool> ConnectNewAsync(string ssid, WifiSecurity security, string? password) => Task.Run(() =>
    {
        try
        {
            string? xml = WifiModel.ProfileXml(ssid, security, password);
            if (xml is null) return false;
            using var s = Session.Open();
            if (s is null) return false;
            var adapter = s.Adapter;
            // 2 = WLAN_PROFILE_USER: a profile for this user only, which needs no administrator rights
            if (WlanSetProfile(s.Handle, ref adapter, 2, xml, null, true, IntPtr.Zero, out _) != 0) return false;
            return ConnectProfile(s, ssid);
        }
        catch { return false; }
    });

    public Task DisconnectAsync() => Task.Run(() =>
    {
        try
        {
            using var s = Session.Open();
            if (s is null) return;
            var adapter = s.Adapter;
            WlanDisconnect(s.Handle, ref adapter, IntPtr.Zero);
        }
        catch { /* nothing to undo */ }
    });

    private static bool ConnectProfile(Session s, string profile)
    {
        var adapter = s.Adapter;
        IntPtr name = Marshal.StringToHGlobalUni(profile);
        try
        {
            var p = new WLAN_CONNECTION_PARAMETERS { wlanConnectionMode = 0, strProfile = name, dot11BssType = 3 };   // profile mode, any BSS type
            return WlanConnect(s.Handle, ref adapter, ref p, IntPtr.Zero) == 0;
        }
        finally { Marshal.FreeHGlobal(name); }
    }
}
