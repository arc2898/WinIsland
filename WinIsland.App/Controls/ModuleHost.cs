using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using WinIsland.App.ViewModels;

namespace WinIsland.App.Controls;

/// <summary>
/// Hosts one module view at a time. Changing <see cref="CurrentPage"/> slides the new view in and the old one
/// out along the vertical axis; the direction comes from the page. Two slots take turns, and the slot that
/// just left is cleared afterwards so old views can be garbage collected.
/// </summary>
public sealed class ModuleHost : Grid
{
    public static readonly DependencyProperty CurrentPageProperty = DependencyProperty.Register(
        nameof(CurrentPage), typeof(ModulePage), typeof(ModuleHost),
        new PropertyMetadata(null, (d, e) => ((ModuleHost)d).OnPageChanged((ModulePage?)e.NewValue)));

    public ModulePage? CurrentPage
    {
        get => (ModulePage?)GetValue(CurrentPageProperty);
        set => SetValue(CurrentPageProperty, value);
    }

    public bool AnimationsEnabled { get; set; } = true;

    private const double SlideOffset = 16;
    private static readonly IEasingFunction Ease = new CubicEase { EasingMode = EasingMode.EaseOut };

    private readonly Slot _a = new();
    private readonly Slot _b = new();
    private Slot _front;
    private int _generation;

    public ModuleHost()
    {
        ClipToBounds = true;
        _front = _a;
        Children.Add(_a.Presenter);
        Children.Add(_b.Presenter);
    }

    private void OnPageChanged(ModulePage? page)
    {
        int generation = ++_generation;
        var outgoing = _front;
        var incoming = ReferenceEquals(outgoing, _a) ? _b : _a;
        _front = incoming;

        incoming.Reset();
        incoming.Presenter.Content = page?.View ?? Message(page?.Message);

        int direction = page?.Direction ?? 0;
        bool animate = AnimationsEnabled && direction != 0 && outgoing.Presenter.Content is not null;
        if (!animate)
        {
            outgoing.Reset();
            outgoing.Presenter.Content = null;
            return;
        }

        incoming.Presenter.Opacity = 0;
        incoming.Shift.Y = direction * SlideOffset;
        Slide(incoming, 0, 1, 200, null);
        Slide(outgoing, -direction * SlideOffset, 0, 140,
            () => { if (generation == _generation) outgoing.Presenter.Content = null; });
    }

    private static void Slide(Slot slot, double toY, double toOpacity, int milliseconds, Action? done)
    {
        var duration = TimeSpan.FromMilliseconds(milliseconds);
        slot.Shift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(toY, duration) { EasingFunction = Ease });

        var fade = new DoubleAnimation(toOpacity, duration) { EasingFunction = Ease };
        if (done is not null) fade.Completed += (_, _) => done();
        slot.Presenter.BeginAnimation(OpacityProperty, fade);
    }

    private static UIElement? Message(string? text) => text is null ? null : new TextBlock
    {
        Text = text,
        Opacity = 0.7,
        FontSize = 13,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center
    };

    private sealed class Slot
    {
        public TranslateTransform Shift { get; } = new();
        public ContentPresenter Presenter { get; }

        public Slot() => Presenter = new ContentPresenter { RenderTransform = Shift };

        public void Reset()
        {
            Shift.BeginAnimation(TranslateTransform.YProperty, null);
            Presenter.BeginAnimation(UIElement.OpacityProperty, null);
            Shift.Y = 0;
            Presenter.Opacity = 1;
        }
    }
}
