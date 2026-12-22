using WMT.Cluster;
using WMT.ClusterUi;
using Xunit;

namespace WMT.Core.Tests;

public class ClusterRuntimeCrashTests
{
    [Fact]
    public void Null_state_tuner_logger_and_setup_actions_throw_recoverable_errors()
    {
        var rt = new ClusterRuntime();
        rt.ReloadTable();
        Assert.NotNull(rt.Editor);

        var missing = Path.Combine(Path.GetTempPath(), "wmt-missing-" + Guid.NewGuid().ToString("N") + ".msl");
        Assert.ThrowsAny<Exception>(() => rt.AnalyseLogs([missing]));

        rt.EvaluateWithGrokAsync().GetAwaiter().GetResult();
        Assert.NotNull(rt.GrokEval);
        Assert.False(rt.GrokEval!.Ok);
        Assert.Contains("Analyse", rt.GrokEval.Status, StringComparison.OrdinalIgnoreCase);

        var save = Assert.Throws<InvalidOperationException>(() => rt.SaveTuneCopy());
        Assert.Contains("Import", save.Message, StringComparison.OrdinalIgnoreCase);

        var export = Assert.Throws<InvalidOperationException>(() => rt.ExportLoggerCsv());
        Assert.Contains("tooth capture", export.Message, StringComparison.OrdinalIgnoreCase);

        rt.SetLoggerMode(TriggerViewMode.Composite);
        rt.PanLogger(40);
        rt.ZoomLogger(true);
        rt.CaptureDemoLogs();
        rt.PanLogger(400);
        rt.SetLoggerMode(TriggerViewMode.Composite);
        using var bmp = new SkiaSharp.SKBitmap(800, 480);
        using var canvas = new SkiaSharp.SKCanvas(bmp);
        rt.DrawLogger(canvas, 800, 480);
        Assert.NotEqual(0, bmp.GetPixel(10, 10).Alpha);
    }

    [Fact]
    public async Task Demo_start_stop_and_page_switches_do_not_throw()
    {
        var rt = new ClusterRuntime();
        rt.SetPage(AppPage.Tuner);
        rt.SetPage(AppPage.Logger);
        rt.SetPage(AppPage.Setup);
        rt.SetPage(AppPage.Drive);
        var run = rt.StartAsync("demo");
        await Task.Delay(250);
        Assert.True(rt.Running);
        rt.Stop();
        await run;
        Assert.False(rt.Running);
        rt.SetPage(AppPage.Pit);
        rt.SetPage(AppPage.Tuner);
    }
}
