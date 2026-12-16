using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using WinIsland.App.Interop;
using WinIsland.Core.Dock;
using WinIsland.Core.Models;

namespace WinIsland.App.Dock;

/// <summary>
/// The window previews above a dock icon: one card per window of the app, with its title, a close button and a live
/// DWM thumbnail (DWM draws it and keeps it up to date, so it costs this process nothing). It is an ordinary non-layered
/// window, because DWM does not draw thumbnails into layered ones. The app's icon sits behind each thumbnail, so a window
/// DWM has nothing to show for still gets a card with a picture. It never takes the focus. UI thread only.
/// </summary>
internal sealed class PreviewWindow : Window
{
    public sealed record Card(long Handle, string Title, IconSpec? Icon, bool Minimized, bool Live);

    private const double CardWidth = 212, BodyHeight = 126;

    private sealed class CardView
    {
        public Card Card = null!;
        public Border Root = null!;
        public Border Body = null!;
        public Image Image = null!;
        public Border CloseButton = null!;
    }

    private readonly StackPanel _cards = new() { Orientation = Orientation.Horizontal };
    private readonly List<CardView> _views = new();
    private ThumbnailSet? _thumbs;
    private Func<IconSpec?, ImageSource?> _icon = _ => null;

    public PreviewWindow()
    {
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = false;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Background = new SolidColorBrush(Color.FromRgb(0x20, 0x22, 0x26));

        var root = new Border
        {
            Padding = new Thickness(8),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF)),
            Background = Background,
            Child = _cards,
        };
        root.MouseEnter += (_, _) => PointerOver?.Invoke(true);
        root.MouseLeave += (_, _) => PointerOver?.Invoke(false);
        Content = root;

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            WindowNative.MakeToolWindowNoActivate(hwnd);
            _thumbs = new ThumbnailSet(hwnd);
            int round = 2;                                                    // DWMWCP_ROUND: Windows 11 rounds the corners
            Win32.DwmSetWindowAttribute(hwnd, 33, ref round, sizeof(int));
        };
    }

    public event Action<long>? Chosen;
    public event Action<long>? CloseRequested;
    public event Action<bool>? PointerOver;

    public double DpiScale => VisualTreeHelper.GetDpi(this).DpiScaleX;

    /// <summary>Shows the cards above <paramref name="anchorPx"/> (a dock slot, in screen pixels).</summary>
    public void Present(IReadOnlyList<Card> cards, Win32.RECT anchorPx, Win32.RECT monitorPx, Func<IconSpec?, ImageSource?> icon)
    {
        _icon = icon;
        BuildCards(cards);

        _cards.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double sx = DpiScale;
        Width = _cards.DesiredSize.Width + 18;
        Height = _cards.DesiredSize.Height + 18;
        int wPx = (int)Math.Ceiling(Width * sx), hPx = (int)Math.Ceiling(Height * sx);
        int x = (anchorPx.Left + anchorPx.Right) / 2 - wPx / 2;
        x = Math.Clamp(x, monitorPx.Left + 8, Math.Max(monitorPx.Left + 8, monitorPx.Right - wPx - 8));
        int y = anchorPx.Top - hPx - (int)(14 * sx);

        if (!IsVisible) Show();
        WindowNative.MoveAndSize(new WindowInteropHelper(this).Handle, new ScreenRect(x, y, x + wPx, y + hPx));
        WindowNative.BringToTopmost(new WindowInteropHelper(this).Handle);
        UpdateLayout();
        RegisterThumbnails();
        Dispatcher.BeginInvoke(RegisterThumbnails, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    public void SetIcon(string iconKey, ImageSource? source)
    {
        if (source is null) return;
        foreach (var v in _views)
            if (v.Card.Icon is not null && string.Equals(v.Card.Icon.Key, iconKey, StringComparison.OrdinalIgnoreCase)) v.Image.Source = source;
    }

    public void Dismiss()
    {
        _thumbs?.Retain(new HashSet<IntPtr>());           // nothing is composed while the preview is away
        if (IsVisible) Hide();
    }

    private void BuildCards(IReadOnlyList<Card> cards)
    {
        _cards.Children.Clear();
        _views.Clear();
        foreach (var card in cards)
        {
            var v = new CardView { Card = card };
            long handle = card.Handle;

            var icon = new Image { Width = 16, Height = 16, Source = _icon(card.Icon), Margin = new Thickness(0, 0, 6, 0) };
            RenderOptions.SetBitmapScalingMode(icon, BitmapScalingMode.HighQuality);
            var title = new TextBlock
            {
                Text = card.Title, Foreground = Brushes.White, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
            };
            v.CloseButton = new Border
            {
                Width = 22, Height = 22, CornerRadius = new CornerRadius(5), Background = Brushes.Transparent, Visibility = Visibility.Hidden,
                Child = new TextBlock { Text = "\u2715", Foreground = Brushes.White, FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            };
            v.CloseButton.MouseEnter += (_, _) => v.CloseButton.Background = new SolidColorBrush(Color.FromArgb(0xB0, 0xC4, 0x2B, 0x1C));
            v.CloseButton.MouseLeave += (_, _) => v.CloseButton.Background = Brushes.Transparent;
            v.CloseButton.MouseLeftButtonUp += (_, e) => { e.Handled = true; CloseRequested?.Invoke(handle); };

            var header = new Grid { Height = 24, Margin = new Thickness(2, 0, 0, 4) };
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(icon, 0); Grid.SetColumn(title, 1); Grid.SetColumn(v.CloseButton, 2);
            header.Children.Add(icon); header.Children.Add(title); header.Children.Add(v.CloseButton);

            // Behind the thumbnail: the app's big icon, so a window with nothing to show is not an empty box.
            v.Image = new Image { Width = 48, Height = 48, Source = _icon(card.Icon), Opacity = 0.85 };
            RenderOptions.SetBitmapScalingMode(v.Image, BitmapScalingMode.HighQuality);
            v.Body = new Border
            {
                Width = CardWidth - 12, Height = BodyHeight, CornerRadius = new CornerRadius(6),
                Background = new SolidColorBrush(Color.FromRgb(0x16, 0x18, 0x1B)), Child = v.Image,
            };

            var stack = new StackPanel();
            stack.Children.Add(header);
            stack.Children.Add(v.Body);
            v.Root = new Border
            {
                Width = CardWidth, Padding = new Thickness(6), CornerRadius = new CornerRadius(8), Margin = new Thickness(2),
                Background = Brushes.Transparent, Child = stack, Cursor = Cursors.Hand,
            };
            v.Root.MouseEnter += (_, _) => { v.Root.Background = new SolidColorBrush(Color.FromArgb(0x2C, 0xFF, 0xFF, 0xFF)); v.CloseButton.Visibility = Visibility.Visible; };
            v.Root.MouseLeave += (_, _) => { v.Root.Background = Brushes.Transparent; v.CloseButton.Visibility = Visibility.Hidden; };
            v.Root.MouseLeftButtonUp += (_, _) => Chosen?.Invoke(handle);

            _cards.Children.Add(v.Root);
            _views.Add(v);
        }
    }

    /// <summary>Points DWM at each card's body: the window's own picture, as large as fits and in its own proportions.</summary>
    private void RegisterThumbnails()
    {
        if (_thumbs is null || !IsVisible) return;
        double s = DpiScale;
        var keep = new HashSet<IntPtr>();
        foreach (var v in _views)
        {
            var h = new IntPtr(v.Card.Handle);
            if (!Win32.IsWindow(h) || v.Body.ActualWidth <= 0) continue;
            var origin = v.Body.TransformToVisual((Visual)Content).Transform(new Point(0, 0));
            int bx = (int)Math.Round(origin.X * s), by = (int)Math.Round(origin.Y * s);
            int bw = (int)Math.Round(v.Body.ActualWidth * s), bh = (int)Math.Round(v.Body.ActualHeight * s);

            var size = _thumbs.SourceSize(h);
            var (fx, fy, fw, fh) = size is { } sz ? TileLayout.Fit(sz.Width, sz.Height, bw, bh) : (0, 0, bw, bh);
            if (_thumbs.Show(h, bx + fx, by + fy, bx + fx + fw, by + fy + fh)) keep.Add(h);
        }
        _thumbs.Retain(keep);
    }
}
