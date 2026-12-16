using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace WinIsland.App.ControlCenter;

/// <summary>The few small controls the panel is made of (flat, dark, like the rest of WinIsland).</summary>
internal static class Look
{
    public static readonly Brush Accent = Frozen(Color.FromRgb(0x0A, 0x84, 0xFF));
    public static readonly Brush Off = Frozen(Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF));
    public static readonly Brush Card = Frozen(Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF));
    public static readonly Brush Hover = Frozen(Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF));
    public static readonly Brush Text = Brushes.White;
    public static readonly Brush Dim = Frozen(Color.FromArgb(0xB4, 0xFF, 0xFF, 0xFF));
    public static readonly Brush Danger = Frozen(Color.FromRgb(0xE5, 0x48, 0x4D));
    public static readonly FontFamily Icons = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    private static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    public static TextBlock Glyph(string glyph, double size, Brush? color = null) => new()
    {
        Text = glyph, FontFamily = Icons, FontSize = size, Foreground = color ?? Text,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
    };

    public static TextBlock Label(string text, double size = 13, bool bold = false, Brush? color = null) => new()
    {
        Text = text, FontSize = size, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, Foreground = color ?? Text,
        TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
    };
}

/// <summary>An on/off switch.</summary>
internal sealed class Toggle : Border
{
    private readonly Ellipse _knob = new() { Width = 20, Height = 20, Fill = Brushes.White, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2) };
    private bool _on;

    public Toggle()
    {
        Width = 44; Height = 24; CornerRadius = new CornerRadius(12); Child = _knob; Cursor = Cursors.Hand;
        IsOn = false;
        MouseLeftButtonUp += (_, e) => { e.Handled = true; if (IsEnabled) Toggled?.Invoke(!_on); };
    }

    /// <summary>The user wants it switched to this state.</summary>
    public event Action<bool>? Toggled;

    public bool IsOn
    {
        get => _on;
        set
        {
            _on = value;
            Background = value ? Look.Accent : Look.Off;
            _knob.HorizontalAlignment = value ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        }
    }
}

/// <summary>A horizontal slider from 0 to 1.</summary>
internal sealed class FlatSlider : Grid
{
    private const double Thumb = 18;
    private readonly Border _track = new() { Height = 6, CornerRadius = new CornerRadius(3), Background = Look.Off, VerticalAlignment = VerticalAlignment.Center };
    private readonly Border _fill = new() { Height = 6, CornerRadius = new CornerRadius(3), Background = Look.Accent, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly Ellipse _knob = new() { Width = Thumb, Height = Thumb, Fill = Brushes.White, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left };
    private double _value;

    public FlatSlider()
    {
        Height = 28; Background = Brushes.Transparent; Cursor = Cursors.Hand;
        Children.Add(_track); Children.Add(_fill); Children.Add(_knob);
        SizeChanged += (_, _) => Layout();
        MouseLeftButtonDown += (_, e) => { CaptureMouse(); Move(e); };
        MouseMove += (_, e) => { if (IsMouseCaptured) Move(e); };
        MouseLeftButtonUp += (_, _) => ReleaseMouseCapture();
    }

    /// <summary>The user dragged it to this value (0 to 1).</summary>
    public event Action<double>? Changed;

    public double Value
    {
        get => _value;
        set { _value = Math.Clamp(double.IsNaN(value) ? 0 : value, 0, 1); Layout(); }
    }

    private void Move(MouseEventArgs e)
    {
        double span = Math.Max(1, ActualWidth - Thumb);
        Value = (e.GetPosition(this).X - Thumb / 2) / span;
        Changed?.Invoke(_value);
    }

    private void Layout()
    {
        double span = Math.Max(0, ActualWidth - Thumb);
        double x = span * _value;
        _fill.Width = x + Thumb / 2;
        _knob.Margin = new Thickness(x, 0, 0, 0);
    }
}

/// <summary>Zero to four signal bars.</summary>
internal static class SignalBarsView
{
    public static FrameworkElement Create(int bars)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        double[] heights = { 5, 8, 11, 14 };
        for (int i = 0; i < 4; i++)
            panel.Children.Add(new Border
            {
                Width = 3, Height = heights[i], Margin = new Thickness(i == 0 ? 0 : 2, 0, 0, 0), CornerRadius = new CornerRadius(1),
                VerticalAlignment = VerticalAlignment.Bottom, Background = i < bars ? Look.Text : Look.Off,
            });
        return panel;
    }
}
