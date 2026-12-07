using System.Windows;
using System.Windows.Controls;
using WinIsland.Core.Modules;

namespace WinIsland.SamplePlugin;

/// <summary>
/// The smallest useful plugin. A plugin is any public class with a public parameterless constructor that
/// implements IIslandModule; <see cref="LoopingModule"/> already handles the lifecycle for modules that do
/// something every second while they are on screen.
/// </summary>
public sealed class UptimeModule : LoopingModule
{
    private TextBlock? _value;      // the live view, if the module is currently showing

    public UptimeModule() : base("Up --", TimeProvider.System) { }

    public override string Id => "sample.uptime";            // must be unique; this is what Settings stores
    public override string DisplayName => "Uptime";
    public override int Order => 500;                         // after the built-in modules (10..40)

    /// <summary>Called on the UI thread each time the module comes on screen. Return a NEW element every time.</summary>
    public override object CreateView()
    {
        _value = new TextBlock
        {
            Text = Format(Uptime()),
            FontSize = 40,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        return _value;
    }

    /// <summary>Runs on a thread-pool thread once a second while the module is current and the island is visible.</summary>
    protected override void Tick()
    {
        var uptime = Uptime();
        SetCollapsedText("Up " + (uptime.TotalDays >= 1 ? (int)uptime.TotalDays + "d" : Format(uptime)[..5]));

        var view = _value;
        if (view is not null)
        {
            string text = Format(uptime);
            Application.Current?.Dispatcher.InvokeAsync(() => view.Text = text);   // touch UI elements on the UI thread
        }
    }

    private static TimeSpan Uptime() => TimeSpan.FromMilliseconds(Environment.TickCount64);

    internal static string Format(TimeSpan t) =>
        t.TotalDays >= 1
            ? $"{(int)t.TotalDays}d {t.Hours:00}:{t.Minutes:00}:{t.Seconds:00}"
            : $"{t.Hours:00}:{t.Minutes:00}:{t.Seconds:00}";
}
