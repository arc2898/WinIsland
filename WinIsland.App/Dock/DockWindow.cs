using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using WinIsland.App.Interop;
using WinIsland.Core.Dock;
using WinIsland.Core.Models;

namespace WinIsland.App.Dock;

/// <summary>
/// The dock itself: a translucent pill of icons that grow smoothly under the pointer, a label above the icon you point
/// at, dots under running apps, and slots for minimised windows. A layered, non-activating window like the island.
/// Slots are kept between updates (only what changed is touched), the animation runs only while something moves, and
/// an icon that is not loaded yet shows a coloured letter, so no slot is ever blank.
/// A minimised window that is still drawing (parked) gets an empty slot here; a <see cref="ThumbHost"/> with its live
/// thumbnail sits on top of it. UI thread only.
/// </summary>
internal sealed class DockWindow : Window
{
    private const double PadX = 12, PadY = 9, SlotGap = 5, DotRoom = 10, DividerWidth = 19;

    private sealed class Slot
    {
        public DockItem Item = null!;
        public FrameworkElement Root = null!;
        public FrameworkElement? IconHost;                    // what grows under the pointer
        public Image? Image;
        public FrameworkElement? Glyph;
        public StackPanel? Dots;
        public int DotCount = -1;
        public bool DotActive;
        public readonly ScaleTransform Scale = new(1, 1);
        public double Current = 1;
    }

    private readonly Border _pill = new();
    private readonly StackPanel _row = new() { Orientation = Orientation.Horizontal };
    private readonly Canvas _overlay = new() { IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Top };
    private readonly Border _label = new();
    private readonly TextBlock _labelText = new();
    private List<Slot> _slots = new();
    private int _icon = 48;
    private double _maxScale = 1.6;
    private double _headroom;
    private double? _hoverX;
    private bool _rendering;
    private Slot? _hoverSlot;
    private (int X, int Y, int W, int H) _placed;

    public DockWindow()
    {
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;

        _pill.Child = _row;
        _pill.CornerRadius = new CornerRadius(22);
        _pill.Background = new SolidColorBrush(Color.FromArgb(0xC8, 0x22, 0x24, 0x29));
        _pill.BorderBrush = new SolidColorBrush(Color.FromArgb(0x44, 0xFF, 0xFF, 0xFF));
        _pill.BorderThickness = new Thickness(1);
        _pill.Padding = new Thickness(PadX, PadY, PadX, PadY);
        _pill.Height = _icon + PadY * 2 + DotRoom + 2;
        _pill.HorizontalAlignment = HorizontalAlignment.Center;
        _pill.VerticalAlignment = VerticalAlignment.Bottom;

        _labelText.Foreground = Brushes.White;
        _labelText.FontSize = 13;
        _label.Child = _labelText;
        _label.Padding = new Thickness(10, 4, 10, 4);
        _label.CornerRadius = new CornerRadius(8);
        _label.Background = new SolidColorBrush(Color.FromArgb(0xE0, 0x1E, 0x20, 0x24));
        _label.Visibility = Visibility.Collapsed;
        _overlay.Children.Add(_label);

        var grid = new Grid();
        grid.Children.Add(_pill);
        grid.Children.Add(_overlay);
        Content = grid;

        _row.MouseMove += (_, e) => { _hoverX = e.GetPosition(_row).X; UpdateHover(); StartRendering(); };
        _row.MouseLeave += (_, _) =>
        {
            _hoverX = null;
            _label.Visibility = Visibility.Collapsed;
            SetHover(null);
            StartRendering();
        };
        SourceInitialized += (_, _) => WindowNative.MakeToolWindowNoActivate(new WindowInteropHelper(this).Handle);
    }

    public IntPtr Hwnd => new WindowInteropHelper(this).EnsureHandle();

    /// <summary>The pill's height in pixels at the current scale (what the strip reserved for the dock has to cover).</summary>
    public int PillHeightPx => (int)Math.Ceiling((_icon + PadY * 2 + DotRoom + 2) * DpiScale);
    public double DpiScale => VisualTreeHelper.GetDpi(this).DpiScaleX;
    public int IconSize => _icon;

