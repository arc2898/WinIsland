using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using WinIsland.App.Interop;
using WinIsland.Core.Dock;
using WinIsland.Core.Models;

namespace WinIsland.App.Dock;

/// <summary>
/// The magic lamp: a transparent, click-through window over the primary monitor that draws a picture of the window
/// as horizontal strips and squeezes them into (or, backwards, pulls them out of) a dock slot. It exists only while
/// the animation runs (about 0.4 s); nothing stays in memory afterwards.
/// </summary>
internal sealed class GenieOverlay : Window
{
    private const int StripCount = 40;
    private const double ForwardMs = 430, BackwardMs = 360;

    private readonly CapturedImage _image;
    private readonly Win32.RECT _from, _target;
    private readonly bool _reverse;
    private readonly Action _done;
    private readonly Canvas _canvas = new();
    private readonly Rectangle[] _strips = new Rectangle[StripCount];
    private readonly GenieStrip[] _frame = new GenieStrip[StripCount];
    private readonly Stopwatch _clock = new();
    private double _scale = 1;
    private bool _finished;

    /// <param name="from">The window's rectangle on screen (pixels).</param>
    /// <param name="target">The dock slot the window goes into / comes out of (pixels).</param>
    /// <param name="reverse">True when the window is coming back out of the dock.</param>
    public static void Play(CapturedImage image, Win32.RECT from, Win32.RECT target, bool reverse, Action done)
    {
        try { new GenieOverlay(image, from, target, reverse, done).Show(); }
        catch { done(); }
    }

    private GenieOverlay(CapturedImage image, Win32.RECT from, Win32.RECT target, bool reverse, Action done)
    {
        _image = image; _from = from; _target = target; _reverse = reverse; _done = done;

        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Content = _canvas;
        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
        Closed += (_, _) => Finish();
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        int ex = Win32.GetWindowLong(hwnd, Win32.GWL_EXSTYLE);
        Win32.SetWindowLong(hwnd, Win32.GWL_EXSTYLE, ex | Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_NOACTIVATE | Win32.WS_EX_TRANSPARENT);
        WindowNative.MoveAndSize(hwnd, new ScreenRect(0, 0, Win32.GetSystemMetrics(0), Win32.GetSystemMetrics(1)));
        _scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        WindowNative.BringToTopmost(hwnd);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        var bmp = BitmapSource.Create(_image.Width, _image.Height, 96, 96, PixelFormats.Bgr32, null, _image.Pixels, _image.Width * 4);
        bmp.Freeze();
        for (int i = 0; i < StripCount; i++)
        {
            var brush = new ImageBrush(bmp)
            {
                Stretch = Stretch.Fill,
                ViewboxUnits = BrushMappingMode.RelativeToBoundingBox,
                Viewbox = new Rect(0, (double)i / StripCount, 1, 1.0 / StripCount),
            };
            if (brush.CanFreeze) brush.Freeze();
            var r = new Rectangle { Fill = brush, SnapsToDevicePixels = false };
            _strips[i] = r;
            _canvas.Children.Add(r);
        }
        Apply(0);
        _clock.Start();
        CompositionTarget.Rendering += OnRender;
    }

    private void OnRender(object? sender, EventArgs e)
    {
        double ms = _reverse ? BackwardMs : ForwardMs;
        double p = Math.Min(1.0, _clock.Elapsed.TotalMilliseconds / ms);
        Apply(p);
        if (p >= 1.0) Close();
    }

    private void Apply(double progress)
    {
        double t = _reverse ? 1 - progress : progress;
        DockMath.Genie(_frame, _from.Left, _from.Top, _from.Width, _from.Height,
            (_target.Left + _target.Right) / 2.0, (_target.Top + _target.Bottom) / 2.0, Math.Max(24, _target.Width * 0.8), t);
        double k = 1 / _scale;
        for (int i = 0; i < StripCount; i++)
        {
            var s = _frame[i];
            var r = _strips[i];
            Canvas.SetLeft(r, s.Left * k);
            Canvas.SetTop(r, s.Top * k);
            r.Width = Math.Max(1, s.Width * k);
            r.Height = Math.Max(1, s.Height * k);
            r.Opacity = s.Opacity;
        }
    }

    private void Finish()
    {
        if (_finished) return;
        _finished = true;
        CompositionTarget.Rendering -= OnRender;
        _done();
    }
}
