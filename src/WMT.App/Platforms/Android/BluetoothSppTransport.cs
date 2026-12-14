using Android.Bluetooth;
using Java.Util;
using WMT.Core.Protocol;

namespace WMT.App;

/// <summary>
/// Classic Bluetooth (SPP/RFCOMM) link to a paired serial adapter. UNVERIFIED on hardware.
/// Reads poll IsDataAvailable instead of blocking, because Android's stream reads ignore cancellation
/// and closing the socket on a timeout would drop the link.
/// </summary>
public sealed class BluetoothSppTransport(string deviceName) : IEcuTransport
{
    static readonly UUID Spp = UUID.FromString("00001101-0000-1000-8000-00805F9B34FB")!;
    BluetoothSocket? _socket;

    public async Task OpenAsync(CancellationToken ct)
    {
        if (await Permissions.CheckStatusAsync<Permissions.Bluetooth>() != PermissionStatus.Granted &&
            await Permissions.RequestAsync<Permissions.Bluetooth>() != PermissionStatus.Granted)
            throw new InvalidOperationException("Bluetooth permission denied.");

        var adapter = BluetoothAdapter.DefaultAdapter ?? throw new InvalidOperationException("No Bluetooth adapter.");
        var dev = adapter.BondedDevices?.FirstOrDefault(d => d.Name == deviceName)
            ?? throw new InvalidOperationException($"'{deviceName}' is not paired. Pair it in Android settings first.");
        adapter.CancelDiscovery();   // discovery slows or breaks RFCOMM connects
        _socket = dev.CreateRfcommSocketToServiceRecord(Spp)!;
        await Task.Run(() => _socket.Connect(), ct);
    }

    public async Task WriteAsync(ReadOnlyMemory<byte> data, CancellationToken ct)
    {
        var buf = data.ToArray();
        await _socket!.OutputStream!.WriteAsync(buf, 0, buf.Length, ct);
        await _socket.OutputStream.FlushAsync(ct);
    }

    public async Task<int> ReadAsync(Memory<byte> buffer, CancellationToken ct)
    {
        var input = _socket!.InputStream!;
        while (!input.IsDataAvailable()) { ct.ThrowIfCancellationRequested(); await Task.Delay(4, ct); }
        var tmp = new byte[buffer.Length];
        int n = await input.ReadAsync(tmp, 0, tmp.Length, ct);
        tmp.AsSpan(0, n).CopyTo(buffer.Span);
        return n;
    }

    public async Task DiscardInputAsync(CancellationToken ct)
    {
        await Task.Delay(30, ct);
        var input = _socket!.InputStream!; var junk = new byte[256];
        while (input.IsDataAvailable()) await input.ReadAsync(junk, 0, junk.Length, ct);
    }

    public ValueTask DisposeAsync() { _socket?.Close(); return ValueTask.CompletedTask; }
}
