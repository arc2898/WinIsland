using System.IO;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using WinIsland.Core;
using WinIsland.Core.Interfaces;
using WinIsland.Core.Models;
using WinIsland.Services.Native;

namespace WinIsland.Services.Monitoring;

/// <summary>
/// Reads CPU, memory, GPU, disk, network and battery in one pass. Rates come from the difference to the
/// previous call, so call it at a steady cadence. Not thread-safe: use it from one thread at a time.
/// A "lite" sampler (the top bar's) reads only CPU, memory and network and leaves the rest empty.
/// </summary>
public sealed class ResourceSampler : IResourceSampler, IDisposable
{
    private static readonly TimeSpan SlowRefresh = TimeSpan.FromSeconds(10);

    private readonly TimeProvider _time;
    private readonly ILogger<ResourceSampler> _log;
    private readonly GpuCounter _gpu;
    private readonly string _systemDrive;
    private readonly bool _lite;

    private bool _hasCpu;
    private ulong _idle, _kernel, _user;

    private bool _hasNet;
    private long _netDown, _netUp, _netStamp;
    private NetworkInterface[] _interfaces = Array.Empty<NetworkInterface>();
    private long _interfacesAt;
    private bool _interfacesKnown;

    private bool _diskKnown;
    private long _diskAt;
    private double _diskPercent;
    private ulong _diskUsed, _diskTotal;

    public ResourceSampler(TimeProvider time, ILogger<ResourceSampler> log) : this(time, log, lite: false) { }

    internal ResourceSampler(TimeProvider time, ILogger<ResourceSampler> log, bool lite)
    {
        _time = time;
        _log = log;
        _lite = lite;
        _gpu = new GpuCounter(time, log);       // opens nothing until the first Read
        _systemDrive = Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\";
    }

    public void Reset()
    {
        _hasCpu = false;
        _hasNet = false;
    }

    public ResourceSnapshot Sample()
    {
        double cpu = SampleCpu();
        var (memPercent, memUsed, memTotal) = SampleMemory();
        var (netDown, netUp) = SampleNetwork();
        if (_lite)
            return new ResourceSnapshot(cpu, memPercent, memUsed, memTotal, null, 0, 0, 0, "", netDown, netUp, null, false, false);

        SampleDisk();
        var (battery, charging, onAc) = SampleBattery();

        return new ResourceSnapshot(
            cpu, memPercent, memUsed, memTotal, _gpu.Read(),
            _diskPercent, _diskUsed, _diskTotal, _systemDrive.TrimEnd('\\'),
            netDown, netUp, battery, charging, onAc);
    }

    private double SampleCpu()
    {
        if (!NativeMethods.GetSystemTimes(out var idle, out var kernel, out var user)) return 0;

        double cpu = _hasCpu
            ? ResourceMath.CpuPercent(_idle, _kernel, _user, idle.Ticks, kernel.Ticks, user.Ticks)
            : 0;
        _idle = idle.Ticks; _kernel = kernel.Ticks; _user = user.Ticks;
        _hasCpu = true;
        return cpu;
    }

    private static (double Percent, ulong Used, ulong Total) SampleMemory()
    {
        var status = new NativeMethods.MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<NativeMethods.MEMORYSTATUSEX>() };
        if (!NativeMethods.GlobalMemoryStatusEx(ref status) || status.ullTotalPhys == 0) return (0, 0, 0);

        ulong used = status.ullTotalPhys - status.ullAvailPhys;
        return ((double)used / status.ullTotalPhys * 100.0, used, status.ullTotalPhys);
    }

    private (double Down, double Up) SampleNetwork()
    {
        RefreshInterfaces();

        long down = 0, up = 0;
        foreach (var nic in _interfaces)
        {
            try
            {
                var stats = nic.GetIPStatistics();
                down += stats.BytesReceived;
                up += stats.BytesSent;
            }
            catch (Exception ex) when (ex is NetworkInformationException or PlatformNotSupportedException)
            {
                // an adapter vanished between enumeration and the read: the next refresh drops it
            }
        }

        double seconds = _hasNet ? _time.GetElapsedTime(_netStamp).TotalSeconds : 0;
        double rateDown = _hasNet ? ResourceMath.BytesPerSecond(_netDown, down, seconds) : 0;
        double rateUp = _hasNet ? ResourceMath.BytesPerSecond(_netUp, up, seconds) : 0;

        _netDown = down; _netUp = up;
        _netStamp = _time.GetTimestamp();
        _hasNet = true;
        return (rateDown, rateUp);
    }

    private void RefreshInterfaces()
    {
        if (_interfacesKnown && _time.GetElapsedTime(_interfacesAt) < SlowRefresh) return;
        try
        {
            _interfaces = NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => ResourceMath.IsCountedInterface(n.NetworkInterfaceType, n.OperationalStatus, n.Description))
                .ToArray();
        }
        catch (Exception ex) when (ex is NetworkInformationException or PlatformNotSupportedException)
        {
            _log.LogDebug(ex, "Listing network adapters failed");
        }
        _interfacesKnown = true;
        _interfacesAt = _time.GetTimestamp();
    }

    private void SampleDisk()
    {
        if (_diskKnown && _time.GetElapsedTime(_diskAt) < SlowRefresh) return;
        try
        {
            var drive = new DriveInfo(_systemDrive);
            _diskTotal = (ulong)Math.Max(0, drive.TotalSize);
            _diskUsed = _diskTotal - (ulong)Math.Max(0, drive.AvailableFreeSpace);
            _diskPercent = _diskTotal == 0 ? 0 : (double)_diskUsed / _diskTotal * 100.0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.LogDebug(ex, "Reading disk usage failed");
        }
        _diskKnown = true;
        _diskAt = _time.GetTimestamp();
    }

    private static (int? Percent, bool Charging, bool OnAc) SampleBattery()
    {
        if (!NativeMethods.GetSystemPowerStatus(out var p)) return (null, false, false);

        bool hasBattery = (p.BatteryFlag & 128) == 0 && p.BatteryFlag != 255 && p.BatteryLifePercent <= 100;
        return (hasBattery ? p.BatteryLifePercent : null, (p.BatteryFlag & 8) != 0, p.ACLineStatus == 1);
    }

    public void Dispose() => _gpu.Dispose();
}
