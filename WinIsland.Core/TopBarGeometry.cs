using WinIsland.Core.Models;

namespace WinIsland.Core;

/// <summary>Where the top bar and the island go, as pure arithmetic (physical pixels unless a name says DIP).</summary>
public static class TopBarGeometry
{
    /// <summary>The bar's thickness on a monitor with the given DPI (96 = 100 %). Never less than one pixel.</summary>
    public static int BarHeightPx(int heightDip, uint dpi)
    {
        uint effective = dpi == 0 ? 96u : dpi;
        return Math.Max(1, (int)Math.Round(heightDip * (double)effective / 96.0, MidpointRounding.AwayFromZero));
    }

    /// <summary>The gap between the screen's (or bar's) top edge and the island's pill, in pixels.</summary>
    public static int GapPx(uint dpi)
    {
        uint effective = dpi == 0 ? 96u : dpi;
        return (int)Math.Round(TopBarMetrics.PillGap * effective / 96.0, MidpointRounding.AwayFromZero);
    }

    /// <summary>The strip asked for: the monitor's full width, <paramref name="heightPx"/> tall, along its top edge.</summary>
    public static ScreenRect ProposeBar(ScreenRect monitorBounds, int heightPx) =>
        new(monitorBounds.Left, monitorBounds.Top, monitorBounds.Right, monitorBounds.Top + heightPx);

    /// <summary>
    /// After ABM_QUERYPOS. Windows only subtracts the space other toolbars already use and "makes no effort to preserve
    /// the rectangle's initial size", so the thickness is put back on whatever top edge it returned.
    /// </summary>
    public static ScreenRect ApproveTop(ScreenRect queried, int heightPx) =>
        new(queried.Left, queried.Top, queried.Right, queried.Top + heightPx);

    /// <summary>The island window (always its expanded size) centred on the bar, its top <paramref name="gapPx"/> below the bar's top.</summary>
    public static ScreenRect IslandWindowRect(ScreenRect bar, int width, int height, int gapPx)
    {
        int x = bar.Left + (bar.Width - width) / 2;
        int y = bar.Top + gapPx;
        return new(x, y, x + width, y + height);
    }

    /// <summary>The width, in DIPs, that the bar leaves free in its middle for the island's collapsed pill.</summary>
    public static double CenterReserveDip(double pillWidthDip, double widgetScale)
    {
        double scale = widgetScale > 0 ? widgetScale : 1.0;
        return pillWidthDip * scale + 2 * TopBarMetrics.CenterPadding;
    }

    /// <summary>
    /// Which items of a row fit in <paramref name="available"/> width. Items are admitted in priority order (lower number
    /// first, then left to right) and admission stops at the first one that does not fit, so what stays is always the
    /// most important prefix and never a gap-toothed selection. Items with no width take no space and no spacing.
    /// </summary>
    public static bool[] Fit(double available, double spacing, IReadOnlyList<double> widths, IReadOnlyList<int> priorities)
    {
        int n = widths.Count;
        var visible = new bool[n];
        if (double.IsNaN(available)) available = 0;

        var order = new List<int>(n);
        for (int i = 0; i < n; i++) if (widths[i] > 0) order.Add(i);
        order.Sort((a, b) =>
        {
            int byPriority = priorities[a].CompareTo(priorities[b]);
            return byPriority != 0 ? byPriority : a.CompareTo(b);
        });

        double used = 0;
        int shown = 0;
        foreach (int i in order)
        {
            double needed = widths[i] + (shown > 0 ? spacing : 0);
            if (used + needed > available + 0.01) break;
            visible[i] = true;
            used += needed;
            shown++;
        }
        return visible;
    }

    /// <summary>The width a set of visible items takes, spacing included.</summary>
    public static double RowWidth(double spacing, IReadOnlyList<double> widths, IReadOnlyList<bool> visible)
    {
        double used = 0;
        int shown = 0;
        for (int i = 0; i < widths.Count; i++)
        {
            if (!visible[i]) continue;
            used += widths[i] + (shown > 0 ? spacing : 0);
            shown++;
        }
        return used;
    }
}