    public event Action<DockItem>? ItemClicked;
    public event Action<DockItem>? ItemMiddleClicked;
    public event Action<DockItem>? ItemMenuRequested;
    public event Action<DockItem?>? HoverChanged;

    public void Configure(int iconSize, double magnification)
    {
        int icon = Math.Clamp(iconSize, 32, 72);
        double mag = Math.Clamp(magnification, 1.0, 2.0);
        if (icon != _icon || Math.Abs(mag - _maxScale) > 0.001)
        {
            _slots = new List<Slot>();
            _row.Children.Clear();                    // slots are built again at the new size
        }
        _icon = icon;
        _maxScale = mag;
        _headroom = _icon * (_maxScale - 1) + 40;
        _pill.Height = _icon + PadY * 2 + DotRoom + 2;
    }

    // ---- the items --------------------------------------------------------------------------

    /// <summary>Brings the dock in line with <paramref name="items"/>. Returns true when slots came, went or changed size.</summary>
    public bool SetItems(IReadOnlyList<DockItem> items, Func<IconSpec?, ImageSource?> icon)
    {
        bool structural = false;
        var existing = new Dictionary<string, Slot>();
        foreach (var s in _slots) existing.TryAdd(s.Item.SlotKey, s);
        var seen = new HashSet<string>();
        var next = new List<Slot>(items.Count);
        foreach (var item in items)
        {
            if (!seen.Add(item.SlotKey)) continue;                  // never two slots for one thing
            if (existing.Remove(item.SlotKey, out var slot))
            {
                if (Update(slot, item, icon)) structural = true;
            }
            else
            {
                slot = Create(item, icon);
                structural = true;
            }
            next.Add(slot);
        }
        if (existing.Count > 0) structural = true;

        if (!next.SequenceEqual(_slots) || _row.Children.Count != next.Count)
        {
            _row.Children.Clear();
            foreach (var s in next) _row.Children.Add(s.Root);
        }
        _slots = next;
        _pill.Height = _icon + PadY * 2 + DotRoom + 2;
        return structural;
    }

    /// <summary>An icon arrived after its slot was built.</summary>
    public void SetIcon(string iconKey, ImageSource? source)
    {
        foreach (var s in _slots)
        {
            if (s.Image is null || s.Item.Icon is null || !string.Equals(s.Item.Icon.Key, iconKey, StringComparison.OrdinalIgnoreCase)) continue;
            if (source is not null)
            {
                s.Image.Source = source;
                if (s.Glyph is not null) s.Glyph.Visibility = Visibility.Collapsed;
            }
        }
    }

    private Slot Create(DockItem item, Func<IconSpec?, ImageSource?> icon)
    {
        var slot = new Slot { Item = item };
        switch (item.Kind)
        {
            case DockItemKind.Divider:
                slot.Root = new Rectangle
                {
                    Width = 1, Height = _icon * 0.8, VerticalAlignment = VerticalAlignment.Bottom,
                    Margin = new Thickness((DividerWidth - 1) / 2, 0, (DividerWidth - 1) / 2, DotRoom),
                    Fill = new SolidColorBrush(Color.FromArgb(0x66, 0xFF, 0xFF, 0xFF)),
                };
                return slot;

            case DockItemKind.Tile when item.Live:
            {
                var (w, _) = TileLayout.TileSize(item.Aspect, _icon);
                slot.Root = new Border
                {
                    Width = w + SlotGap * 2, Height = _icon + DotRoom, Background = Brushes.Transparent,
                    Child = new Border
                    {
                        Width = w, Height = _icon, CornerRadius = new CornerRadius(8), VerticalAlignment = VerticalAlignment.Top,
                        Background = new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)),
                    },
                };
                break;
            }

