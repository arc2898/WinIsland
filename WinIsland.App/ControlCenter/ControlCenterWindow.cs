using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using WinIsland.App.Dock;
using WinIsland.App.Interop;
using WinIsland.Core.ControlCenter;
using WinIsland.Core.Models;

namespace WinIsland.App.ControlCenter;

/// <summary>
/// The Control Center: Wi-Fi (with the networks in range and a password prompt), Bluetooth (with the paired devices), airplane
/// mode, sound and screen brightness, the battery, shortcuts into Windows Settings, and lock / sleep / restart / shut down /
/// sign out. It stands in for the taskbar's quick settings, which are out of reach when the taskbar is hidden. It opens quickly with
/// what it knows and fills in as the system answers; it closes when you click anywhere else, and frees everything.
/// </summary>
internal sealed class ControlCenterWindow : Window
{
    private const double ContentWidth = 348, Gutter = 16;

    private readonly IControlCenterBackend _backend;
    private bool _closed;

    private readonly Toggle _wifiToggle = new(), _bluetoothToggle = new(), _airplaneToggle = new();
    private readonly Border _wifiIcon = IconCircle(), _bluetoothIcon = IconCircle(), _airplaneIcon = IconCircle();
    private readonly TextBlock _wifiSub = Look.Label("", 12, color: Look.Dim), _bluetoothSub = Look.Label("", 12, color: Look.Dim), _airplaneSub = Look.Label("Turns every radio off", 12, color: Look.Dim);
    private readonly TextBlock _wifiChevron = Look.Glyph("\uE70D", 12, Look.Dim), _bluetoothChevron = Look.Glyph("\uE70D", 12, Look.Dim);
    private readonly StackPanel _wifiList = new() { Visibility = Visibility.Collapsed }, _bluetoothList = new() { Visibility = Visibility.Collapsed };
    private readonly TextBlock _battery = Look.Label("", 12, color: Look.Dim);
    private readonly FlatSlider _volume = new(), _brightness = new();
    private readonly TextBlock _muteGlyph = Look.Glyph("\uE767", 16);
    private readonly Border _brightnessRow = new() { Visibility = Visibility.Collapsed };
    private readonly Dictionary<PowerAction, (Border Button, TextBlock Label)> _power = new();

    private WifiSnapshot _wifi = WifiSnapshot.None;
    private RadiosState _radios = RadiosState.None;
    private string? _passwordFor;
    private bool _muted;
    private PowerAction? _armed;
    private DispatcherTimer? _armTimer, _brightnessTimer;
    private int? _pendingBrightness;

    public ControlCenterWindow(IControlCenterBackend backend)
    {
        _backend = backend;

        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        Topmost = true;
        SizeToContent = SizeToContent.WidthAndHeight;
        Content = BuildUi();

        SourceInitialized += (_, _) => WindowNative.MakeToolWindow(new WindowInteropHelper(this).Handle);
        Deactivated += (_, _) => CloseSoon();
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        Closed += (_, _) => { _closed = true; _armTimer?.Stop(); _brightnessTimer?.Stop(); };
    }

    // ---- building the panel -----------------------------------------------------------------

    private static Border IconCircle() => new()
    {
        Width = 34, Height = 34, CornerRadius = new CornerRadius(17), Background = Look.Off,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
    };

