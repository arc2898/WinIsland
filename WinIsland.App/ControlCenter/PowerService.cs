using System.Diagnostics;
using System.Runtime.InteropServices;
using WinIsland.Core.ControlCenter;

namespace WinIsland.App.ControlCenter;

/// <summary>The battery, and lock / sleep / restart / shut down / sign out.</summary>
internal static class PowerService
{
    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEM_POWER_STATUS
    {
        public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag;
        public int BatteryLifeTime, BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll")] private static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS status);
    [DllImport("user32.dll")] private static extern bool LockWorkStation();
    [DllImport("user32.dll")] private static extern bool ExitWindowsEx(uint flags, uint reason);
    [DllImport("powrprof.dll")] private static extern bool SetSuspendState([MarshalAs(UnmanagedType.Bool)] bool hibernate, [MarshalAs(UnmanagedType.Bool)] bool force, [MarshalAs(UnmanagedType.Bool)] bool disableWakeEvent);

    public static BatteryInfo GetBattery()
    {
        try
        {
            return GetSystemPowerStatus(out var s) ? PowerModel.FromStatus(s.ACLineStatus, s.BatteryFlag, s.BatteryLifePercent) : BatteryInfo.None;
        }
        catch { return BatteryInfo.None; }
    }

    public static void Run(PowerAction action)
    {
        try
        {
            switch (action)
            {
                case PowerAction.Lock: LockWorkStation(); break;
                case PowerAction.Sleep: SetSuspendState(false, false, false); break;
                case PowerAction.SignOut: ExitWindowsEx(0, 0); break;                                       // EWX_LOGOFF
                case PowerAction.Restart: Process.Start(new ProcessStartInfo("shutdown.exe", "/r /t 0") { CreateNoWindow = true, UseShellExecute = false }); break;
                case PowerAction.ShutDown: Process.Start(new ProcessStartInfo("shutdown.exe", "/s /t 0") { CreateNoWindow = true, UseShellExecute = false }); break;
            }
        }
        catch { /* nothing sensible to do */ }
    }

    /// <summary>Opens a page of Windows Settings (ms-settings:...), or any other URI the shell knows.</summary>
    public static void OpenUri(string uri)
    {
        try { Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true }); }
        catch { /* no handler */ }
    }
}