            default:
            {
                var host = new Grid
                {
                    Width = _icon, Height = _icon, VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Center,
                    RenderTransformOrigin = new Point(0.5, 1), RenderTransform = slot.Scale,
                };
                FrameworkElement glyph;
                Image? image = null;
                if (item.Kind == DockItemKind.ControlCenter)
                {
                    glyph = BuildControlCenterIcon();                         // drawn, not loaded: two switches
                }
                else
                {
                    glyph = BuildGlyph(item);
                    image = new Image { Stretch = Stretch.Uniform };
                    RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
                }
                host.Children.Add(glyph);
                if (image is not null) host.Children.Add(image);
                if (item.Kind == DockItemKind.Tile)                          // minimised but not drawing: the icon, dimmed
                    host.Opacity = 0.7;

                if (image is not null && icon(item.Icon) is { } src) { image.Source = src; glyph.Visibility = Visibility.Collapsed; }

                var dots = new StackPanel
                {
                    Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 1),
                };
                var root = new Grid { Width = _icon + SlotGap * 2, Height = _icon + DotRoom, Background = Brushes.Transparent };
                root.Children.Add(host);
                root.Children.Add(dots);
                slot.Root = root; slot.IconHost = host; slot.Image = image; slot.Glyph = glyph; slot.Dots = dots;
                break;
            }
        }

        var captured = slot;
        slot.Root.MouseUp += (_, e) =>
        {
            switch (e.ChangedButton)
            {
                case MouseButton.Left: ItemClicked?.Invoke(captured.Item); break;
                case MouseButton.Middle: ItemMiddleClicked?.Invoke(captured.Item); break;
                case MouseButton.Right: ItemMenuRequested?.Invoke(captured.Item); break;
            }
        };
        UpdateDots(slot, item);
        return slot;
    }

    /// <summary>Applies what changed in an existing slot; true when its size changed.</summary>
    private bool Update(Slot slot, DockItem item, Func<IconSpec?, ImageSource?> icon)
    {
        bool resized = false;
        if (item.Kind == DockItemKind.Tile && item.Live && slot.Root is Border b && b.Child is Border inner)
        {
            var (w, _) = TileLayout.TileSize(item.Aspect, _icon);
            if (Math.Abs(inner.Width - w) > 0.5) { inner.Width = w; b.Width = w + SlotGap * 2; resized = true; }
        }
        slot.Item = item;
        if (slot.Image is not null && slot.Image.Source is null && item.Icon is not null)
        {
            var src = icon(item.Icon);
            if (src is not null) { slot.Image.Source = src; if (slot.Glyph is not null) slot.Glyph.Visibility = Visibility.Collapsed; }
        }
        UpdateDots(slot, item);
        return resized;
    }

    private static void UpdateDots(Slot slot, DockItem item)
    {
        if (slot.Dots is null) return;
        int count = item.Running ? Math.Clamp(item.WindowCount, 1, 3) : 0;
        if (item.Kind == DockItemKind.Tile) count = 0;
        if (slot.DotCount == count && slot.DotActive == item.Active) return;
        slot.DotCount = count; slot.DotActive = item.Active;
        slot.Dots.Children.Clear();
        for (int i = 0; i < count; i++)
            slot.Dots.Children.Add(new Ellipse
            {
                Width = 4, Height = 4, Margin = new Thickness(1.5, 0, 1.5, 0), Fill = Brushes.White, Opacity = item.Active ? 1.0 : 0.65,
            });
    }

    /// <summary>The stand-in for an icon that has not loaded (or cannot): a coloured rounded square with the app's first letter.</summary>
    private FrameworkElement BuildGlyph(DockItem item)
    {
        int hue = IconFallback.Hue(item.Icon?.Key ?? item.Key);
        var (r, g, b) = FromHsl(hue, 0.45, 0.42);
        var border = new Border
        {
            CornerRadius = new CornerRadius(_icon * 0.22),
            Background = new SolidColorBrush(Color.FromRgb(r, g, b)),
            Child = new TextBlock
            {
                Text = IconFallback.Glyph(item.Title), Foreground = Brushes.White, FontWeight = FontWeights.SemiBold,
                FontSize = _icon * 0.5, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            },
        };
        return border;
    }

    /// <summary>The Control Center's icon, drawn: a dark rounded square with two switches, one on and one off.</summary>
    private FrameworkElement BuildControlCenterIcon()
    {
        double s = _icon;
        var grid = new Grid();
        grid.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(s * 0.22),
            Background = new LinearGradientBrush(Color.FromRgb(0x62, 0x65, 0x72), Color.FromRgb(0x2E, 0x30, 0x38), 90),
        });
        var canvas = new Canvas { Width = s, Height = s };
        double w = s * 0.58, h = s * 0.2, x = (s - w) / 2;
        AddSwitch(canvas, x, s * 0.26, w, h, on: true);
        AddSwitch(canvas, x, s * 0.54, w, h, on: false);
        grid.Children.Add(canvas);
        return grid;
    }

    private static void AddSwitch(Canvas canvas, double x, double y, double w, double h, bool on)
    {
        var track = new Border
        {
            Width = w, Height = h, CornerRadius = new CornerRadius(h / 2),
            Background = on ? Brushes.White : new SolidColorBrush(Color.FromArgb(0x66, 0xFF, 0xFF, 0xFF)),
        };
        Canvas.SetLeft(track, x); Canvas.SetTop(track, y);
        canvas.Children.Add(track);
        double d = h * 0.72;
        var knob = new Ellipse { Width = d, Height = d, Fill = on ? new SolidColorBrush(Color.FromRgb(0x2E, 0x30, 0x38)) : Brushes.White };
        Canvas.SetLeft(knob, on ? x + w - d - h * 0.14 : x + h * 0.14);
        Canvas.SetTop(knob, y + (h - d) / 2);
        canvas.Children.Add(knob);
    }

    private static (byte R, byte G, byte B) FromHsl(double h, double s, double l)
    {
        double c = (1 - Math.Abs(2 * l - 1)) * s, x = c * (1 - Math.Abs(h / 60 % 2 - 1)), m = l - c / 2;
        (double r, double g, double b) = h switch
        {
            < 60 => (c, x, 0.0), < 120 => (x, c, 0.0), < 180 => (0.0, c, x),
            < 240 => (0.0, x, c), < 300 => (x, 0.0, c), _ => (c, 0.0, x),
        };
        return ((byte)((r + m) * 255), (byte)((g + m) * 255), (byte)((b + m) * 255));
    }

    // ---- placement --------------------------------------------------------------------------

    /// <summary>
    /// Sizes the window to its content and puts it at the bottom centre of the monitor, its pill <paramref name="gapPx"/> above
    /// <paramref name="bottomLimitPx"/>. Returns the pill's rectangle in pixels.
    /// </summary>
    public Win32.RECT PlaceAtBottom(Win32.RECT monitor, int bottomLimitPx, int gapPx)
    {
        var hwnd = Hwnd;
        double sx = DpiScale;
        _pill.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double extra = _icon * (_maxScale - 1) / 2 + 8;
        Width = _pill.DesiredSize.Width + extra * 2;
        Height = _headroom + _pill.Height;
        _overlay.Height = _headroom;

        int wPx = (int)Math.Ceiling(Width * sx), hPx = (int)Math.Ceiling(Height * sx);
        int x = monitor.Left + (monitor.Width - wPx) / 2;
        int y = bottomLimitPx - gapPx - hPx;
        if (_placed != (x, y, wPx, hPx))
        {
            _placed = (x, y, wPx, hPx);
            WindowNative.MoveAndSize(hwnd, new ScreenRect(x, y, x + wPx, y + hPx));
        }
        UpdateLayout();
        return PillRectPx();
    }

    public Win32.RECT PillRectPx()
    {
        double sx = DpiScale;
        var tl = _pill.PointToScreen(new Point(0, 0));
        return new Win32.RECT
        {
            Left = (int)Math.Round(tl.X), Top = (int)Math.Round(tl.Y),
            Right = (int)Math.Round(tl.X + _pill.ActualWidth * sx), Bottom = (int)Math.Round(tl.Y + _pill.ActualHeight * sx),
        };
    }

    /// <summary>The icon area of a slot in screen pixels (as it is when nothing is magnified), or null when it is not laid out.</summary>
    public Win32.RECT? SlotRectPx(string slotKey)
    {
        var s = _slots.FirstOrDefault(x => x.Item.SlotKey == slotKey);
        if (s is null || PresentationSource.FromVisual(s.Root) is null || s.Root.ActualWidth <= SlotGap * 2) return null;
        double sx = DpiScale;
        var tl = s.Root.PointToScreen(new Point(SlotGap, 0));
        double w = s.Root.ActualWidth - SlotGap * 2, h = s.Root.ActualHeight - DotRoom;
        return new Win32.RECT
        {
            Left = (int)Math.Round(tl.X), Top = (int)Math.Round(tl.Y),
            Right = (int)Math.Round(tl.X + w * sx), Bottom = (int)Math.Round(tl.Y + h * sx),
        };
    }

    // ---- pointer ----------------------------------------------------------------------------

    private double CenterX(Slot s) => s.Root.TranslatePoint(new Point(s.Root.ActualWidth / 2, 0), _row).X;

    private Slot? SlotAt(double x)
    {
        foreach (var s in _slots)
        {
            double left = s.Root.TranslatePoint(new Point(0, 0), _row).X;
            if (x >= left && x < left + s.Root.ActualWidth) return s.Item.Kind == DockItemKind.Divider ? null : s;
        }
        return null;
    }

    private void UpdateHover()
    {
        if (_hoverX is not double x) return;
        SetHover(SlotAt(x));
    }

    private void SetHover(Slot? slot)
    {
        if (slot == _hoverSlot) return;
        _hoverSlot = slot;
        HoverChanged?.Invoke(slot?.Item);
    }

    private void StartRendering()
    {
        if (_rendering) return;
        _rendering = true;
        CompositionTarget.Rendering += OnRendering;
    }

    /// <summary>One animation step: icons ease towards their target size. Stops by itself when everything has settled.</summary>
    private void OnRendering(object? sender, EventArgs e)
    {
        bool moving = false;
        Slot? nearest = null;
        double best = double.MaxValue;
        foreach (var s in _slots)
        {
            if (s.IconHost is null) continue;
            double target = 1;
            if (_hoverX is double hx)
            {
                double d = hx - CenterX(s);
                target = DockMath.Magnify(d, _icon * 2.0, _maxScale);
                if (Math.Abs(d) < best) { best = Math.Abs(d); nearest = s; }
            }
            double diff = target - s.Current;
            if (Math.Abs(diff) > 0.003) { s.Current += diff * 0.4; moving = true; }
            else s.Current = target;
            s.Scale.ScaleX = s.Scale.ScaleY = s.Current;
            Panel.SetZIndex(s.Root, (int)(s.Current * 100));      // the icon you point at is drawn over its neighbours
        }

        if (_hoverX is not null && nearest is not null && best < _icon * 0.9) ShowLabel(nearest);
        else _label.Visibility = Visibility.Collapsed;

        if (!moving && _hoverX is null)
        {
            CompositionTarget.Rendering -= OnRendering;
            _rendering = false;
        }
    }

    private void ShowLabel(Slot s)
    {
        _labelText.Text = s.Item.Title;
        if (string.IsNullOrEmpty(s.Item.Title)) { _label.Visibility = Visibility.Collapsed; return; }
        _label.Visibility = Visibility.Visible;
        _label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var origin = _row.TranslatePoint(new Point(CenterX(s), 0), (UIElement)Content);
        double iconTop = _headroom + PadY + 1 + _icon * (1 - s.Current);
        Canvas.SetLeft(_label, Math.Max(0, origin.X - _label.DesiredSize.Width / 2));
        Canvas.SetTop(_label, Math.Max(0, iconTop - _label.DesiredSize.Height - 6));
    }

    /// <summary>A context menu next to a slot. A null header is a separator.</summary>
    public void ShowMenu(DockItem anchor, IEnumerable<(string? Header, Action? Run)> items)
    {
        var menu = new ContextMenu();
        foreach (var (header, run) in items)
        {
            if (header is null) { menu.Items.Add(new Separator()); continue; }
            var mi = new MenuItem { Header = header };
            if (run is not null) mi.Click += (_, _) => run();
            menu.Items.Add(mi);
        }
        if (menu.Items.Count == 0) return;
        var slot = _slots.FirstOrDefault(s => s.Item.SlotKey == anchor.SlotKey);
        menu.PlacementTarget = slot?.Root ?? this;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Top;
        menu.IsOpen = true;
    }
}
