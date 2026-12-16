namespace WinIsland.App.Dock;

/// <summary>
/// DWM thumbnails of other windows drawn into one destination window of ours. DWM does the drawing and keeps it
/// live, so a thumbnail costs this process almost nothing; the owner of the set must not be a layered window.
/// </summary>
internal sealed class ThumbnailSet : IDisposable
{
    private readonly IntPtr _dest;
    private readonly Dictionary<IntPtr, IntPtr> _thumbs = new();

    public ThumbnailSet(IntPtr destination) => _dest = destination;

    public IEnumerable<IntPtr> Sources => _thumbs.Keys;

    /// <summary>The size of the source window as DWM draws it, or null when it cannot say.</summary>
    public (int Width, int Height)? SourceSize(IntPtr source)
    {
        if (!Ensure(source, out var thumb)) return null;
        return Win32.DwmQueryThumbnailSourceSize(thumb, out var s) == 0 && s.cx > 0 && s.cy > 0 ? (s.cx, s.cy) : null;
    }

    /// <summary>Draws <paramref name="source"/> into the rectangle (client pixels of the destination).</summary>
    public bool Show(IntPtr source, int left, int top, int right, int bottom, byte opacity = 255)
    {
        if (!Ensure(source, out var thumb)) return false;
        var props = new Win32.DWM_THUMBNAIL_PROPERTIES
        {
            dwFlags = Win32.DWM_TNP_RECTDESTINATION | Win32.DWM_TNP_VISIBLE | Win32.DWM_TNP_OPACITY,
            rcDestination = new Win32.RECT { Left = left, Top = top, Right = right, Bottom = bottom },
            opacity = opacity,
            fVisible = 1,
        };
        return Win32.DwmUpdateThumbnailProperties(thumb, ref props) == 0;
    }

    /// <summary>Stops drawing every source that is not in <paramref name="keep"/> (and frees its DWM resources).</summary>
    public void Retain(ICollection<IntPtr> keep)
    {
        foreach (var src in _thumbs.Keys.Where(k => !keep.Contains(k)).ToList()) Remove(src);
    }

    public void Remove(IntPtr source)
    {
        if (_thumbs.Remove(source, out var thumb)) Win32.DwmUnregisterThumbnail(thumb);
    }

    private bool Ensure(IntPtr source, out IntPtr thumb)
    {
        if (_thumbs.TryGetValue(source, out thumb)) return true;
        if (!Win32.IsWindow(source) || Win32.DwmRegisterThumbnail(_dest, source, out thumb) != 0) { thumb = IntPtr.Zero; return false; }
        _thumbs[source] = thumb;
        return true;
    }

    public void Dispose()
    {
        foreach (var t in _thumbs.Values) Win32.DwmUnregisterThumbnail(t);
        _thumbs.Clear();
    }
}
