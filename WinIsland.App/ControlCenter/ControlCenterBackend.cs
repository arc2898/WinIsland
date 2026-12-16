using Windows.Devices.Radios;
using WinIsland.Core.ControlCenter;

namespace WinIsland.App.ControlCenter;

/// <summary>Everything the Control Center panel asks of the system. A seam, so that the panel can be shown and tested with a fake.</summary>
internal interface IControlCenterBackend
{
    Task<RadiosState> GetRadiosAsync();
    Task<bool> SetWifiAsync(bool on);
    Task<bool> SetBluetoothAsync(bool on);
    Task<bool> SetAirplaneAsync(bool on);

    Task<WifiSnapshot> ScanWifiAsync(bool rescan);
    Task<bool> ConnectWifiKnownAsync(string profileName);
    Task<bool> ConnectWifiNewAsync(string ssid, WifiSecurity security, string? password);
    Task DisconnectWifiAsync();
    Task<IReadOnlyList<BluetoothDeviceInfo>> PairedBluetoothAsync();

    float? GetVolume();
    void SetVolume(float level);
    bool? GetMute();
    void SetMute(bool mute);
    int? GetBrightness();
    void SetBrightness(int percent);

    BatteryInfo GetBattery();
    void RunPower(PowerAction action);
    void OpenUri(string uri);
}

/// <summary>The real thing.</summary>
internal sealed class SystemBackend : IControlCenterBackend
{
    private readonly RadioService _radios = new();
    private readonly WifiService _wifi = new();
    private readonly AudioService _audio = new();
    private readonly BrightnessService _brightness = new();

    public Task<RadiosState> GetRadiosAsync() => _radios.GetAsync();
    public Task<bool> SetWifiAsync(bool on) => _radios.SetAsync(RadioKind.WiFi, on);
    public Task<bool> SetBluetoothAsync(bool on) => _radios.SetAsync(RadioKind.Bluetooth, on);
    public Task<bool> SetAirplaneAsync(bool on) => _radios.SetAirplaneAsync(on);

    public Task<WifiSnapshot> ScanWifiAsync(bool rescan) => _wifi.ScanAsync(rescan);
    public Task<bool> ConnectWifiKnownAsync(string profileName) => _wifi.ConnectKnownAsync(profileName);
    public Task<bool> ConnectWifiNewAsync(string ssid, WifiSecurity security, string? password) => _wifi.ConnectNewAsync(ssid, security, password);
    public Task DisconnectWifiAsync() => _wifi.DisconnectAsync();
    public Task<IReadOnlyList<BluetoothDeviceInfo>> PairedBluetoothAsync() => BluetoothService.PairedAsync();

    public float? GetVolume() => _audio.GetVolume();
    public void SetVolume(float level) => _audio.SetVolume(level);
    public bool? GetMute() => _audio.GetMute();
    public void SetMute(bool mute) => _audio.SetMute(mute);
    public int? GetBrightness() => _brightness.Get();
    public void SetBrightness(int percent) => _brightness.Set(percent);

    public BatteryInfo GetBattery() => PowerService.GetBattery();
    public void RunPower(PowerAction action) => PowerService.Run(action);
    public void OpenUri(string uri) => PowerService.OpenUri(uri);
}
