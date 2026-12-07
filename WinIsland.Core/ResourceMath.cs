using System.Globalization;
using System.Net.NetworkInformation;

namespace WinIsland.Core;

/// <summary>Pure helpers for the resource monitor, so the maths can be unit-tested away from Windows.</summary>
public static class ResourceMath
{
    /// <summary>
    /// CPU busy percentage between two GetSystemTimes samples (100 ns ticks).
    /// Kernel time includes idle time, so busy = (kernel + user - idle) / (kernel + user).
    /// </summary>
    public static double CpuPercent(ulong idle0, ulong kernel0, ulong user0, ulong idle1, ulong kernel1, ulong user1)
    {
        ulong idle = idle1 - idle0, kernel = kernel1 - kernel0, user = user1 - user0;
        ulong total = kernel + user;
        if (total == 0) return 0;
        double busy = (double)(total - Math.Min(idle, total)) / total * 100.0;
        return Math.Clamp(busy, 0, 100);
    }

    /// <summary>Rate between two cumulative counters; a counter that went backwards (reset) gives 0.</summary>
    public static double BytesPerSecond(long previous, long current, double elapsedSeconds)
        => elapsedSeconds <= 0 || current < previous ? 0 : (current - previous) / elapsedSeconds;

    /// <summary>
    /// GPU utilisation from "GPU Engine" counter instances. Instance names look like
    /// <c>pid_1234_luid_0x00000000_0x0000A1B2_phys_0_eng_0_engtype_3D</c>. One physical engine's load is the sum
    /// over all processes, and the GPU is as busy as its busiest engine (this is what Task Manager shows).
    /// </summary>
    public static double? GpuPercent(IEnumerable<KeyValuePair<string, double>> instances)
    {
        Dictionary<string, double>? engines = null;
        foreach (var (name, value) in instances)
        {
            int i = name.IndexOf("_luid_", StringComparison.Ordinal);
            if (i < 0 || double.IsNaN(value) || value < 0) continue;

            engines ??= new Dictionary<string, double>();
            string engine = name[(i + 1)..];
            engines[engine] = engines.GetValueOrDefault(engine) + value;
        }
        return engines is null ? null : Math.Clamp(engines.Values.Max(), 0, 100);
    }

    /// <summary>Whether an adapter's traffic should be counted (skips loopback, tunnels and virtual switches).</summary>
    public static bool IsCountedInterface(NetworkInterfaceType type, OperationalStatus status, string description)
    {
        if (status != OperationalStatus.Up) return false;
        if (type is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) return false;
        foreach (var word in VirtualAdapterWords)
            if (description.Contains(word, StringComparison.OrdinalIgnoreCase)) return false;
        return true;
    }

    private static readonly string[] VirtualAdapterWords = { "Virtual", "Pseudo", "Hyper-V", "VMware", "Loopback" };

    public static string FormatBytes(double bytes)
    {
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        int i = 0;
        while (bytes >= 1024 && i < units.Length - 1) { bytes /= 1024; i++; }
        string number = i == 0 ? bytes.ToString("0", CultureInfo.InvariantCulture)
            : bytes >= 100 ? bytes.ToString("0", CultureInfo.InvariantCulture)
            : bytes >= 10 ? bytes.ToString("0.#", CultureInfo.InvariantCulture)
            : bytes.ToString("0.##", CultureInfo.InvariantCulture);
        return number + " " + units[i];
    }

    public static string FormatRate(double bytesPerSecond) => FormatBytes(bytesPerSecond) + "/s";

    /// <summary>"8.4/16 GB" (binary gigabytes, the way Task Manager reports them).</summary>
    public static string FormatMemory(ulong used, ulong total)
    {
        const double Gib = 1024.0 * 1024 * 1024;
        return (used / Gib).ToString("0.0", CultureInfo.InvariantCulture) + "/" +
               (total / Gib).ToString("0.#", CultureInfo.InvariantCulture) + " GB";
    }

    /// <summary>"3:07" or "1:02:09".</summary>
    public static string FormatClock(TimeSpan t)
    {
        if (t < TimeSpan.Zero) t = TimeSpan.Zero;
        return t.TotalHours >= 1
            ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}"
            : $"{t.Minutes}:{t.Seconds:00}";
    }

    /// <summary>Maps values to polyline points inside a width x height box, newest value on the right.</summary>
    public static List<(double X, double Y)> SparklinePoints(IReadOnlyList<double> values, int capacity,
        double maximum, double width, double height)
    {
        var points = new List<(double X, double Y)>(values.Count);
        if (values.Count == 0 || capacity < 2 || width <= 0 || height <= 0) return points;

        double max = maximum > 0 ? maximum : Math.Max(1e-9, values.Max());
        double step = width / (capacity - 1);
        double x0 = width - step * (values.Count - 1);       // right-align: the newest sample touches the right edge

        for (int i = 0; i < values.Count; i++)
        {
            double v = double.IsNaN(values[i]) ? 0 : Math.Clamp(values[i], 0, max);
            points.Add((x0 + i * step, height - v / max * height));
        }
        return points;
    }
}
