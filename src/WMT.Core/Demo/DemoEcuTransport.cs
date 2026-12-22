using System.Diagnostics;
using System.Text;
using System.Threading.Channels;
using WMT.Core.Ini;
using WMT.Core.Protocol;

namespace WMT.Core.Demo;

/// <summary>
/// A simulated MS3 that speaks the real 'r' protocol, so demo mode runs the genuine session, decoder, validator,
/// logger and UI. Everything it produces is synthetic and the firmware string says so.
/// </summary>
public sealed class DemoEcuTransport(EcuDefinition def, TimeSpan? requestDelay = null, Func<double>? clock = null, DemoScenario? scenario = null) : IEcuTransport
{
    public const string DemoVersion = "MS3 1.6.1 release       DEMO MODE - SIMULATED DATA";
    readonly DemoScenario _scn = scenario ?? new DemoScenario();
    readonly long _t0 = Stopwatch.GetTimestamp();
    readonly Func<double> _now = clock ?? (() => 0);
    readonly bool _useClock = clock != null;
    readonly TimeSpan _delay = requestDelay ?? TimeSpan.FromMilliseconds(12);
    readonly Channel<byte[]> _rx = Channel.CreateUnbounded<byte[]>();
    byte[] _pending = []; int _pos;

    double Now => _useClock ? _now() : (Stopwatch.GetTimestamp() - _t0) / (double)Stopwatch.Frequency;

    public Task OpenAsync(CancellationToken ct) => Task.CompletedTask;

    public async Task WriteAsync(ReadOnlyMemory<byte> data, CancellationToken ct)
    {
        var c = data.ToArray();
        if (c.Length != 7 || c[0] != (byte)'r') return;                  // unknown command: stay silent, like a real ECU
        int off = (c[3] << 8) | c[4], n = (c[5] << 8) | c[6];
        byte[]? resp = c[2] switch
        {
            0x0f => Pad(def.Signature, n),
            0x0e => Pad(DemoVersion, n),
            0x07 when off + n <= def.RealtimeBlockSize => BuildBlock().AsSpan(off, n).ToArray(),
            0xf0 or 0xf1 or 0xf2 or 0xf3 when off + n <= WMT.Core.Logging.ToothCompositeDecoder.PageSize => LoggerPage(c[2]).AsSpan(off, n).ToArray(),
            _ => null
        };
        if (resp == null) return;
        if (_delay > TimeSpan.Zero) await Task.Delay(_delay, ct);        // emulate link/ECU latency
        _rx.Writer.TryWrite(resp);
    }

    byte[] BuildBlock()
    {
        var s = _scn.At(Now);
        var b = new byte[def.RealtimeBlockSize];
        bool f = def.Channels.TryGetValue("coolant", out var cl) && !cl.Units.Contains('C');
        double T(double c) => f ? c * 9 / 5 + 32 : c;                    // INI is built for C or F
        void S(string ch, double v) => ChannelEncoder.Set(def, b, ch, v);
        S("seconds", s.Seconds); S("rpm", s.Rpm); S("map", s.MapKpa); S("barometer", s.BaroKpa); S("tps", s.TpsPct);
        S("coolant", T(s.CltC)); S("mat", T(s.MatC)); S("batteryVoltage", s.BattV); S("afr1", s.Afr); S("afrtgt1", s.AfrTarget);
        S("advance", s.AdvanceDeg); S("pulseWidth1", s.PulseWidthMs); S("egocor1", s.EgoCorrPct); S("dwell", s.DwellMs); S("engine", 1);
        S("fuelload", s.FuelLoad); S("oilPressure", s.OilKpa); S("fuelPressure", s.FuelKpa); S("knk_rtd", s.KnockDeg);
        S("dutyCycle1", s.DutyPct); S("gear", s.Gear); S("warmupEnrich", s.CltC < 70 ? 140 : 100); S("accelEnrich", 0); S("gammaEnrich", 100);
        return b;
    }

    static byte[] LoggerPage(byte table)
    {
        return table switch
        {
            0xf0 => WMT.Core.Logging.ToothCompositeDecoder.EncodeTooth(WMT.Core.Logging.FakeTriggerLog.Tooth(syncLoss: true).Frames),
            0xf1 => WMT.Core.Logging.ToothCompositeDecoder.EncodeTooth(WMT.Core.Logging.FakeTriggerLog.Tooth().Frames),
            0xf2 => WMT.Core.Logging.ToothCompositeDecoder.EncodeComposite(WMT.Core.Logging.FakeTriggerLog.Composite(syncLoss: false).Frames),
            _ => WMT.Core.Logging.ToothCompositeDecoder.EncodeComposite(WMT.Core.Logging.FakeTriggerLog.Composite(syncLoss: true).Frames)
        };
    }

    static byte[] Pad(string s, int n) { var b = new byte[n]; Encoding.ASCII.GetBytes(s).AsSpan(0, Math.Min(n, s.Length)).CopyTo(b); return b; }

    public async Task<int> ReadAsync(Memory<byte> buffer, CancellationToken ct)
    {
        if (_pos >= _pending.Length) { _pending = await _rx.Reader.ReadAsync(ct); _pos = 0; }
        int n = Math.Min(buffer.Length, _pending.Length - _pos);
        _pending.AsMemory(_pos, n).CopyTo(buffer); _pos += n;
        return n;
    }

    public Task DiscardInputAsync(CancellationToken ct) { while (_rx.Reader.TryRead(out _)) { } _pending = []; _pos = 0; return Task.CompletedTask; }
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
