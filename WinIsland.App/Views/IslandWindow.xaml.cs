using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Extensions.Logging;
using WinIsland.App.Interop;
using WinIsland.App.Shell;
using WinIsland.App.ViewModels;
using WinIsland.Core;
using WinIsland.Core.Input;
using WinIsland.Core.Models;

namespace WinIsland.App.Views;

public partial class IslandWindow : Window
{
    // Animatable corner radius (CornerRadius itself can't be animated with a double animation).
    public static readonly DependencyProperty RadiusProperty = DependencyProperty.Register(
        nameof(Radius), typeof(double), typeof(IslandWindow),
        new PropertyMetadata(18.0, (d, e) =>
            ((IslandWindow)d).Island.CornerRadius = new CornerRadius((double)e.NewValue)));

    public double Radius
    {
        get => (double)GetValue(RadiusProperty);
        set => SetValue(RadiusProperty, value);
    }

    private readonly IntPtr _hwnd;
    private readonly IslandViewModel _vm;
    private readonly ILogger<IslandWindow> _log;
    private readonly DispatcherTimer _settle;
    private readonly WheelStepper _wheel = new();
    private IslandState _state = IslandState.Hidden;
    private AppSettings _s = new();
    private IslandLayout _layout = IslandLayout.Classic;
    private bool _attached;         // the island sits on the top bar
    private ScreenRect _rect;
    private bool _interactive;
    private IntPtr _restoreFocusTo;

    public IslandWindow(IslandViewModel vm, ILogger<IslandWindow> log)
    {
        InitializeComponent();
        DataContext = _vm = vm;
        _log = log;

        _hwnd = new WindowInteropHelper(this).EnsureHandle();
        WindowNative.MakeToolWindowNoActivate(_hwnd);

        // Backstop for the animations: a little after the longest one should have finished, the window is
        // checked and, if the animation engine did not deliver the end state, the end state is applied directly.
        _settle = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(IslandMetrics.ExpandMs + 350)
        };
        _settle.Tick += (_, _) =>
        {
            _settle.Stop();
            EnsureSettled();
        };

