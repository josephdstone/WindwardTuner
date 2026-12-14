using System.Text;
using WMT.Core.Protocol;

namespace WMT.Core.Tests;

/// <summary>
/// TEST-ONLY ECU model: answers the 'r' commands the real MS3 answers. Used behind fake transports / fake BLE radios.
/// It lives in the test project and is never referenced by the app.
/// </summary>
public sealed class EcuSimulator
{
    public byte[] Block = new byte[512];
    public string Signature = "MS3 Format 0592.13P";
    public string Version = "MS3 1.6.1 release       20241111 11:05GMT (c) JSM/KC *******";
    public int RealtimeServed, BytesServed;

    /// <summary>Configuration pages by identifier byte (the second byte of the page id), for tune-read tests.</summary>
    public Dictionary<byte, byte[]> Pages = new();
    public bool CrcSupported = true;
    public int CorruptPageReads;           // flip a byte in the next N page-read replies
    public List<string> Forbidden = new(); // every command byte seen that is not a read; tests assert this stays empty

    public byte[]? Respond(byte[] c)
    {
        if (c.Length != 7 || (c[0] != (byte)'r' && c[0] != (byte)'k')) { Forbidden.Add(BitConverter.ToString(c)); throw new InvalidOperationException("Unexpected command " + BitConverter.ToString(c)); }
        int off = (c[3] << 8) | c[4], n = (c[5] << 8) | c[6];
        if (c[0] == (byte)'k')
        {
            if (!CrcSupported) return null;
            var crc = WMT.Core.Tuning.Crc32.Of(Pages[c[2]]);
            return [(byte)(crc >> 24), (byte)(crc >> 16), (byte)(crc >> 8), (byte)crc];
        }
        if (Pages.TryGetValue(c[2], out var pg))
        {
            var r = pg.AsSpan(off, n).ToArray();
            if (CorruptPageReads > 0) { CorruptPageReads--; r[0] ^= 0xFF; }
            return r;
        }
        switch (c[2])
        {
            case 0x0f: return Pad(Signature, n);
            case 0x0e: return Pad(Version, n);
            case 0x07:
                RealtimeServed++; BytesServed += n;
                return Block.AsSpan(off, n).ToArray();
            default: throw new InvalidOperationException("table " + c[2]);
        }
    }
    static byte[] Pad(string s, int n) { var b = new byte[n]; Encoding.ASCII.GetBytes(s).AsSpan(0, Math.Min(n, s.Length)).CopyTo(b); return b; }

    public void SetS16(int offset, int v) { Block[offset] = (byte)(v >> 8); Block[offset + 1] = (byte)v; }
    public void SetU16(int offset, int v) => SetS16(offset, v);

    /// <summary>A plausible warm, idling Miata (values chosen to pass the plausibility checks).</summary>
    public static EcuSimulator Running()
    {
        var e = new EcuSimulator();
        e.SetU16(6, 2850); e.SetS16(16, 1013); e.SetS16(18, 1500); e.SetS16(22, 2120); e.SetS16(26, 138);
        e.Block[252] = 147; e.Block[11] = 0b01;
        return e;
    }
}

/// <summary>Serial-style fake transport (TCP/USB stand-in).</summary>
public sealed class FakeEcu : IEcuTransport
{
    public EcuSimulator Sim { get; } = EcuSimulator.Running();
    public byte[] Block => Sim.Block;
    public string Signature { get => Sim.Signature; set => Sim.Signature = value; }
    public string Version { get => Sim.Version; set => Sim.Version = value; }
    public bool Silent;                    // dead link: requests are swallowed
    public int DropNextResponses;          // lost replies
    public int DieAfterRealtime = -1;      // after N realtime replies the link throws IOException
    public Exception? OpenError;           // fail OpenAsync
    public List<byte[]> Commands { get; } = new();
    readonly Queue<byte> _out = new();
    bool _dead;

    public Task OpenAsync(CancellationToken ct) => OpenError != null ? Task.FromException(OpenError) : Task.CompletedTask;
    public Task WriteAsync(ReadOnlyMemory<byte> data, CancellationToken ct)
    {
        var c = data.ToArray(); Commands.Add(c);
        if (Silent) return Task.CompletedTask;
        if (DropNextResponses > 0) { DropNextResponses--; return Task.CompletedTask; }
        if (DieAfterRealtime >= 0 && c[2] == 0x07 && Sim.RealtimeServed >= DieAfterRealtime) { _dead = true; return Task.CompletedTask; }
        var resp = Sim.Respond(c); if (resp == null) return Task.CompletedTask;   // unsupported command: silence, as a real ECU would
        foreach (var b in resp) _out.Enqueue(b);
        return Task.CompletedTask;
    }

