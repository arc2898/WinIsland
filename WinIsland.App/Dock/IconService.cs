using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WinIsland.Core.Dock;

namespace WinIsland.App.Dock;

/// <summary>
/// App icons for the dock. Each icon is looked up through a list of places, best first (a Store app's tile, the icon a
/// shortcut names, the exe's own icon, and last the icon the window itself uses), on one background STA thread, and kept
/// as a frozen bitmap. A lookup that fails is retried after a minute, and the dock shows a coloured letter in the
/// meantime, so a slot is never blank.
/// </summary>
internal sealed class IconService : IDisposable
{
    private static readonly TimeSpan RetryAfter = TimeSpan.FromSeconds(60);

    [StructLayout(LayoutKind.Sequential)] private struct SIZE { public int cx, cy; }

    [ComImport, Guid("BCC18B79-BA16-442F-80C4-8A59C30C463B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory { [PreserveSig] int GetImage(SIZE size, uint flags, out IntPtr bitmap); }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int SHCreateItemFromParsingName([MarshalAs(UnmanagedType.LPWStr)] string path, IntPtr bind, ref Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory factory);

    private static readonly Guid IidFactory = new("BCC18B79-BA16-442F-80C4-8A59C30C463B");

    private readonly Dispatcher _ui;
    private readonly Dictionary<string, ImageSource> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTime> _failed = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _queued = new(StringComparer.OrdinalIgnoreCase);
    private readonly BlockingCollection<(IconSpec Spec, int Px)> _queue = new();
    private readonly Thread _worker;

    public IconService(Dispatcher ui)
    {
        _ui = ui;
        _worker = new Thread(Run) { IsBackground = true, Name = "WinIsland icons" };
        _worker.SetApartmentState(ApartmentState.STA);
        _worker.Start();
    }

    /// <summary>An icon arrived (or every place failed: null). Raised on the UI thread.</summary>
    public event Action<string, ImageSource?>? Loaded;

    /// <summary>The icon if it is already loaded; otherwise null, and it is loaded in the background.</summary>
    public ImageSource? TryGet(IconSpec spec, int px)
    {
        if (_cache.TryGetValue(spec.Key, out var img)) return img;
        if (_failed.TryGetValue(spec.Key, out var when) && DateTime.UtcNow - when < RetryAfter) return null;
        if (_queued.Add(spec.Key)) _queue.Add((spec, px));
        return null;
    }

    /// <summary>The icon is not available (so far): show the letter.</summary>
    public bool HasFailed(string key) => !_cache.ContainsKey(key) && _failed.ContainsKey(key);

    public string State(string key) => _cache.ContainsKey(key) ? "loaded" : _failed.ContainsKey(key) ? "failed" : _queued.Contains(key) ? "pending" : "not requested";

    /// <summary>Forget everything (the icon size changed).</summary>
    public void Clear()
    {
        _cache.Clear();
        _failed.Clear();
    }

    private void Run()
    {
        foreach (var (spec, px) in _queue.GetConsumingEnumerable())
        {
            ImageSource? image = null;
            try { image = LoadFirst(spec, px); } catch { /* try again later */ }
            _ui.BeginInvoke(() =>
            {
                _queued.Remove(spec.Key);
                if (image is not null) { _cache[spec.Key] = image; _failed.Remove(spec.Key); }
                else _failed[spec.Key] = DateTime.UtcNow;
                Loaded?.Invoke(spec.Key, image);
            });
        }
    }

    // ---- the lookup -------------------------------------------------------------------------

    private static ImageSource? LoadFirst(IconSpec spec, int px)
    {
        foreach (var candidate in spec.Candidates)
        {
            var img = LoadCandidate(candidate, px, out _);
            if (img is not null) return img;
        }
        return spec.WindowHandle != 0 ? FromWindow(new IntPtr(spec.WindowHandle)) : null;
    }

    /// <summary>One place to look: "icon:path,index" or anything the shell can parse (a path, shell:AppsFolder\id).</summary>
    public static ImageSource? LoadCandidate(string candidate, int px, out string detail)
    {
        detail = "";
        try
        {
            if (candidate.StartsWith("icon:", StringComparison.OrdinalIgnoreCase))
            {
                var text = candidate[5..];
                int comma = text.LastIndexOf(',');
                string path = comma > 0 ? text[..comma] : text;
                int index = comma > 0 && int.TryParse(text[(comma + 1)..], out var i) ? i : 0;
                var icons = new IntPtr[1];
                uint got = Win32.PrivateExtractIcons(path, index, px, px, icons, new uint[1], 1, 0);
                detail = $"PrivateExtractIcons -> {got}";
                if (got == 0 || got == uint.MaxValue || icons[0] == IntPtr.Zero) return null;
                try { return FromHIcon(icons[0], px); }
                finally { Win32.DestroyIcon(icons[0]); }
            }

            var iid = IidFactory;
            int hr = SHCreateItemFromParsingName(candidate, IntPtr.Zero, ref iid, out var factory);
            if (hr != 0) { detail = $"SHCreateItemFromParsingName 0x{hr:X8}"; return null; }
            try
            {
                // 0x04 = SIIGBF_ICONONLY: the icon, not a thumbnail of the file
                hr = factory.GetImage(new SIZE { cx = px, cy = px }, 0x04, out var hbitmap);
                if (hr != 0 || hbitmap == IntPtr.Zero) { detail = $"GetImage 0x{hr:X8}"; return null; }
                try
                {
                    var src = Imaging.CreateBitmapSourceFromHBitmap(hbitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                    src.Freeze();
                    detail = $"ok {src.PixelWidth}x{src.PixelHeight}";
                    return src;
                }
                finally { Win32.DeleteObject(hbitmap); }
            }
            finally { Marshal.ReleaseComObject(factory); }
        }
        catch (Exception ex) { detail = ex.GetType().Name + ": " + ex.Message; return null; }
    }

    /// <summary>The icon the window itself shows in its title bar, asked politely (a hung window must not block us).</summary>
    private static ImageSource? FromWindow(IntPtr hwnd)
    {
        foreach (var kind in new[] { 1, 2, 0 })     // ICON_BIG, ICON_SMALL2, ICON_SMALL
        {
            Win32.SendMessageTimeout(hwnd, Win32.WM_GETICON, (IntPtr)kind, IntPtr.Zero, Win32.SMTO_ABORTIFHUNG, 150, out var icon);
            if (icon != IntPtr.Zero) return FromHIcon(icon, 64);
        }
        var cls = Win32.GetClassLongPtr(hwnd, Win32.GCLP_HICON);
        return cls != IntPtr.Zero ? FromHIcon(cls, 64) : null;
    }

    private static ImageSource FromHIcon(IntPtr hicon, int px)
    {
        var src = Imaging.CreateBitmapSourceFromHIcon(hicon, Int32Rect.Empty, BitmapSizeOptions.FromWidthAndHeight(px, px));
        src.Freeze();
        return src;
    }

    public void Dispose() => _queue.CompleteAdding();
}