        Island.PreviewMouseWheel += OnIslandWheel;
        vm.PropertyChanged += (_, e) =>
        {
            switch (e.PropertyName)
            {
                case nameof(IslandViewModel.State): ApplyState(vm.State); break;
                case nameof(IslandViewModel.CurrentPage): PulseCollapsedLabel(); break;
            }
        };
    }

    public void PlaceAt(ScreenRect rect)
    {
        _rect = rect;
        WindowNative.MoveAndSize(_hwnd, rect);
    }

    /// <summary>
    /// The sizes to use and whether the island sits on the top bar. On the bar it is always centred on it and
    /// always above it, whatever the position setting says.
    /// </summary>
    public void SetLayout(IslandLayout layout, bool attached)
    {
        if (layout == _layout && attached == _attached) return;

        _layout = layout;
        _attached = attached;
        CollapsedLabel.FontSize = layout.CollapsedFontSize;
        ApplyPlacementRules();
        if (_state != IslandState.Hidden) ApplyState(_state); // re-snap to the new sizes
    }

    /// <summary>Puts the window back above the other topmost windows (the top bar was just raised).</summary>
    public void BringToTopmost()
    {
        if (IsVisible) WindowNative.BringToTopmost(_hwnd);
    }

    /// <summary>One line for the log: the state WPF is in plus what Windows reports for the window.</summary>
    public string Describe() => $"state={_state} opacity={Island.Opacity:0.##} {WindowNative.Describe(_hwnd)}";

    public void ApplyAppearance(AppSettings s)
    {
        _s = s;

        bool dark = Appearance.IsDark(s.Theme);
        var bg = dark ? Color.FromRgb(0x1C, 0x1C, 0x1E) : Color.FromRgb(0xF3, 0xF3, 0xF3);
        bg.A = (byte)Math.Round(255 * Math.Clamp(s.Opacity, 0.2, 1.0));
        Island.Background = new SolidColorBrush(bg);
        var text = new SolidColorBrush(dark ? Colors.White : Color.FromRgb(0x1B, 0x1B, 0x1B));
        System.Windows.Documents.TextElement.SetForeground(Island, text);

        // Charts, bars, check boxes and the settings button read these brushes.
        SetAppBrush("AccentBrush", ResolveAccent(s));
        SetAppBrush("TrackBrush", dark ? Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x2E, 0x00, 0x00, 0x00));
        SetAppBrush("IslandTextBrush", text.Color);

        ScaleT.ScaleX = ScaleT.ScaleY = s.Scale;
        ModuleView.AnimationsEnabled = s.AnimationsEnabled;
        ApplyPlacementRules();

        if (_state != IslandState.Hidden) ApplyState(_state); // re-snap to new metrics
    }

    // Where the island sits inside its window, and whether it stays above other windows: on the top bar it is always
    // centred and always on top, otherwise the position and always-on-top settings decide.
    private void ApplyPlacementRules()
    {
        Topmost = _s.AlwaysOnTop || _attached;

        var position = _attached ? IslandPosition.TopCenter : _s.Position;
        Island.HorizontalAlignment = position switch
        {
            IslandPosition.TopLeft or IslandPosition.LeftEdge => HorizontalAlignment.Left,
            IslandPosition.TopRight or IslandPosition.RightEdge => HorizontalAlignment.Right,
            _ => HorizontalAlignment.Center
        };
        Island.VerticalAlignment = position is IslandPosition.LeftEdge or IslandPosition.RightEdge
            ? VerticalAlignment.Center : VerticalAlignment.Top;
    }

    /// <summary>
    /// While the user types (Todo), the window must be allowed to take focus. Afterwards it goes back to never
    /// stealing focus, and the app that had focus before gets it back.
    /// </summary>
    public void SetInteractive(bool interactive)
    {
        if (interactive == _interactive) return;
        _interactive = interactive;

        if (interactive)
        {
            var foreground = WindowNative.GetForegroundWindow();
            _restoreFocusTo = foreground == _hwnd ? IntPtr.Zero : foreground;
            WindowNative.SetNoActivate(_hwnd, false);
            Activate();
        }
        else
        {
            WindowNative.SetNoActivate(_hwnd, true);
            var target = _restoreFocusTo;
            _restoreFocusTo = IntPtr.Zero;
            if (target != IntPtr.Zero && WindowNative.IsWindow(target) && WindowNative.GetForegroundWindow() == _hwnd)
                WindowNative.SetForegroundWindow(target);
        }
    }

    private void OnIslandWheel(object sender, MouseWheelEventArgs e)
    {
        // A scrollable list under the pointer (the Todo list) gets the wheel; everything else switches modules.
        if (IsOverScrollableContent(e.OriginalSource as DependencyObject)) return;

        e.Handled = true;
        int step = _wheel.Feed(e.Delta, Environment.TickCount64);
        if (step > 0) _vm.Next();
        else if (step < 0) _vm.Previous();
    }

    private static bool IsOverScrollableContent(DependencyObject? source)
    {
        for (var node = source; node is not null; node = ParentOf(node))
            if (node is ScrollViewer { ScrollableHeight: > 0.5 }) return true;
        return false;
    }

    private static DependencyObject? ParentOf(DependencyObject node) =>
        node is Visual or System.Windows.Media.Media3D.Visual3D
            ? VisualTreeHelper.GetParent(node)
            : LogicalTreeHelper.GetParent(node);

    // A short fade so a rotating pill does not just flip its text.
    private void PulseCollapsedLabel()
    {
        if (!_s.AnimationsEnabled || _state != IslandState.Collapsed) return;
        CollapsedLabel.BeginAnimation(OpacityProperty, null);
        CollapsedLabel.Opacity = 0;
        Tween(CollapsedLabel, OpacityProperty, 1, TimeSpan.FromMilliseconds(IslandMetrics.FadeMs), true);
    }

    private void ApplyState(IslandState target) => Apply(target, _s.AnimationsEnabled);

    private void Apply(IslandState target, bool animate)
    {
        _state = target;
        bool expanded = target == IslandState.Expanded;
        bool hidden = target == IslandState.Hidden;

        if (!hidden && !IsVisible)
        {
            Island.BeginAnimation(OpacityProperty, null);
            Island.Opacity = 0;
            Show();
            WindowNative.MoveAndSize(_hwnd, _rect); // Show() can reset the native position
            if (_attached) WindowNative.BringToTopmost(_hwnd);      // the bar is topmost too: stay above it
        }

        double w = expanded ? _layout.ExpandedWidth : _layout.CollapsedWidth;
        double h = expanded ? _layout.ExpandedHeight : _layout.CollapsedHeight;
        double radius = expanded ? _s.CornerRadius : _layout.CollapsedHeight / 2;
        var move = TimeSpan.FromMilliseconds(expanded ? IslandMetrics.ExpandMs : IslandMetrics.CollapseMs);
        var fade = TimeSpan.FromMilliseconds(IslandMetrics.FadeMs);

        Tween(Island, WidthProperty, w, move, animate);
        Tween(Island, HeightProperty, h, move, animate);
        Tween(this, RadiusProperty, radius, move, animate);
        Tween(Island, OpacityProperty, hidden ? 0 : 1, fade, animate,
              onDone: hidden ? HideIfStillHidden : null);
        Tween(CollapsedLabel, OpacityProperty, (expanded || hidden) ? 0 : 1, fade, animate);
        Tween(ExpandedHost, OpacityProperty, expanded ? 1 : 0, fade, animate,
              delay: expanded ? TimeSpan.FromMilliseconds(70) : null);
        ExpandedHost.IsHitTestVisible = expanded;

        _settle.Stop();
        if (animate) _settle.Start();
    }

    /// <summary>
    /// Runs shortly after a transition. Whatever the animation engine did or did not do, the island must end up
    /// in the state it was asked for: visible and full size for Collapsed/Expanded, gone for Hidden.
    /// </summary>
    private void EnsureSettled()
    {
        if (_state == IslandState.Hidden)
        {
            if (!IsVisible) return;
            _log.LogWarning("The hide animation did not finish; hiding the window directly ({Probe})", Describe());
            Apply(IslandState.Hidden, animate: false);
            return;
        }

        bool expanded = _state == IslandState.Expanded;
        double w = expanded ? _layout.ExpandedWidth : _layout.CollapsedWidth;
        double h = expanded ? _layout.ExpandedHeight : _layout.CollapsedHeight;
        bool settled = IsVisible
            && Math.Abs(Island.Opacity - 1) < 0.01
            && Math.Abs(Island.Width - w) < 0.5
            && Math.Abs(Island.Height - h) < 0.5;
        if (settled) return;

        _log.LogWarning("The animations did not reach their end state; applying it directly ({Probe})", Describe());
        Apply(_state, animate: false);
    }

    private void HideIfStillHidden()
    {
        if (_state != IslandState.Hidden) return;
        Keyboard.ClearFocus();      // releases a pending text-entry lease before the window goes away
        Hide();
    }

    private static void Tween(UIElement target, DependencyProperty dp, double to, TimeSpan duration,
                              bool animate, TimeSpan? delay = null, Action? onDone = null)
    {
        if (!animate)
        {
            target.BeginAnimation(dp, null);
            target.SetValue(dp, to);
            onDone?.Invoke();
            return;
        }

        var a = IslandAnimation.EaseTo(to, duration, delay);
        if (onDone is not null) a.Completed += (_, _) => onDone();
        target.BeginAnimation(dp, a); // default handoff: starts from the current animated value
    }

    private static void SetAppBrush(string key, Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        Application.Current.Resources[key] = brush;
    }

    // The user's accent colour: the custom one from the settings, otherwise the one Windows uses for window glass.
    private static Color ResolveAccent(AppSettings s)
    {
        if (ColorParser.TryParseHex(s.CustomAccentHex, out _, out byte r, out byte g, out byte b))
            return Color.FromRgb(r, g, b);

        var glass = SystemParameters.WindowGlassColor;
        return Color.FromRgb(glass.R, glass.G, glass.B);
    }
}
