using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Extensions.Logging;
using WinIsland.Core;
using WinIsland.Core.Interfaces;
using WinIsland.Core.Models;
using WinIsland.Services.Native;

namespace WinIsland.Services.Shell;

/// <summary>
/// Finds the icon of the app behind a media session. The shell is asked first (it knows packaged apps and every app
/// with a Start menu entry by their AppUserModelId); when it does not know the id, a running process of that name
/// is looked up and its exe's icon is used. Every lookup runs on its own STA thread with a time limit, because shell
/// calls may block, and the result is cached (a failure only for a minute, since the app may start later).
/// </summary>
public sealed class AppIconProvider : IAppIconProvider
{
    private const int IconSize = 64;
    private static readonly TimeSpan LookupLimit = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan FailureMemory = TimeSpan.FromSeconds(60);

    private readonly TimeProvider _time;
    private readonly ILogger<AppIconProvider> _log;
    private readonly ConcurrentDictionary<string, Entry> _cache = new(StringComparer.OrdinalIgnoreCase);

    private sealed record Entry(IconPixels? Icon, long Stamp);

    public AppIconProvider(TimeProvider time, ILogger<AppIconProvider> log)
    {
        _time = time;
        _log = log;
    }

    public IconPixels? Get(string? appUserModelId)
    {
        if (string.IsNullOrWhiteSpace(appUserModelId)) return null;
        string key = appUserModelId.Trim();

        if (_cache.TryGetValue(key, out var known) &&
            (known.Icon is not null || _time.GetElapsedTime(known.Stamp) < FailureMemory))
            return known.Icon;

        var icon = LookUp(key);
        _cache[key] = new Entry(icon, _time.GetTimestamp());
        return icon;
    }

    private IconPixels? LookUp(string key)
    {
        IconPixels? found = null;
        var worker = new Thread(() =>
        {
            try { found = Resolve(key); }
            catch (Exception ex) { _log.LogDebug(ex, "Finding the icon of {App} failed", key); }
        })
        {
            IsBackground = true,
            Name = "WinIsland app icon",
        };
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();

        if (worker.Join(LookupLimit)) return found;

        _log.LogWarning("Finding the icon of {App} took longer than {Seconds} s; it is skipped for now", key, LookupLimit.TotalSeconds);
        return null;
    }

    private static IconPixels? Resolve(string key)
    {
        if (Path.IsPathRooted(key) && File.Exists(key) && FromShellName(key) is { } byPath) return byPath;

        if (FromShellName(@"shell:AppsFolder\" + key) is { } byId) return byId;

        if (MediaSource.ProcessName(key) is { } processName)
        {
            foreach (string exe in RunningImagePaths(processName))
                if (FromShellName(exe) is { } byProcess) return byProcess;
        }
        return null;
    }

    private static List<string> RunningImagePaths(string processName)
    {
        var paths = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        Process[] processes;
        try { processes = Process.GetProcessesByName(processName); }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { return paths; }

        foreach (var process in processes)
        {
            using (process)
            {
                if (ImagePath(process.Id) is { } path && seen.Add(path)) paths.Add(path);
            }
        }
        return paths;
    }

    private static string? ImagePath(int processId)
    {
        IntPtr handle = ShellIconNative.OpenProcess(ShellIconNative.ProcessQueryLimitedInformation, false, (uint)processId);
        if (handle == IntPtr.Zero) return null;
        try
        {
            var name = new StringBuilder(1024);
            uint size = (uint)name.Capacity;
            return ShellIconNative.QueryFullProcessImageName(handle, 0, name, ref size) ? name.ToString(0, (int)size) : null;
        }
        finally { ShellIconNative.CloseHandle(handle); }
    }

    /// <summary>The icon of a path or "shell:AppsFolder\..." name, or null when the shell has none.</summary>
    private static IconPixels? FromShellName(string name)
    {
        Guid iid = ShellIconNative.IidShellItemImageFactory;
        int hr = ShellIconNative.SHCreateItemFromParsingName(name, IntPtr.Zero, ref iid, out var factory);
        if (hr < 0 || factory is null) return null;

        try
        {
            var size = new ShellIconNative.SIZE { cx = IconSize, cy = IconSize };
            hr = factory.GetImage(size, ShellIconNative.SIIGBF.IconOnly, out IntPtr bitmap);
            if (hr < 0 || bitmap == IntPtr.Zero) return null;

            try { return ReadBitmap(bitmap); }
            finally { ShellIconNative.DeleteObject(bitmap); }
        }
        finally { Marshal.ReleaseComObject(factory); }
    }

    /// <summary>The bitmap's pixels as premultiplied BGRA, top row first, whatever kind of bitmap the shell made.</summary>
    private static IconPixels? ReadBitmap(IntPtr bitmap)
    {
        if (ShellIconNative.GetObject(bitmap, Marshal.SizeOf<ShellIconNative.BITMAP>(), out var info) == 0) return null;

        int width = info.bmWidth, height = Math.Abs(info.bmHeight);
        if (width <= 0 || height <= 0 || width > 1024 || height > 1024) return null;

        var format = new ShellIconNative.BITMAPINFO();
        format.bmiHeader.biSize = (uint)Marshal.SizeOf<ShellIconNative.BITMAPINFOHEADER>();
        format.bmiHeader.biWidth = width;
        format.bmiHeader.biHeight = -height;        // negative height: the rows come top first
        format.bmiHeader.biPlanes = 1;
        format.bmiHeader.biBitCount = 32;
        format.bmiHeader.biCompression = ShellIconNative.BiRgb;

        var pixels = new byte[width * height * 4];
        IntPtr screen = ShellIconNative.GetDC(IntPtr.Zero);
        if (screen == IntPtr.Zero) return null;
        try
        {
            int rows = ShellIconNative.GetDIBits(screen, bitmap, 0, (uint)height, pixels, ref format, ShellIconNative.DibRgbColors);
            if (rows != height) return null;
        }
        finally { ShellIconNative.ReleaseDC(IntPtr.Zero, screen); }

        byte[] premultiplied = IconPixelMath.ToPremultiplied(pixels);
        if (IconPixelMath.IsBlank(premultiplied)) return null;

        var icon = new IconPixels(width, height, premultiplied);
        return icon.IsValid ? icon : null;
    }
}
