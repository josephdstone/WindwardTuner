using System.Threading.Channels;

namespace WMT.Core.Protocol;

/// <summary>Errors retrying cannot fix (permission denied, Bluetooth off, adapter has no serial service, unsupported ECU).</summary>
public class FatalLinkException(string msg, Exception? inner = null) : Exception(msg, inner);

public sealed record BleCharacteristicInfo(Guid Service, Guid Id, bool CanNotify, bool CanWrite, bool CanWriteNoResponse);

/// <summary>
/// The minimum BLE surface WMT needs. The MAUI app implements it over Plugin.BLE; tests implement it with a mock,
/// so all the framing, profile-detection and reconnect logic is verified without a radio.
/// </summary>
public interface IBleGattDevice : IAsyncDisposable
{
    event Action? Disconnected;
    /// <summary>Scan for <paramref name="deviceName"/>, connect, negotiate MTU, and list all characteristics.</summary>
    Task<IReadOnlyList<BleCharacteristicInfo>> ConnectAsync(string deviceName, CancellationToken ct);
    /// <summary>Largest payload one write may carry (MTU - 3, at least 20).</summary>
    int MaxWriteLength { get; }
    Task WriteAsync(Guid service, Guid characteristic, ReadOnlyMemory<byte> data, bool withoutResponse, CancellationToken ct);
    Task SubscribeAsync(Guid service, Guid characteristic, Action<byte[]> onData, CancellationToken ct);
}

public sealed record BleUartProfile(string Name, Guid Service, Guid Write, Guid Notify)
{
    public static readonly BleUartProfile Nordic = new("Nordic UART",
        Guid.Parse("6E400001-B5A8-F393-E0A9-E50E24DCCA9E"), Guid.Parse("6E400002-B5A8-F393-E0A9-E50E24DCCA9E"), Guid.Parse("6E400003-B5A8-F393-E0A9-E50E24DCCA9E"));
    public static readonly BleUartProfile Hm10 = new("HM-10 / FFE0",
        Guid.Parse("0000FFE0-0000-1000-8000-00805F9B34FB"), Guid.Parse("0000FFE1-0000-1000-8000-00805F9B34FB"), Guid.Parse("0000FFE1-0000-1000-8000-00805F9B34FB"));
    public static readonly BleUartProfile[] Known = [Nordic, Hm10];
}

/// <summary>Serial-over-BLE link. Picks a known UART profile or, failing that, any vendor service with a notify + a write characteristic.</summary>
public sealed class BleUartTransport(IBleGattDevice device, string deviceName) : IEcuTransport
{
    static readonly HashSet<ushort> StandardServices = [0x1800, 0x1801, 0x180A, 0x180F]; // GAP, GATT, device info, battery
    readonly Channel<byte[]> _rx = Channel.CreateUnbounded<byte[]>();
    byte[] _pending = [];
    int _pos;
    Guid _svc, _writeChr; bool _noResp;

    public string? ProfileName { get; private set; }
    public int PreferredRangeMergeGap => 128;

    public async Task OpenAsync(CancellationToken ct)
    {
        device.Disconnected += () => _rx.Writer.TryComplete(new IOException("Bluetooth link lost."));
        var chars = await device.ConnectAsync(deviceName, ct);

        Guid notifyChr;
        var prof = BleUartProfile.Known.FirstOrDefault(p =>
            chars.Any(c => c.Service == p.Service && c.Id == p.Write && (c.CanWrite || c.CanWriteNoResponse)) &&
            chars.Any(c => c.Service == p.Service && c.Id == p.Notify && c.CanNotify));
        if (prof != null)
        {
            (_svc, _writeChr, notifyChr, ProfileName) = (prof.Service, prof.Write, prof.Notify, prof.Name);
        }
        else
        {
            var svc = chars.GroupBy(c => c.Service)
                .FirstOrDefault(g => !IsStandard(g.Key) && g.Any(c => c.CanNotify) && g.Any(c => c.CanWrite || c.CanWriteNoResponse))
                ?? throw new FatalLinkException("This Bluetooth device exposes no serial-style service. Services found: " +
                    string.Join(", ", chars.Select(c => c.Service).Distinct()));
            var n = svc.First(c => c.CanNotify);
            var w = svc.FirstOrDefault(c => c.Id != n.Id && (c.CanWrite || c.CanWriteNoResponse)) ?? svc.First(c => c.CanWrite || c.CanWriteNoResponse);
            (_svc, _writeChr, notifyChr, ProfileName) = (svc.Key, w.Id, n.Id, $"Generic UART ({svc.Key})");
        }
        _noResp = chars.First(c => c.Service == _svc && c.Id == _writeChr) is { CanWriteNoResponse: true };
        await device.SubscribeAsync(_svc, notifyChr, b => _rx.Writer.TryWrite(b), ct);
    }

    static bool IsStandard(Guid g)
    {
        var s = g.ToString("D");
        return s.EndsWith("-0000-1000-8000-00805f9b34fb", StringComparison.OrdinalIgnoreCase)
            && ushort.TryParse(s[4..8], System.Globalization.NumberStyles.HexNumber, null, out var u) && StandardServices.Contains(u);
    }

    public async Task WriteAsync(ReadOnlyMemory<byte> data, CancellationToken ct)
    {
        int max = Math.Max(device.MaxWriteLength, 20);
        for (int i = 0; i < data.Length; i += max)
            await device.WriteAsync(_svc, _writeChr, data.Slice(i, Math.Min(max, data.Length - i)), _noResp, ct);
    }

    public async Task<int> ReadAsync(Memory<byte> buffer, CancellationToken ct)
    {
        if (_pos >= _pending.Length)
        {
            try { _pending = await _rx.Reader.ReadAsync(ct); _pos = 0; }
            catch (ChannelClosedException e) { throw e.InnerException as IOException ?? new IOException("Bluetooth link closed.", e); }
        }
        int n = Math.Min(buffer.Length, _pending.Length - _pos);
        _pending.AsMemory(_pos, n).CopyTo(buffer);
        _pos += n;
        return n;
    }

    public async Task DiscardInputAsync(CancellationToken ct)
    {
        await Task.Delay(60, ct);   // BLE notifications trail the request by a connection interval or two
        while (_rx.Reader.TryRead(out _)) { }
        _pending = []; _pos = 0;
    }

    public ValueTask DisposeAsync() => device.DisposeAsync();
}