    public async Task<int> ReadAsync(Memory<byte> buffer, CancellationToken ct)
    {
        while (_out.Count == 0)
        {
            if (_dead) throw new IOException("link lost");
            await Task.Delay(2, ct);
        }
        int i = 0; while (i < buffer.Length && _out.Count > 0) buffer.Span[i++] = _out.Dequeue();
        return i;
    }
    public Task DiscardInputAsync(CancellationToken ct) { _out.Clear(); return Task.CompletedTask; }
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    public void SetS16(int offset, int v) => Sim.SetS16(offset, v);
    public void SetU16(int offset, int v) => Sim.SetU16(offset, v);
}

public enum BleLayout { Nordic, Hm10, VendorGeneric, NoSerialService }

/// <summary>Mock BLE radio + serial-bridge adapter in front of an <see cref="EcuSimulator"/>.</summary>
public sealed class FakeBleDevice(EcuSimulator sim, BleLayout layout = BleLayout.Nordic) : IBleGattDevice
{
    public static readonly Guid VendorSvc = Guid.Parse("0000abf0-0000-1000-8000-00805f9b34fb");
    public static readonly Guid VendorWrite = Guid.Parse("0000abf1-0000-1000-8000-00805f9b34fb");
    public static readonly Guid VendorNotify = Guid.Parse("0000abf2-0000-1000-8000-00805f9b34fb");

    public int NotifyChunk = 20, MaxWrite = 20, Latency;
    public int DropAfterRealtime = -1;
    public string? RequestedName;
    public List<int> WriteSizes { get; } = [];
    public bool? LastWriteWithoutResponse;
    public event Action? Disconnected;
    public int MaxWriteLength => MaxWrite;

    Action<byte[]>? _onData; Guid _notifyChr;
    readonly List<byte> _cmd = [];
    int _delivered;
    bool _dropped;

    public Task<IReadOnlyList<BleCharacteristicInfo>> ConnectAsync(string name, CancellationToken ct)
    {
        RequestedName = name;
        var std = Guid.Parse("00001800-0000-1000-8000-00805f9b34fb");
        var list = new List<BleCharacteristicInfo> { new(std, Guid.Parse("00002a00-0000-1000-8000-00805f9b34fb"), false, false, false) };
        var p = BleUartProfile.Nordic;
        switch (layout)
        {
            case BleLayout.Nordic:
                list.Add(new(p.Service, p.Write, false, true, true)); list.Add(new(p.Service, p.Notify, true, false, false)); break;
            case BleLayout.Hm10:
                list.Add(new(BleUartProfile.Hm10.Service, BleUartProfile.Hm10.Write, true, true, true)); break;
            case BleLayout.VendorGeneric:
                list.Add(new(VendorSvc, VendorWrite, false, false, true)); list.Add(new(VendorSvc, VendorNotify, true, false, false)); break;
            case BleLayout.NoSerialService:
                list.Add(new(Guid.Parse("0000180f-0000-1000-8000-00805f9b34fb"), Guid.Parse("00002a19-0000-1000-8000-00805f9b34fb"), true, false, false)); break;
        }
        return Task.FromResult<IReadOnlyList<BleCharacteristicInfo>>(list);
    }

    public Task SubscribeAsync(Guid service, Guid characteristic, Action<byte[]> onData, CancellationToken ct)
    { _onData = onData; _notifyChr = characteristic; return Task.CompletedTask; }

    public Task WriteAsync(Guid service, Guid characteristic, ReadOnlyMemory<byte> data, bool withoutResponse, CancellationToken ct)
    {
        WriteSizes.Add(data.Length); LastWriteWithoutResponse = withoutResponse;
        if (data.Length > MaxWrite) throw new InvalidOperationException("write exceeds MTU");
        if (_dropped) return Task.CompletedTask;
        _cmd.AddRange(data.ToArray());
        while (_cmd.Count >= 7)
        {
            var c = _cmd.Take(7).ToArray(); _cmd.RemoveRange(0, 7);
            if (DropAfterRealtime >= 0 && c[2] == 0x07 && _delivered >= DropAfterRealtime)
            { _dropped = true; Task.Run(() => Disconnected?.Invoke()); return Task.CompletedTask; }
            var resp = sim.Respond(c)!;
            if (c[2] == 0x07) _delivered++;
            _ = Task.Run(async () =>
            {
                for (int i = 0; i < resp.Length; i += NotifyChunk)
                {
                    if (Latency > 0) await Task.Delay(Latency);
                    _onData!(resp.AsSpan(i, Math.Min(NotifyChunk, resp.Length - i)).ToArray());
                }
            });
        }
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

public sealed class FakeFactory(Func<int, TransportTarget, IEcuTransport> make) : ITransportFactory
{
    public int Created;
    public List<TransportTarget> Targets { get; } = new();
    public IEcuTransport Create(TransportTarget t) { Targets.Add(t); return make(++Created, t); }
}
