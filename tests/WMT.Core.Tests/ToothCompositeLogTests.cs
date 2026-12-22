using WMT.Core.Demo;
using WMT.Core.Logging;
using WMT.Core.Protocol;
using Xunit;

namespace WMT.Core.Tests;

public class ToothCompositeLogTests
{
    [Fact]
    public void Fake_36_minus_1_tooth_log_shows_missing_tooth_and_round_trips()
    {
        var cap = FakeTriggerLog.Tooth(rpm: 900, revolutions: 6, syncLoss: false);
        Assert.True(cap.Simulated);
        Assert.Contains(cap.Frames, f => f.MissingTooth);
        var missing = cap.Frames.Where(f => f.MissingTooth).ToList();
        var normal = cap.Frames.Where(f => !f.MissingTooth).Average(f => f.ToothTimeMs);
        Assert.All(missing, f => Assert.InRange(f.ToothTimeMs / normal, 1.7, 2.3));
        var decoded = ToothCompositeDecoder.DecodeTooth(ToothCompositeDecoder.EncodeTooth(cap.Frames), simulated: true);
        Assert.Equal(cap.Frames.Count, decoded.Frames.Count);
        Assert.Equal(cap.Frames[0].ToothTimeMs, decoded.Frames[0].ToothTimeMs, 2);
        Assert.Contains(decoded.Frames, f => f.MissingTooth);
    }

    [Fact]
    public void Composite_decoder_reads_flags_and_detects_sync_loss()
    {
        var clean = FakeTriggerLog.Composite(syncLoss: false);
        Assert.False(ToothCompositeDecoder.DetectSyncLoss(clean.Frames));
        var lost = FakeTriggerLog.Composite(syncLoss: true);
        Assert.True(lost.SyncLoss);
        Assert.True(ToothCompositeDecoder.DetectSyncLoss(lost.Frames));
        var decoded = ToothCompositeDecoder.DecodeComposite(ToothCompositeDecoder.EncodeComposite(lost.Frames), simulated: true);
        Assert.Equal(Math.Min(lost.Frames.Count, ToothCompositeDecoder.PageSize / 5), decoded.Frames.Count);
        Assert.True(decoded.SyncLoss);
        Assert.Contains(decoded.Frames, f => f.SecLevel >= 0.5);
        Assert.Contains(decoded.Frames, f => f.PriLevel >= 0.5);
    }

    [Fact]
    public void MegaLogViewer_csv_matches_tunerstudio_tooth_and_composite_headers()
    {
        var tooth = TriggerLogCsv.Tooth(FakeTriggerLog.Tooth());
        Assert.Contains("ToothTime,Time", tooth);
        Assert.Contains("ms,ms", tooth);
        Assert.Contains("DEMO MODE", tooth);
        var composite = TriggerLogCsv.Composite(FakeTriggerLog.Composite());
        Assert.StartsWith("#Firmware:", composite);
        Assert.Contains("PriLevel,SecLevel,Trigger,Sync,ToothTime,Time", composite);
        Assert.Contains("Flag,Flag,Flag,Flag,ms,ms", composite);
    }

    [Fact]
    public async Task Demo_ecu_serves_logger_pages_over_read_only_r_commands()
    {
        var def = DemoDefinition.Load(true);
        await using var demo = new DemoEcuTransport(def, TimeSpan.Zero);
        var session = new Ms3Session(demo, def) { ReadTimeout = TimeSpan.FromSeconds(2) };
        await session.ConnectAsync();
        var log = new DiagnosticLogger(session);
        var tooth = await log.CaptureToothAsync();
        var composite = await log.CaptureCompositeAsync();
        Assert.True(tooth.Frames.Count > 20);
        Assert.Contains(tooth.Frames, f => f.MissingTooth);
        Assert.True(composite.Frames.Count > 20);
        var syncErr = await log.CaptureCompositeAsync(syncError: true);
        Assert.True(syncErr.SyncLoss);
    }

    [Fact]
    public async Task Live_logger_reads_use_only_r_and_tune_session_safety_still_holds()
    {
        var sim = EcuSimulator.Running();
        sim.Pages[0xf0] = ToothCompositeDecoder.EncodeTooth(FakeTriggerLog.Tooth().Frames);
        sim.Pages[0xf2] = ToothCompositeDecoder.EncodeComposite(FakeTriggerLog.Composite(syncLoss: false).Frames);
        var ecu = new FakeEcu();
        // reuse simulator pages through a dedicated fake that answers logger tables
        await using var t = new LoggerFakeTransport(sim);
        var def = Ini.EcuDefinition.Parse(EngineTests.MiniIni.Split('\n'), true, Ini.OxygenMode.WidebandAfr);
        var session = new Ms3Session(t, def) { ReadTimeout = TimeSpan.FromSeconds(2) };
        await session.ConnectAsync();
        var page = await session.ReadLoggerPageAsync(0xf0);
        Assert.Equal(1024, page.Length);
        Assert.All(t.Commands, c => Assert.Equal((byte)'r', c[0]));
        Assert.Empty(sim.Forbidden);
        _ = ecu;
    }

    [Fact]
    public void Cluster_painters_render_grok_and_logger_frames()
    {
        using var bmp = new SkiaSharp.SKBitmap(1024, 600);
        using var canvas = new SkiaSharp.SKCanvas(bmp);
        var log = new WMT.ClusterUi.TriggerLogPainter { Theme = WMT.ClusterUi.ClusterTheme.Night };
        log.View.Tooth = FakeTriggerLog.Tooth(syncLoss: true);
        log.View.Composite = FakeTriggerLog.Composite(syncLoss: true);
        log.View.Simulated = true;
        log.Draw(canvas, 1024, 600);
        log.View.Mode = WMT.ClusterUi.TriggerViewMode.Composite;
        log.Draw(canvas, 1024, 600);
        Assert.NotEqual(0, bmp.GetPixel(20, 20).Alpha);
    }
}

sealed class LoggerFakeTransport(EcuSimulator sim) : IEcuTransport
{
    public List<byte[]> Commands { get; } = new();
    readonly Queue<byte> _out = new();
    public Task OpenAsync(CancellationToken ct) => Task.CompletedTask;
    public Task WriteAsync(ReadOnlyMemory<byte> data, CancellationToken ct)
    {
        var c = data.ToArray(); Commands.Add(c);
        var resp = sim.Respond(c);
        if (resp != null) foreach (var b in resp) _out.Enqueue(b);
        return Task.CompletedTask;
    }
    public Task<int> ReadAsync(Memory<byte> buffer, CancellationToken ct)
    {
        if (_out.Count == 0) throw new TimeoutException();
        int n = 0; while (n < buffer.Length && _out.Count > 0) buffer.Span[n++] = _out.Dequeue();
        return Task.FromResult(n);
    }
    public Task DiscardInputAsync(CancellationToken ct) { _out.Clear(); return Task.CompletedTask; }
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
