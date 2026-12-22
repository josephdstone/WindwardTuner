using WMT.ClusterUi;
using WMT.Core.Diagnostics;
using WMT.Core.Logging;
using WMT.Core.Ui;
using Xunit;

namespace WMT.Core.Tests;

public class CrashResilienceTests
{
    [Fact]
    public void Crash_log_writes_full_exception_and_never_throws()
    {
        var path = Path.Combine(Path.GetTempPath(), "wmt-crash-" + Guid.NewGuid().ToString("N"), "crash.log");
        CrashLog.SetPathOverride(path);
        try
        {
            CrashLog.Write("unit-test", new InvalidOperationException("boom"), "recovered");
            Assert.True(File.Exists(path));
            var text = File.ReadAllText(path);
            Assert.Contains("unit-test", text);
            Assert.Contains("boom", text);
            Assert.Contains("InvalidOperationException", text);
            CrashLog.SetPathOverride("/proc/does-not-exist/crash.log");
            CrashLog.Write("unit-test", new IOException("still safe"));
        }
        finally
        {
            CrashLog.SetPathOverride(null);
            try { Directory.Delete(Path.GetDirectoryName(path)!, true); } catch { }
        }
    }

    [Fact]
    public void Sample_history_and_trace_survive_concurrent_push_snapshot_and_clear()
    {
        var hist = new SampleHistory(90);
        var trace = new ClusterTrace(200);
        var errors = new List<Exception>();
        Parallel.For(0, 8, i =>
        {
            try
            {
                for (int n = 0; n < 400; n++)
                {
                    hist.Push("rpm", (n % 100) / 100.0);
                    hist.Snapshot("rpm");
                    trace.Push(n * 0.01, 0.4f, 0.5f);
                    trace.Snapshot(1.0);
                    if (n % 50 == 0) { hist.Clear(); trace.Clear(); }
                }
            }
            catch (Exception ex) { lock (errors) errors.Add(ex); }
        });
        Assert.Empty(errors);
    }

    [Fact]
    public void Logger_window_never_throws_when_panned_past_a_short_or_switched_capture()
    {
        Assert.False(TriggerLogPainter.TryWindow(0, 0, 80, out _, out _));
        Assert.True(TriggerLogPainter.TryWindow(3, 0, 80, out var start, out var count));
        Assert.Equal(0, start);
        Assert.Equal(3, count);
        Assert.True(TriggerLogPainter.TryWindow(144, 200, 80, out start, out count));
        Assert.Equal(143, start);
        Assert.Equal(1, count);
        Assert.True(TriggerLogPainter.TryWindow(288, 280, 80, out start, out count));
        Assert.Equal(8, count);
    }

    [Fact]
    public void Logger_painter_draws_short_captures_and_mode_switch_after_pan()
    {
        using var bmp = new SkiaSharp.SKBitmap(800, 480);
        using var canvas = new SkiaSharp.SKCanvas(bmp);
        var painter = new TriggerLogPainter { Theme = ClusterTheme.Night };
        var tooth = FakeTriggerLog.Tooth(syncLoss: true);
        painter.View.Tooth = new ToothLogCapture(tooth.Frames.Take(3).ToList(), true, "short");
        painter.View.Mode = TriggerViewMode.Tooth;
        painter.Draw(canvas, 800, 480);

        painter.View.Tooth = tooth;
        painter.View.Composite = FakeTriggerLog.Composite(syncLoss: true);
        painter.View.WindowStart = 240;
        painter.View.Mode = TriggerViewMode.Composite;
        painter.Draw(canvas, 800, 480);
        Assert.NotEqual(0, bmp.GetPixel(20, 20).Alpha);
    }

    [Fact]
    public void Table_painter_and_cell_hit_test_tolerate_missing_table()
    {
        using var bmp = new SkiaSharp.SKBitmap(640, 400);
        using var canvas = new SkiaSharp.SKCanvas(bmp);
        var painter = new TablePainter { Theme = ClusterTheme.Night };
        painter.Draw(canvas, 640, 400);
        Assert.False(painter.TryCellAt(10, 10, out _, out _));
    }
}
