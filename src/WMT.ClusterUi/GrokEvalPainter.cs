using SkiaSharp;
using WMT.Core.Tuning;

namespace WMT.ClusterUi;

public sealed class GrokEvalView
{
    public TuneTable? Table { get; set; }
    public VeTuneResult? Analysis { get; set; }
    public GrokTuneEvaluation? Evaluation { get; set; }
    public bool Busy { get; set; }
    public string? BusyText { get; set; }
    public HashSet<(int R, int C)> Accepted { get; } = [];
}

/// <summary>Workshop review pane: Grok summary, warnings, and Before → Auto-Tune → Grok cell diffs.</summary>
public sealed class GrokEvalPainter
{
    public GrokEvalView View { get; } = new();
    public ClusterTheme Theme { get; set; } = ClusterTheme.Night;
    public TablePainter Table { get; } = new();

    public void Draw(SKCanvas canvas, int width, int height)
    {
        var th = Theme;
        canvas.Clear(th.Bg0);
        float side = Math.Min(420, width * 0.38f);
        canvas.Save();
        try
        {
            canvas.ClipRect(new SKRect(0, 0, width - side, height));
            Table.Theme = th;
            Table.View.Table = View.Table;
            Table.View.Evidence = View.Analysis?.Cells;
            Table.View.Accepted.Clear();
            foreach (var a in View.Accepted) Table.View.Accepted.Add(a);
            Table.Draw(canvas, Math.Max(1, (int)(width - side)), height);
        }
        finally { canvas.Restore(); }

        using var card = new SKPaint { Color = th.Bg1, IsAntialias = true };
        canvas.DrawRoundRect(width - side + 8, 8, side - 16, height - 16, 12, 12, card);
        using var title = Paint(th.Text, 18, true);
        using var body = Paint(th.Text, 13, false);
        using var dim = Paint(th.TextDim, 12, false);
        using var warn = Paint(th.Warn, 12, true);
        float x = width - side + 20, y = 32;
        canvas.DrawText("Grok AI VE evaluation", x, y, title); y += 22;
        if (View.Busy)
        {
            using var busy = Paint(th.Warn, 13, true);
            canvas.DrawText("GROK · WORKING", x, y, busy); y += 18;
            y = Wrap(canvas, string.IsNullOrWhiteSpace(View.BusyText) ? "Evaluating with Grok…" : View.BusyText, x, y, side - 40, dim);
            return;
        }
        var ev = View.Evaluation;
        if (ev == null)
        {
            canvas.DrawText("Run Analyse, then Evaluate with Grok.", x, y, dim);
            return;
        }
        if (!ev.Ok && string.IsNullOrWhiteSpace(ev.Status) && string.IsNullOrWhiteSpace(ev.Summary))
        {
            using var bad = Paint(th.Danger, 12, true);
            canvas.DrawText("GROK UNAVAILABLE", x, y, bad); y += 18;
            canvas.DrawText("Grok returned no details. Check Setup → Test Grok settings.", x, y, dim);
            return;
        }
        using var status = Paint(ev.Ok ? th.Ok : th.Danger, 12, true);
        canvas.DrawText(ev.UsedMock ? "DEMO · MOCK GROK" : (ev.Ok ? "GROK REVIEW" : "GROK UNAVAILABLE"), x, y, status); y += 18;
        y = Wrap(canvas, ev.Status, x, y, side - 40, dim) + 8;
        if (!ev.Ok) return;
        y = Wrap(canvas, ev.Summary, x, y, side - 40, body) + 10;
        canvas.DrawText("Warnings", x, y, warn); y += 16;
        foreach (var w in ev.Warnings.Take(5))
            y = Wrap(canvas, "• " + w, x, y, side - 40, dim) + 2;
        y += 8;
        canvas.DrawText("Before → Auto-Tune → Grok", x, y, title); y += 18;
        foreach (var a in ev.Adjustments.Take(10))
        {
            var line = $"r{a.Row}c{a.Col}  {a.Current:0.0} → {a.AutoTune:0.0} → {a.FinalValue:0.0}  {a.Action.ToString().ToUpperInvariant()}";
            canvas.DrawText(line, x, y, body); y += 15;
            y = Wrap(canvas, a.Reason, x, y, side - 40, dim) + 6;
            if (y > height - 28) break;
        }
    }

    static float Wrap(SKCanvas canvas, string text, float x, float y, float width, SKPaint paint)
    {
        if (string.IsNullOrWhiteSpace(text)) return y;
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var line = "";
        foreach (var w in words)
        {
            var next = line.Length == 0 ? w : line + " " + w;
            if (paint.MeasureText(next) > width && line.Length > 0)
            {
                canvas.DrawText(line, x, y, paint); y += paint.TextSize + 3; line = w;
            }
            else line = next;
        }
        if (line.Length > 0) { canvas.DrawText(line, x, y, paint); y += paint.TextSize + 3; }
        return y;
    }

    static SKPaint Paint(SKColor c, float size, bool bold) => new()
    {
        Color = c, TextSize = size, IsAntialias = true,
        Typeface = SKTypeface.FromFamilyName("Inter", bold ? SKFontStyle.Bold : SKFontStyle.Normal) ?? SKTypeface.Default
    };
}
