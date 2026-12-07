using WinIsland.Core.Models;

namespace WinIsland.Core;

public static class IslandGeometry
{
    /// <summary>Places a w×h rect against the given position inside <paramref name="area"/>.</summary>
    public static ScreenRect Anchor(IslandPosition p, ScreenRect area, int w, int h, int margin)
    {
        int x = p switch
        {
            IslandPosition.TopLeft or IslandPosition.LeftEdge => area.Left + margin,
            IslandPosition.TopRight or IslandPosition.RightEdge => area.Right - w - margin,
            _ => area.Left + (area.Width - w) / 2
        };
        int y = p is IslandPosition.LeftEdge or IslandPosition.RightEdge
            ? area.Top + (area.Height - h) / 2
            : area.Top + margin;
        return new(x, y, x + w, y + h);
    }

    /// <summary>The hover-trigger strip on the physical screen edge.</summary>
    public static ScreenRect ActivationRegion(IslandPosition p, ScreenRect bounds, int zone, int band)
    {
        int cx = bounds.Left + bounds.Width / 2;
        int cy = bounds.Top + bounds.Height / 2;
        return p switch
        {
            IslandPosition.TopCenter => new(cx - band / 2, bounds.Top, cx + band / 2, bounds.Top + zone),
            IslandPosition.TopLeft   => new(bounds.Left, bounds.Top, bounds.Left + band, bounds.Top + zone),
            IslandPosition.TopRight  => new(bounds.Right - band, bounds.Top, bounds.Right, bounds.Top + zone),
            IslandPosition.LeftEdge  => new(bounds.Left, cy - band / 2, bounds.Left + zone, cy + band / 2),
            IslandPosition.RightEdge => new(bounds.Right - zone, cy - band / 2, bounds.Right, cy + band / 2),
            _ => throw new ArgumentOutOfRangeException(nameof(p))
        };
    }
}
