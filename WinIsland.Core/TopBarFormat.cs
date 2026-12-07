using System.Globalization;
using WinIsland.Core.Models;

namespace WinIsland.Core;

/// <summary>The short texts of the top bar. Pure, so the exact wording can be tested away from Windows.</summary>
public static class TopBarFormat
{
    public const string NoReading = "--";

    public static string Percent(double value) =>
        (double.IsNaN(value) ? 0 : Math.Clamp(Math.Round(value), 0, 100)).ToString("0", CultureInfo.InvariantCulture) + "%";

    public static string Cpu(double percent) => "CPU " + Percent(percent);
    public static string Ram(double percent) => "RAM " + Percent(percent);

    /// <summary>With no reading yet (null) the bar shows dashes instead of a made-up zero.</summary>
    public static string Cpu(double? percent) => percent is { } value ? Cpu(value) : "CPU " + NoReading;
    public static string Ram(double? percent) => percent is { } value ? Ram(value) : "RAM " + NoReading;

    public static string NetworkUnknown => "\u2193 " + NoReading + "   \u2191 " + NoReading;

    /// <summary>Tooltip of the memory reading: "8.4/16 GB in use".</summary>
    public static string RamDetail(ulong used, ulong total) => ResourceMath.FormatMemory(used, total) + " in use";

    public static string Network(double downBytesPerSecond, double upBytesPerSecond) =>
        "↓ " + ResourceMath.FormatRate(downBytesPerSecond) + "   ↑ " + ResourceMath.FormatRate(upBytesPerSecond);

    /// <summary>"Thu, Oct 22": the weekday and day, short enough for a bar.</summary>
    public static string ShortDate(DateTimeOffset now, CultureInfo culture) => now.ToString("ddd, MMM d", culture);

    /// <summary>First line of the now-playing chip: the title, or the artist when the player gives no title.</summary>
    public static string MusicTitle(MediaInfo info)
    {
        if (!IsBlank(info.Title)) return info.Title;
        return IsBlank(info.Artist) ? "Unknown title" : info.Artist;
    }

    /// <summary>Second line: the artist, else the app that plays it, else the album.</summary>
    public static string MusicSubtitle(MediaInfo info)
    {
        if (IsBlank(info.Title)) return IsBlank(info.SourceApp) ? "" : info.SourceApp!;   // the artist is already the title
        if (!IsBlank(info.Artist)) return info.Artist;
        if (!IsBlank(info.SourceApp)) return info.SourceApp!;
        return IsBlank(info.Album) ? "" : info.Album;
    }

    private static bool IsBlank(string? text) => string.IsNullOrWhiteSpace(text);
}
