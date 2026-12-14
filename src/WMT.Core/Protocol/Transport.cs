using System.Net.Sockets;

namespace WMT.Core.Protocol;

/// <summary>
/// A byte pipe to the ECU. The engine only knows this interface; each platform supplies its own
/// (Android Bluetooth SPP / USB-serial, iOS BLE or MFi accessory, Wi-Fi TCP serial bridge, ...).
/// </summary>
public interface IEcuTransport : IAsyncDisposable
{
    Task OpenAsync(CancellationToken ct);
    Task WriteAsync(ReadOnlyMemory<byte> data, CancellationToken ct);
    /// <summary>Reads at least one byte (or throws on cancellation). Returns 0 only if the link closed.</summary>
    Task<int> ReadAsync(Memory<byte> buffer, CancellationToken ct);
    /// <summary>Drop any bytes already received (used to resync after a timeout).</summary>
    Task DiscardInputAsync(CancellationToken ct);
    /// <summary>
    /// Polling ranges separated by no more than this many bytes are fetched as one request. A request round trip is cheap on
    /// a wired serial/TCP link but costs a whole connection interval on BLE, so BLE prefers fewer, larger reads.
    /// </summary>
    int PreferredRangeMergeGap => 24;
}

/// <summary>Raw TCP to a Wi-Fi/serial bridge (e.g. ESP-based or commercial Wi-Fi-serial adapters). Works on iOS and Android.</summary>
public sealed class TcpTransport(string host, int port) : IEcuTransport
{
    TcpClient? _client;
    NetworkStream? _stream;

    public async Task OpenAsync(CancellationToken ct)
    {
        _client = new TcpClient { NoDelay = true };
        await _client.ConnectAsync(host, port, ct);
        _stream = _client.GetStream();
    }

    public async Task WriteAsync(ReadOnlyMemory<byte> data, CancellationToken ct)
    {
        await _stream!.WriteAsync(data, ct);
        await _stream.FlushAsync(ct);
    }

    public Task<int> ReadAsync(Memory<byte> buffer, CancellationToken ct) => _stream!.ReadAsync(buffer, ct).AsTask();

    public async Task DiscardInputAsync(CancellationToken ct)
    {
        var junk = new byte[512];
        await Task.Delay(30, ct); // let in-flight bytes land first
        while (_client!.Available > 0) await _stream!.ReadAsync(junk, ct);
    }

    public ValueTask DisposeAsync() { _stream?.Dispose(); _client?.Dispose(); return ValueTask.CompletedTask; }
}
