using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;

namespace WinIsland.App.ControlCenter;

internal sealed record BluetoothDeviceInfo(string Id, string Name, bool Connected);

/// <summary>The paired Bluetooth devices and whether each is connected. (Windows connects them by itself; the panel shows the state.)</summary>
internal static class BluetoothService
{
    public static async Task<IReadOnlyList<BluetoothDeviceInfo>> PairedAsync()
    {
        var result = new List<BluetoothDeviceInfo>();
        try
        {
            var infos = await DeviceInformation.FindAllAsync(BluetoothDevice.GetDeviceSelectorFromPairingState(true));
            foreach (var info in infos)
            {
                if (result.Count >= 12) break;
                if (string.IsNullOrWhiteSpace(info.Name)) continue;
                bool connected = false;
                try
                {
                    using var device = await BluetoothDevice.FromIdAsync(info.Id);
                    connected = device?.ConnectionStatus == BluetoothConnectionStatus.Connected;
                }
                catch { /* shown as not connected */ }
                result.Add(new BluetoothDeviceInfo(info.Id, info.Name, connected));
            }
        }
        catch { /* no Bluetooth: an empty list */ }
        return result.OrderByDescending(d => d.Connected).ThenBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }
}
