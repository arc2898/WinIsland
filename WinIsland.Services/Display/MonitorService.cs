using System.Runtime.InteropServices;
using WinIsland.Core.Interfaces;
using WinIsland.Core.Models;
using WinIsland.Services.Native;

namespace WinIsland.Services.Display;

public sealed class MonitorService : IMonitorService
{
    public IReadOnlyList<MonitorInfo> GetMonitors()
    {
        var list = new List<MonitorInfo>();
        NativeMethods.MonitorEnumProc cb = (IntPtr h, IntPtr _, ref NativeMethods.RECT __, IntPtr ___) =>
        {
            if (FromHandle(h) is { } m) list.Add(m);
            return true;
        };
        NativeMethods.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, cb, IntPtr.Zero);
        GC.KeepAlive(cb);
        return list;
    }

    public MonitorInfo Resolve(AppSettings s)
    {
        var all = GetMonitors();
        MonitorInfo? pick = s.MonitorMode switch
        {
            MonitorMode.Specific => all.FirstOrDefault(m => m.DeviceName == s.MonitorDeviceName),
            // 2 = MONITOR_DEFAULTTONEAREST
            MonitorMode.FollowActive => FromHandle(
                NativeMethods.MonitorFromWindow(NativeMethods.GetForegroundWindow(), 2)),
            _ => null
        };
        return pick ?? all.FirstOrDefault(m => m.IsPrimary) ?? all[0];
    }

    private static MonitorInfo? FromHandle(IntPtr h)
    {
        var mi = new NativeMethods.MONITORINFOEX { cbSize = Marshal.SizeOf<NativeMethods.MONITORINFOEX>() };
        if (!NativeMethods.GetMonitorInfo(h, ref mi)) return null;
        uint dpi = NativeMethods.GetDpiForMonitor(h, 0, out var dx, out _) == 0 ? dx : 96; // 0 = effective DPI
        return new(mi.szDevice, ToRect(mi.rcMonitor), ToRect(mi.rcWork), (mi.dwFlags & 1) != 0, dpi);
    }

    private static ScreenRect ToRect(NativeMethods.RECT r) => new(r.Left, r.Top, r.Right, r.Bottom);
}
