using SkiaSharp;
using WMT.Core.Logging;

namespace WMT.ClusterUi;

public enum TriggerViewMode { Tooth, Composite }

public sealed class TriggerLogView
{
    public TriggerViewMode Mode { get; set; } = TriggerViewMode.Tooth;
    public ToothLogCapture? Tooth { get; set; }
    public CompositeLogCapture? Composite { get; set; }
    public TriggerLogCapture? Trigger { get; set; }
    public int WindowStart { get; set; }
    public int WindowCount { get; set; } = 80;
    public bool Simulated { get; set; }
}

/// <summary>Tooth bar chart and composite crank/cam/sync waveforms for 7"/10" cluster screens.</summary>
public sealed class TriggerLogPainter
{
    public TriggerLogView View { get; } = new();
    public ClusterTheme Theme { get; set; } = ClusterTheme.Night;

    public void Draw(SKCanvas canvas, int width, int height)
    {
        var th = Theme;
        canvas.Clear(th.Bg0);
        using var title = Paint(th.Text, 20, true);
        using var dim = Paint(th.TextDim, 13, false);
        using var badge = Paint(th.Demo, 13, true);
        canvas.DrawText(View.Mode == TriggerViewMode.Tooth ? "Tooth logger" : "Composite logger", 16, 28, title);
        if (View.Simulated) canvas.DrawText("DEMO · SIMULATED", 220, 28, badge);

        bool syncLoss = View.Composite?.SyncLoss == true;
        using var status = Paint(syncLoss ? th.Danger : th.Ok, 14, true);
        canvas.DrawText(syncLoss ? "SYNC LOSS" : "SYNC OK", width - 140, 28, status);

        var plot = new SKRect(16, 48, width - 16, height - 36);
        using var card = new SKPaint { Color = th.Bg1, IsAntialias = true };
        canvas.DrawRoundRect(plot, 12, 12, card);

        if (View.Mode == TriggerViewMode.Tooth) DrawTooth(canvas, plot, th, dim);
        else DrawComposite(canvas, plot, th, dim);

        canvas.DrawText("Zoom / pan with the buttons. Missing tooth is the tall bar. Export CSV for MegaLogViewer.", 16, height - 12, dim);
    }

    void DrawTooth(SKCanvas canvas, SKRect plot, ClusterTheme th, SKPaint dim)
    {
        var frames = View.Tooth?.Frames;
        if (frames == null || frames.Count == 0)
        {
            canvas.DrawText("No tooth capture yet. Start capture or run demo.", plot.MidX - 160, plot.MidY, dim);
            return;
        }
        if (!TryWindow(frames.Count, View.WindowStart, View.WindowCount, out int start, out int count))
        {
            canvas.DrawText("No tooth capture yet. Start capture or run demo.", plot.MidX - 160, plot.MidY, dim);
            return;
        }
        double max = 0.1;
        for (int i = 0; i < count; i++) max = Math.Max(max, frames[start + i].ToothTimeMs);
        float pad = 18, baseY = plot.Bottom - 28, top = plot.Top + 18;
        float bw = (plot.Width - pad * 2) / count;
        using var bar = new SKPaint { IsAntialias = true };
        using var label = Paint(th.TextDim, 11, false);
        for (int i = 0; i < count; i++)
        {
            var f = frames[start + i];
            float h = (float)(f.ToothTimeMs / max) * (baseY - top);
            bar.Color = f.MissingTooth ? th.Warn : th.Accent;
            canvas.DrawRect(plot.Left + pad + i * bw + 1, baseY - h, Math.Max(2, bw - 2), h, bar);
        }
        canvas.DrawText($"Tooth time ms   window {start + 1}–{start + count} of {frames.Count}   max {max:0.00} ms", plot.Left + 12, plot.Bottom - 8, label);
        canvas.DrawText("MISSING TOOTH", plot.Right - 130, plot.Top + 16, Paint(th.Warn, 12, true));
    }

    void DrawComposite(SKCanvas canvas, SKRect plot, ClusterTheme th, SKPaint dim)
    {
        var frames = View.Composite?.Frames;
        if (frames == null || frames.Count == 0)
        {
            canvas.DrawText("No composite capture yet. Start capture or run demo.", plot.MidX - 180, plot.MidY, dim);
            return;
        }
        if (!TryWindow(frames.Count, View.WindowStart, View.WindowCount, out int start, out int count))
        {
            canvas.DrawText("No composite capture yet. Start capture or run demo.", plot.MidX - 180, plot.MidY, dim);
            return;
        }
        double t0 = frames[start].TimeMs - frames[start].ToothTimeMs;
        double t1 = frames[start + count - 1].TimeMs;
        double span = Math.Max(0.001, t1 - t0);
        DrawTrace(canvas, plot, frames, start, count, t0, span, 0, "PRIMARY / CRANK", th.Accent, f => f.PriLevel, th);
        DrawTrace(canvas, plot, frames, start, count, t0, span, 1, "SECONDARY / CAM", th.Ok, f => f.SecLevel, th);
        DrawTrace(canvas, plot, frames, start, count, t0, span, 2, "SYNC / ERROR", th.Danger, f => f.Sync, th);
        canvas.DrawText($"Time {t0:0.0}–{t1:0.0} ms   events {start + 1}–{start + count} of {frames.Count}", plot.Left + 12, plot.Bottom - 8, dim);
    }

    static void DrawTrace(SKCanvas canvas, SKRect plot, IReadOnlyList<CompositeLogFrame> frames, int start, int count,
        double t0, double span, int lane, string label, SKColor color, Func<CompositeLogFrame, double> level, ClusterTheme th)
    {
        float laneH = (plot.Height - 36) / 3f;
        float top = plot.Top + 10 + lane * laneH;
        float hi = top + 10, lo = top + laneH - 18;
        using var text = Paint(th.TextDim, 12, true);
        canvas.DrawText(label, plot.Left + 10, top + 12, text);
        using var stroke = new SKPaint { Color = color, IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 2 };
        using var path = new SKPath();
        float X(double t) => plot.Left + 12 + (float)((t - t0) / span) * (plot.Width - 24);
        float Y(double v) => v >= 0.5 ? hi : lo;
        var first = frames[start];
        double held = start > 0 ? level(frames[start - 1]) : level(first);
        path.MoveTo(X(first.TimeMs - first.ToothTimeMs), Y(held));
        for (int i = 0; i < count; i++)
        {
            var f = frames[start + i];
            float x = X(f.TimeMs);
            path.LineTo(x, Y(held));
            held = level(f);
            path.LineTo(x, Y(held));
        }
        canvas.DrawPath(path, stroke);
    }

    /// <summary>
    /// Window into a capture. Never uses <see cref="Math.Clamp(int,int,int)"/> with min &gt; max,
    /// which throws when a pan from a longer tooth log is applied to a shorter composite log
    /// or when a capture has fewer than 8 frames.
    /// </summary>
    public static bool TryWindow(int frameCount, int windowStart, int windowCount, out int start, out int count)
    {
        start = 0; count = 0;
        if (frameCount <= 0) return false;
        start = Math.Clamp(windowStart, 0, frameCount - 1);
        int available = frameCount - start;
        if (available <= 0) return false;
        int wanted = windowCount < 1 ? 1 : windowCount;
        count = Math.Min(wanted, available);
        return count > 0;
    }

    static SKPaint Paint(SKColor c, float size, bool bold) => new()
    {
        Color = c, TextSize = size, IsAntialias = true,
        Typeface = SKTypeface.FromFamilyName("Inter", bold ? SKFontStyle.Bold : SKFontStyle.Normal) ?? SKTypeface.Default
    };
}
