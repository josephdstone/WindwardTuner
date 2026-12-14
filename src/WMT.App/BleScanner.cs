using Plugin.BLE;
using WMT.Core.Protocol;

namespace WMT.App;

/// <summary>Lists nearby Bluetooth LE devices so the adapter can be picked instead of typed. Unverified on hardware.</summary>
public static class BleScanner
{
    public static async Task<IReadOnlyList<string>> ScanAsync(TimeSpan duration, CancellationToken ct = default)
    {
        var ble = CrossBluetoothLE.Current;
        if (ble.State != Plugin.BLE.Abstractions.Contracts.BluetoothState.On) throw new FatalLinkException("Bluetooth is turned off.");
        if (await Permissions.RequestAsync<Permissions.Bluetooth>() != PermissionStatus.Granted)
            throw new FatalLinkException("Bluetooth permission was denied. Enable it in system settings.");
        var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        var a = ble.Adapter; a.ScanTimeout = (int)duration.TotalMilliseconds;
        a.DeviceDiscovered += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Device.Name)) lock (names) names.Add(e.Device.Name); };
        await a.StartScanningForDevicesAsync(cancellationToken: ct);
        lock (names) return names.ToList();
    }
}
