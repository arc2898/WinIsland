using Windows.Devices.Radios;

namespace WinIsland.App.ControlCenter;

internal readonly record struct RadiosState(bool WifiPresent, bool WifiOn, bool BluetoothPresent, bool BluetoothOn, bool Airplane)
{
    public static RadiosState None => new(false, false, false, false, false);
}

/// <summary>
/// The Wi-Fi and Bluetooth radios through the Windows radio API (the same one Settings uses). Airplane mode is "every radio off";
/// it remembers which ones were on so that turning it off brings back the same ones.
/// </summary>
internal sealed class RadioService
{
    private readonly HashSet<string> _onBeforeAirplane = new(StringComparer.Ordinal);
    private bool _access;

    private async Task<IReadOnlyList<Radio>> RadiosAsync()
    {
        if (!_access)
        {
            var status = await Radio.RequestAccessAsync();
            _access = status == RadioAccessStatus.Allowed;
            if (!_access) return Array.Empty<Radio>();
        }
        return await Radio.GetRadiosAsync();
    }

    public async Task<RadiosState> GetAsync()
    {
        try
        {
            var radios = await RadiosAsync();
            bool wifi = false, wifiOn = false, bt = false, btOn = false, anyOn = false, any = false;
            foreach (var r in radios)
            {
                any = true;
                bool on = r.State == RadioState.On;
                anyOn |= on;
                if (r.Kind == RadioKind.WiFi) { wifi = true; wifiOn |= on; }
                else if (r.Kind == RadioKind.Bluetooth) { bt = true; btOn |= on; }
            }
            return new RadiosState(wifi, wifiOn, bt, btOn, Airplane: any && !anyOn);
        }
        catch { return RadiosState.None; }
    }

    public async Task<bool> SetAsync(RadioKind kind, bool on)
    {
        try
        {
            bool ok = false;
            foreach (var r in await RadiosAsync())
            {
                if (r.Kind != kind) continue;
                ok |= await r.SetStateAsync(on ? RadioState.On : RadioState.Off) == RadioAccessStatus.Allowed;
            }
            return ok;
        }
        catch { return false; }
    }

    public async Task<bool> SetAirplaneAsync(bool airplane)
    {
        try
        {
            bool ok = false;
            foreach (var r in await RadiosAsync())
            {
                string id = r.Kind + ":" + r.Name;
                if (airplane)
                {
                    if (r.State == RadioState.On) _onBeforeAirplane.Add(id);
                    ok |= await r.SetStateAsync(RadioState.Off) == RadioAccessStatus.Allowed;
                }
                else if (_onBeforeAirplane.Count == 0 || _onBeforeAirplane.Contains(id) || r.Kind is RadioKind.WiFi or RadioKind.Bluetooth)
                {
                    ok |= await r.SetStateAsync(RadioState.On) == RadioAccessStatus.Allowed;
                }
            }
            if (!airplane) _onBeforeAirplane.Clear();
            return ok;
        }
        catch { return false; }
    }
}
