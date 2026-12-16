using Microsoft.Extensions.Logging;
using WinIsland.App.Dock;
using WinIsland.App.Shell;
using WinIsland.Core.Input;
using WinIsland.Core.Interfaces;

namespace WinIsland.App.ControlCenter;

/// <summary>
/// Opens and closes the Control Center from wherever it is asked for: the top bar's button, the dock, the tray menu and a global
/// hotkey. There is at most one panel; it is created when asked for and freed when it closes. UI thread only.
/// </summary>
internal sealed class ControlCenterController
{
    private readonly ISettingsService _settings;
    private readonly IHotkeyService _hotkeys;
    private readonly ILogger<ControlCenterController> _log;
    private readonly IControlCenterBackend _backend = new SystemBackend();
    private ControlCenterWindow? _window;
    private IDisposable? _key;
    private string? _registered;

    public ControlCenterController(ISettingsService settings, IHotkeyService hotkeys, ILogger<ControlCenterController> log)
    {
        _settings = settings; _hotkeys = hotkeys; _log = log;
    }

    /// <summary>The running controller, for the parts of the UI that cannot be handed it (the top bar's XAML handler).</summary>
    public static ControlCenterController? Current { get; private set; }

    public void Start()
    {
        Current = this;
        _settings.Changed += (_, _) => ApplyHotkey();
        ApplyHotkey();
    }

    public void Stop()
    {
        _key?.Dispose();
        _key = null;
        _window?.Close();
        if (Current == this) Current = null;
    }

    public void Toggle()
    {
        try
        {
            if (_window is { IsVisible: true }) { _window.Close(); return; }

            var window = new ControlCenterWindow(_backend);
            window.Closed += (_, _) => { if (_window == window) _window = null; MemoryTrimmer.Request(); };
            _window = window;

            // Under the top bar: the work area's top is where the bar's reserved strip ends.
            var work = new Win32.RECT();
            Win32.SystemParametersInfoRect(Win32.SPI_GETWORKAREA, 0, ref work, 0);
            window.ShowAtTopRight(work);
        }
        catch (Exception ex) { _log.LogWarning(ex, "The Control Center could not be opened"); }
    }

    private void ApplyHotkey()
    {
        string? wanted = _settings.Current.ControlCenterHotkey;
        if (wanted == _registered) return;
        _key?.Dispose();
        _key = null;
        _registered = wanted;
        if (string.IsNullOrWhiteSpace(wanted)) return;
        if (!HotkeyParser.TryParse(wanted, out var gesture))
        {
            _log.LogWarning("The Control Center hotkey \"{Hotkey}\" is not valid", wanted);
            return;
        }
        try
        {
            _key = _hotkeys.Register(gesture, Toggle);
            if (_key is null) _log.LogWarning("The Control Center hotkey {Hotkey} is taken by another program", wanted);
        }
        catch (Exception ex) { _log.LogWarning(ex, "The Control Center hotkey could not be registered"); }
    }
}
