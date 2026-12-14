using Plugin.BLE;
using Plugin.BLE.Abstractions;
using Plugin.BLE.Abstractions.Contracts;
using Plugin.BLE.Abstractions.EventArgs;
using WMT.Core.Protocol;

namespace WMT.App;

/// <summary>Plugin.BLE implementation of the interface the tests mock. UNVERIFIED on hardware - this is the thinnest possible layer.</summary>
public sealed class PluginBleGattDevice : IBleGattDevice
{
    IDevice? _dev;
    readonly Dictionary<(Guid, Guid), ICharacteristic> _chars = new();
    public event Action? Disconnected;
    public int MaxWriteLength { get; private set; } = 20;

    public async Task<IReadOnlyList<BleCharacteristicInfo>> ConnectAsync(string deviceName, CancellationToken ct)
    {
        var ble = CrossBluetoothLE.Current; var adapter = ble.Adapter;
        if (ble.State != Plugin.BLE.Abstractions.Contracts.BluetoothState.On) throw new FatalLinkException("Bluetooth is turned off.");
        if (await Permissions.RequestAsync<Permissions.Bluetooth>() != PermissionStatus.Granted)
            throw new FatalLinkException("Bluetooth permission was denied. Enable it in system settings.");

        var found = new TaskCompletionSource<IDevice>();
        EventHandler<DeviceEventArgs> h = (_, e) => { if (e.Device.Name == deviceName) found.TrySetResult(e.Device); };
        adapter.DeviceDiscovered += h;
        try
        {
            _ = adapter.StartScanningForDevicesAsync(cancellationToken: ct);
            var winner = await Task.WhenAny(found.Task, Task.Delay(10_000, ct));
            if (winner != found.Task) throw new TimeoutException($"Bluetooth device '{deviceName}' not found. Is it powered and in range?");
            _dev = found.Task.Result;
        }
        finally { adapter.DeviceDiscovered -= h; await adapter.StopScanningForDevicesAsync(); }

        adapter.DeviceConnectionLost += (_, e) => { if (e.Device.Id == _dev?.Id) Disconnected?.Invoke(); };
        adapter.DeviceDisconnected += (_, e) => { if (e.Device.Id == _dev?.Id) Disconnected?.Invoke(); };
        await adapter.ConnectToDeviceAsync(_dev, cancellationToken: ct);
        try { int mtu = await _dev.RequestMtuAsync(247); MaxWriteLength = Math.Max(20, mtu - 3); } catch { /* iOS negotiates itself */ }

        var infos = new List<BleCharacteristicInfo>();
        foreach (var svc in await _dev.GetServicesAsync(ct))
            foreach (var c in await svc.GetCharacteristicsAsync())
            {
                _chars[(svc.Id, c.Id)] = c;
                infos.Add(new(svc.Id, c.Id, c.CanUpdate, c.CanWrite, c.Properties.HasFlag(CharacteristicPropertyType.WriteWithoutResponse)));
            }
        return infos;
    }

    public async Task WriteAsync(Guid service, Guid characteristic, ReadOnlyMemory<byte> data, bool withoutResponse, CancellationToken ct)
    {
        var c = _chars[(service, characteristic)];
        c.WriteType = withoutResponse ? CharacteristicWriteType.WithoutResponse : CharacteristicWriteType.WithResponse;
        await c.WriteAsync(data.ToArray(), ct);
    }

    public async Task SubscribeAsync(Guid service, Guid characteristic, Action<byte[]> onData, CancellationToken ct)
    {
        var c = _chars[(service, characteristic)];
        c.ValueUpdated += (_, e) => onData(e.Characteristic.Value);
        await c.StartUpdatesAsync(ct);
    }

    public async ValueTask DisposeAsync()
    {
        if (_dev != null) try { await CrossBluetoothLE.Current.Adapter.DisconnectDeviceAsync(_dev); } catch { }
    }
}