    private UIElement BuildUi()
    {
        var stack = new StackPanel { Width = ContentWidth };

        var header = new Grid { Margin = new Thickness(4, 0, 4, 10) };
        header.Children.Add(Look.Label("Control Center", 16, bold: true));
        _battery.HorizontalAlignment = HorizontalAlignment.Right;
        header.Children.Add(_battery);
        stack.Children.Add(header);

        // Connectivity
        var net = Card();
        var netStack = new StackPanel();
        netStack.Children.Add(Row("\uE701", _wifiIcon, "Wi\u2011Fi", _wifiSub, _wifiToggle, _wifiChevron, ToggleWifiList));
        netStack.Children.Add(_wifiList);
        netStack.Children.Add(Separator());
        netStack.Children.Add(Row("\uE702", _bluetoothIcon, "Bluetooth", _bluetoothSub, _bluetoothToggle, _bluetoothChevron, ToggleBluetoothList));
        netStack.Children.Add(_bluetoothList);
        netStack.Children.Add(Separator());
        netStack.Children.Add(Row("\uE709", _airplaneIcon, "Airplane mode", _airplaneSub, _airplaneToggle, null, null));
        net.Child = netStack;
        stack.Children.Add(net);

        // Sound and brightness
        var sliders = Card();
        var sliderStack = new StackPanel { Margin = new Thickness(6, 4, 6, 4) };

        var brightnessRow = new Grid { Margin = new Thickness(0, 4, 0, 4) };
        brightnessRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });
        brightnessRow.ColumnDefinitions.Add(new ColumnDefinition());
        var sun = Look.Glyph("\uE706", 16, Look.Dim);
        Grid.SetColumn(sun, 0);
        Grid.SetColumn(_brightness, 1);
        brightnessRow.Children.Add(sun); brightnessRow.Children.Add(_brightness);
        _brightnessRow.Child = brightnessRow;
        sliderStack.Children.Add(_brightnessRow);

        var volumeRow = new Grid { Margin = new Thickness(0, 4, 0, 4) };
        volumeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });
        volumeRow.ColumnDefinitions.Add(new ColumnDefinition());
        var mute = new Border { Width = 30, Height = 28, Background = Brushes.Transparent, Cursor = Cursors.Hand, Child = _muteGlyph };
        mute.MouseLeftButtonUp += (_, _) => ToggleMute();
        Grid.SetColumn(mute, 0);
        Grid.SetColumn(_volume, 1);
        volumeRow.Children.Add(mute); volumeRow.Children.Add(_volume);
        sliderStack.Children.Add(volumeRow);
        sliders.Child = sliderStack;
        sliders.Margin = new Thickness(0, 10, 0, 0);
        stack.Children.Add(sliders);

        // Shortcuts into Windows Settings
        var links = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        foreach (var (glyph, text, uri) in new[]
        {
            ("\uE713", "Settings", "ms-settings:"), ("\uE701", "Network", "ms-settings:network"), ("\uE702", "Bluetooth", "ms-settings:bluetooth"),
            ("\uE767", "Sound", "ms-settings:sound"), ("\uE7F4", "Display", "ms-settings:display"), ("\uE7F8", "Project", "DisplaySwitch.exe"),
        })
            links.Children.Add(ShortcutButton(glyph, text, uri));
        stack.Children.Add(links);

        // Power
        var power = Card();
        power.Margin = new Thickness(0, 10, 0, 0);
        var grid = new UniformGrid { Rows = 1, Columns = 5, Margin = new Thickness(2) };
        foreach (var (action, glyph) in new[]
        {
            (PowerAction.Lock, "\uE72E"), (PowerAction.Sleep, "\uE708"), (PowerAction.Restart, "\uE777"), (PowerAction.ShutDown, "\uE7E8"), (PowerAction.SignOut, "\uE77B"),
        })
            grid.Children.Add(PowerButton(action, glyph));
        power.Child = grid;
        stack.Children.Add(power);

        _wifiToggle.Toggled += on => Guard(() => SetWifi(on));
        _bluetoothToggle.Toggled += on => Guard(() => SetBluetooth(on));
        _airplaneToggle.Toggled += on => Guard(() => SetAirplane(on));
        _volume.Changed += OnVolumeChanged;
        _brightness.Changed += OnBrightnessChanged;

        return new Border
        {
            Margin = new Thickness(Gutter),
            Padding = new Thickness(14),
            CornerRadius = new CornerRadius(22),
            Background = new SolidColorBrush(Color.FromArgb(0xEE, 0x1D, 0x1E, 0x23)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x48, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            Effect = new DropShadowEffect { BlurRadius = 24, ShadowDepth = 6, Opacity = 0.45, Color = Colors.Black },
            Child = stack,
        };
    }

    private static Border Card() => new() { Background = Look.Card, CornerRadius = new CornerRadius(16), Padding = new Thickness(6) };

    private static Border Separator() => new() { Height = 1, Background = new SolidColorBrush(Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF)), Margin = new Thickness(46, 2, 8, 2) };

    /// <summary>A switch row: round icon, title and a line below it, the switch, and (when there is a list) a chevron.</summary>
    private static Grid Row(string glyph, Border icon, string title, TextBlock sub, Toggle toggle, TextBlock? chevron, Action? expand)
    {
        var row = new Grid { Height = 52, Background = Brushes.Transparent };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(46) });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });

        icon.Child = Look.Glyph(glyph, 16);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(Look.Label(title, 14, bold: true));
        text.Children.Add(sub);
        toggle.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(icon, 0); Grid.SetColumn(text, 1); Grid.SetColumn(toggle, 2);
        row.Children.Add(icon); row.Children.Add(text); row.Children.Add(toggle);
        if (chevron is not null)
        {
            Grid.SetColumn(chevron, 3);
            row.Children.Add(chevron);
        }
        if (expand is not null)
        {
            text.Cursor = Cursors.Hand;
            row.MouseLeftButtonUp += (_, _) => expand();
            row.Cursor = Cursors.Hand;
        }
        return row;
    }

    private Border ShortcutButton(string glyph, string text, string uri)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10, 6, 12, 6) };
        content.Children.Add(Look.Glyph(glyph, 14, Look.Dim));
        var label = Look.Label(text, 12);
        label.Margin = new Thickness(7, 0, 0, 0);
        content.Children.Add(label);
        var button = new Border { CornerRadius = new CornerRadius(14), Background = Look.Card, Margin = new Thickness(0, 0, 6, 6), Cursor = Cursors.Hand, Child = content };
        button.MouseEnter += (_, _) => button.Background = Look.Hover;
        button.MouseLeave += (_, _) => button.Background = Look.Card;
        button.MouseLeftButtonUp += (_, _) => { _backend.OpenUri(uri); Close(); };
        return button;
    }

    private Border PowerButton(PowerAction action, string glyph)
    {
        var label = Look.Label(PowerActions.Label(action), 11, color: Look.Dim);
        label.HorizontalAlignment = HorizontalAlignment.Center;
        var stack = new StackPanel { Margin = new Thickness(2, 8, 2, 6) };
        var icon = Look.Glyph(glyph, 18);
        icon.Margin = new Thickness(0, 0, 0, 4);
        stack.Children.Add(icon);
        stack.Children.Add(label);
        var button = new Border { CornerRadius = new CornerRadius(12), Background = Brushes.Transparent, Cursor = Cursors.Hand, Child = stack };
        button.MouseEnter += (_, _) => { if (_armed != action) button.Background = Look.Hover; };
        button.MouseLeave += (_, _) => { if (_armed != action) button.Background = Brushes.Transparent; };
        button.MouseLeftButtonUp += (_, _) => OnPower(action);
        _power[action] = (button, label);
        return button;
    }

    // ---- showing it -------------------------------------------------------------------------

    /// <summary>Opens the panel in the top right of the given work area (screen pixels), under the top bar, and starts reading the system.</summary>
    public void ShowAtTopRight(Win32.RECT work)
    {
        Show();
        Activate();
        Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double s = VisualTreeHelper.GetDpi(this).DpiScaleX;
        int w = (int)Math.Ceiling(ActualWidth * s), h = (int)Math.Ceiling(ActualHeight * s);
        int x = work.Right - w - 4, y = work.Top - (int)(Gutter * s) + 8;
        WindowNative.MoveAndSize(new WindowInteropHelper(this).Handle, new ScreenRect(x, y, x + w, y + h));
        LoadAll();
    }

    private async void LoadAll()
    {
        try
        {
            // What answers at once first, then what takes a moment.
            ApplyBattery();
            ApplySound();
            ApplyBrightness();
            ApplyRadios(await _backend.GetRadiosAsync());
            ApplyWifi(await _backend.ScanWifiAsync(false));
            ApplyBluetooth(await _backend.PairedBluetoothAsync());
            await Task.Delay(1800);
            if (!_closed) ApplyWifi(await _backend.ScanWifiAsync(true));      // a fresh scan: the first list may be a cached one
        }
        catch { /* the panel stays as it is */ }
    }

    private async void Guard(Func<Task> work)
    {
        try { await work(); }
        catch { /* a failed toggle is put right by the next refresh */ }
    }

    private void CloseSoon()
    {
        if (_closed) return;
        // A click inside the panel may deactivate it for a moment (a password box, a menu): close only if it really stays away.
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => { if (!_closed && !IsActive) Close(); }));
    }

    // ---- reading the system into the panel --------------------------------------------------

    private void ApplyBattery()
    {
        var b = _backend.GetBattery();
        _battery.Text = b.Present ? b.Text : "Plugged in";
        _battery.Foreground = b.IsLow ? Look.Danger : Look.Dim;
    }

    private void ApplySound()
    {
        float? v = _backend.GetVolume();
        _volume.IsEnabled = v is not null;
        _volume.Value = v ?? 0;
        _muted = _backend.GetMute() ?? false;
        UpdateMuteGlyph();
    }

    private void ApplyBrightness()
    {
        int? b = _backend.GetBrightness();
        _brightnessRow.Visibility = b is null ? Visibility.Collapsed : Visibility.Visible;
        if (b is not null) _brightness.Value = b.Value / 100.0;
    }

    private void UpdateMuteGlyph()
    {
        _muteGlyph.Text = _muted || _volume.Value <= 0.001 ? "\uE74F" : "\uE767";
        _muteGlyph.Foreground = _muted ? Look.Danger : Look.Text;
    }

    /// <summary>The round icons are blue while their switch is on.</summary>
    private void SyncIcons()
    {
        _wifiIcon.Background = _wifiToggle.IsOn ? Look.Accent : Look.Off;
        _bluetoothIcon.Background = _bluetoothToggle.IsOn ? Look.Accent : Look.Off;
        _airplaneIcon.Background = _airplaneToggle.IsOn ? Look.Accent : Look.Off;
    }

    private void ApplyRadios(RadiosState r)
    {
        if (_closed) return;
        _radios = r;
        _wifiToggle.IsEnabled = r.WifiPresent;
        _wifiToggle.IsOn = r.WifiOn;
        _bluetoothToggle.IsEnabled = r.BluetoothPresent;
        _bluetoothToggle.IsOn = r.BluetoothOn;
        _airplaneToggle.IsEnabled = r.WifiPresent || r.BluetoothPresent;
        _airplaneToggle.IsOn = r.Airplane;
        SyncIcons();
        if (!r.WifiPresent) _wifiSub.Text = "No Wi\u2011Fi adapter";
        else if (!r.WifiOn) _wifiSub.Text = "Off";
        if (!r.BluetoothPresent) _bluetoothSub.Text = "No Bluetooth adapter";
        else if (!r.BluetoothOn) _bluetoothSub.Text = "Off";
        else if (_bluetoothSub.Text is "" or "Off") _bluetoothSub.Text = "On";
    }

    private void ApplyWifi(WifiSnapshot snapshot)
    {
        if (_closed) return;
        _wifi = snapshot;
        if (_radios.WifiPresent && !_radios.WifiOn) _wifiSub.Text = "Off";
        else if (snapshot.ConnectedSsid is { } ssid) _wifiSub.Text = ssid;
        else _wifiSub.Text = snapshot.Available ? "Not connected" : (_radios.WifiPresent ? "Unavailable" : _wifiSub.Text);
        RebuildWifiList();
    }

    private void ApplyBluetooth(IReadOnlyList<BluetoothDeviceInfo> devices)
    {
        if (_closed) return;
        _bluetoothList.Children.Clear();
        foreach (var d in devices)
        {
            var row = new Grid { Height = 34, Margin = new Thickness(46, 0, 8, 0) };
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var name = Look.Label(d.Name, 13);
            var state = Look.Label(d.Connected ? "Connected" : "", 12, color: Look.Accent);
            Grid.SetColumn(state, 1);
            row.Children.Add(name); row.Children.Add(state);
            _bluetoothList.Children.Add(row);
        }
        _bluetoothList.Children.Add(LinkRow("Bluetooth settings\u2026", "ms-settings:bluetooth"));

        int connected = devices.Count(d => d.Connected);
        if (_radios.BluetoothOn)
            _bluetoothSub.Text = connected > 0 ? (connected == 1 ? devices.First(d => d.Connected).Name : $"{connected} devices connected") : "On";
    }

    private void RebuildWifiList()
    {
        _wifiList.Children.Clear();
        if (!_radios.WifiOn)
        {
            _wifiList.Children.Add(LinkRow("Wi\u2011Fi settings\u2026", "ms-settings:network-wifi"));
            return;
        }
        foreach (var n in _wifi.Networks)
            _wifiList.Children.Add(WifiRow(n));
        if (_wifi.Networks.Count == 0)
        {
            var empty = Look.Label(_wifi.Available ? "Looking for networks\u2026" : "No networks found", 12, color: Look.Dim);
            empty.Margin = new Thickness(46, 6, 8, 6);
            _wifiList.Children.Add(empty);
        }
        _wifiList.Children.Add(LinkRow("Wi\u2011Fi settings\u2026", "ms-settings:network-wifi"));
    }

    private UIElement WifiRow(WifiNetworkInfo n)
    {
        var outer = new StackPanel();
        var row = new Grid { Height = 38, Margin = new Thickness(46, 0, 8, 0), Background = Brushes.Transparent, Cursor = Cursors.Hand };
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(Look.Label(n.Ssid, 13, bold: n.Connected));
        if (n.Connected) text.Children.Add(Look.Label("Connected", 11, color: Look.Accent));
        else if (n.Known) text.Children.Add(Look.Label("Saved", 11, color: Look.Dim));
        Grid.SetColumn(text, 0);
        row.Children.Add(text);

        if (n.Secured)
        {
            var padlock = Look.Glyph("\uE72E", 11, Look.Dim);
            padlock.Margin = new Thickness(0, 0, 8, 0);
            Grid.SetColumn(padlock, 1);
            row.Children.Add(padlock);
        }
        var bars = SignalBarsView.Create(WifiModel.Bars(n.Quality));
        Grid.SetColumn(bars, 2);
        row.Children.Add(bars);

        row.MouseEnter += (_, _) => row.Background = Look.Hover;
        row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;
        row.MouseLeftButtonUp += (_, _) => Guard(() => OnNetworkClicked(n, outer));
        outer.Children.Add(row);
        return outer;
    }

    private UIElement LinkRow(string text, string uri)
    {
        var label = Look.Label(text, 12, color: Look.Accent);
        label.Margin = new Thickness(46, 6, 8, 8);
        label.Cursor = Cursors.Hand;
        label.MouseLeftButtonUp += (_, _) => { _backend.OpenUri(uri); Close(); };
        return label;
    }

    // ---- acting -----------------------------------------------------------------------------

    private void ToggleWifiList() => ToggleList(_wifiList, _wifiChevron);
    private void ToggleBluetoothList() => ToggleList(_bluetoothList, _bluetoothChevron);

    private static void ToggleList(StackPanel list, TextBlock chevron)
    {
        bool open = list.Visibility != Visibility.Visible;
        list.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        chevron.Text = open ? "\uE70E" : "\uE70D";
    }

    private async Task SetWifi(bool on)
    {
        _wifiToggle.IsOn = on;
        SyncIcons();
        _wifiSub.Text = on ? "Turning on\u2026" : "Turning off\u2026";
        await _backend.SetWifiAsync(on);
        await Task.Delay(on ? 2200 : 300);
        ApplyRadios(await _backend.GetRadiosAsync());
        ApplyWifi(await _backend.ScanWifiAsync(on));
    }

    private async Task SetBluetooth(bool on)
    {
        _bluetoothToggle.IsOn = on;
        SyncIcons();
        await _backend.SetBluetoothAsync(on);
        await Task.Delay(on ? 1200 : 200);
        ApplyRadios(await _backend.GetRadiosAsync());
        ApplyBluetooth(await _backend.PairedBluetoothAsync());
    }

    private async Task SetAirplane(bool on)
    {
        _airplaneToggle.IsOn = on;
        SyncIcons();
        await _backend.SetAirplaneAsync(on);
        await Task.Delay(800);
        ApplyRadios(await _backend.GetRadiosAsync());
        ApplyWifi(await _backend.ScanWifiAsync(false));
        ApplyBluetooth(await _backend.PairedBluetoothAsync());
    }

    private async Task OnNetworkClicked(WifiNetworkInfo n, StackPanel host)
    {
        if (n.Connected)
        {
            await _backend.DisconnectWifiAsync();
            await Task.Delay(800);
            ApplyWifi(await _backend.ScanWifiAsync(false));
            return;
        }

        if (n.Known && n.ProfileName is { } profile)
        {
            _wifiSub.Text = $"Connecting to {n.Ssid}\u2026";
            await _backend.ConnectWifiKnownAsync(profile);
            await SettleWifi();
            return;
        }

        var security = WifiModel.SecurityOf(n.Secured, n.AuthAlgorithm);
        if (security == WifiSecurity.Other) { _backend.OpenUri("ms-settings:network-wifi"); Close(); return; }
        if (security == WifiSecurity.Open)
        {
            _wifiSub.Text = $"Connecting to {n.Ssid}\u2026";
            await _backend.ConnectWifiNewAsync(n.Ssid, security, null);
            await SettleWifi();
            return;
        }
        ShowPasswordPrompt(n, security, host);
    }

    private async Task SettleWifi()
    {
        await Task.Delay(2500);
        if (_closed) return;
        ApplyWifi(await _backend.ScanWifiAsync(false));
    }

    private void ShowPasswordPrompt(WifiNetworkInfo n, WifiSecurity security, StackPanel host)
    {
        // Only one prompt at a time, under the network that was clicked.
        foreach (var child in _wifiList.Children.OfType<StackPanel>())
            if (child.Children.Count > 1) child.Children.RemoveRange(1, child.Children.Count - 1);
        if (_passwordFor == n.Ssid) { _passwordFor = null; return; }
        _passwordFor = n.Ssid;

        var box = new PasswordBox
        {
            Height = 28, Padding = new Thickness(6, 4, 6, 2), FontSize = 13, Foreground = Brushes.White, CaretBrush = Brushes.White,
            Background = new SolidColorBrush(Color.FromArgb(0x55, 0x00, 0x00, 0x00)), BorderBrush = Look.Off,
        };
        var join = new Border { Padding = new Thickness(12, 5, 12, 5), CornerRadius = new CornerRadius(8), Background = Look.Accent, Margin = new Thickness(6, 0, 0, 0), Cursor = Cursors.Hand, Child = Look.Label("Join", 12, bold: true) };

        async void Submit()
        {
            string password = box.Password;
            if (password.Length < 8 && security != WifiSecurity.Open) { box.BorderBrush = Look.Danger; return; }
            _passwordFor = null;
            try
            {
                _wifiSub.Text = $"Connecting to {n.Ssid}\u2026";
                await _backend.ConnectWifiNewAsync(n.Ssid, security, password);
                await SettleWifi();
            }
            catch { /* shown by the next refresh */ }
        }

        join.MouseLeftButtonUp += (_, _) => Submit();
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) Submit(); };

        var line = new Grid { Margin = new Thickness(46, 0, 8, 8) };
        line.ColumnDefinitions.Add(new ColumnDefinition());
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(join, 1);
        line.Children.Add(box); line.Children.Add(join);
        host.Children.Add(line);
        box.Focus();
    }

    private void OnVolumeChanged(double v)
    {
        _backend.SetVolume((float)v);
        if (_muted && v > 0.001) { _muted = false; _backend.SetMute(false); }
        UpdateMuteGlyph();
    }

    private void ToggleMute()
    {
        _muted = !_muted;
        _backend.SetMute(_muted);
        UpdateMuteGlyph();
    }

    /// <summary>Brightness goes through WMI, which is slow: while dragging only every 120 ms is applied, and the last value always is.</summary>
    private void OnBrightnessChanged(double v)
    {
        _pendingBrightness = (int)Math.Round(v * 100);
        if (_brightnessTimer is null)
        {
            _brightnessTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
            _brightnessTimer.Tick += (_, _) =>
            {
                _brightnessTimer!.Stop();
                if (_pendingBrightness is int p) { _pendingBrightness = null; _backend.SetBrightness(p); }
            };
        }
        if (!_brightnessTimer.IsEnabled) _brightnessTimer.Start();
    }

    private void OnPower(PowerAction action)
    {
        if (PowerActions.NeedsConfirmation(action) && _armed != action)
        {
            Disarm();
            _armed = action;
            var (button, label) = _power[action];
            button.Background = Look.Danger;
            label.Text = "Confirm";
            label.Foreground = Look.Text;
            _armTimer ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
            _armTimer.Tick -= OnArmTimeout;
            _armTimer.Tick += OnArmTimeout;
            _armTimer.Stop();
            _armTimer.Start();
            return;
        }
        Close();
        _backend.RunPower(action);
    }

    private void OnArmTimeout(object? sender, EventArgs e)
    {
        _armTimer?.Stop();
        Disarm();
    }

    private void Disarm()
    {
        if (_armed is not { } a) return;
        _armed = null;
        var (button, label) = _power[a];
        button.Background = Brushes.Transparent;
        label.Text = PowerActions.Label(a);
        label.Foreground = Look.Dim;
    }
}
