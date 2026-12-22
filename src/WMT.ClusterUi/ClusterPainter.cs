using SkiaSharp;
using WMT.Core.Ui;

namespace WMT.ClusterUi;

/// <summary>60 fps Skia cluster for Drive and Pit. One canvas, cached paints, no per-frame allocations in the hot path beyond text.</summary>
public sealed class ClusterPainter
{
    public ClusterState? State { get; set; }
    public ClusterTheme Theme { get; set; } = ClusterTheme.Night;
    public ClusterMode Mode { get; set; } = ClusterMode.Drive;
    public string? VehicleName { get; set; }
    public bool ShowLambda { get; set; }
    public TablePainter? PitTable { get; set; }

    readonly SKPaint _fill = new() { IsAntialias = true, Style = SKPaintStyle.Fill };
    readonly SKPaint _stroke = new() { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.5f };
    readonly SKPaint _text = new() { IsAntialias = true, Typeface = SKTypeface.FromFamilyName("Inter") ?? SKTypeface.Default };
    readonly Dictionary<string, SKTypeface> _faces = new();

    public void Draw(SKCanvas canvas, int width, int height)
    {
        var th = Theme;
        canvas.Clear(th.Bg0);
        var plan = ClusterLayoutPlan.Compute(width, height, Mode);
        var st = State;
        DrawShift(canvas, plan.ShiftBar, st);
        DrawAlerts(canvas, plan.Alerts, st);
        if (st == null) return;
        DrawRpm(canvas, plan.Rpm, st, plan.Compact);
        DrawAfr(canvas, plan.Afr, st, plan.Compact);
        for (int i = 0; i < plan.Slots.Count && i < st.Slots.Count; i++) DrawSlot(canvas, plan.Slots[i], st.Slots[i], plan.Compact);
        DrawTrace(canvas, plan.Trace, st, plan.Compact);
        if (plan.Table is { } tb)
        {
            if (PitTable?.View.Table != null)
            {
                canvas.Save();
                try
                {
                    canvas.ClipRect(new SKRect(tb.X, tb.Y, tb.Right, tb.Bottom));
                    canvas.Translate(tb.X, tb.Y);
                    PitTable.Theme = Theme;
                    PitTable.Draw(canvas, Math.Max(1, (int)tb.W), Math.Max(1, (int)tb.H));
                }
                finally { canvas.Restore(); }
            }
            else DrawTablePlaceholder(canvas, tb, st);
        }
        DrawLink(canvas, plan, st);
    }

    void DrawShift(SKCanvas c, Box r, ClusterState? st)
    {
        var th = Theme;
        int n = st?.Shift.Segments ?? 16;
        float gap = 3, w = (r.W - gap * (n - 1)) / n;
        int lit = st?.Shift.Lit ?? 0;
        for (int i = 0; i < n; i++)
        {
            var col = i >= n - 3 ? th.Danger : i >= n - 7 ? th.Warn : th.Ok;
            _fill.Color = i < lit ? col : th.Bg2;
            c.DrawRoundRect(r.X + i * (w + gap), r.Y, w, r.H, 4, 4, _fill);
        }
        if (st?.Shift.Word is { } word)
            Text(c, word, r.Cx, r.Y + r.H * 0.72f, 13, th.For(st.Shift.Severity), true, SKTextAlign.Center);
    }

    void DrawAlerts(SKCanvas c, Box r, ClusterState? st)
    {
        var th = Theme;
        _fill.Color = th.Bg1; c.DrawRoundRect(r.X, r.Y, r.W, r.H, 8, 8, _fill);
        if (st == null || st.Alerts.Count == 0)
        {
            Text(c, VehicleName ?? "WINDWARD", r.X + 10, r.Y + r.H * 0.7f, 13, th.TextDim, false, SKTextAlign.Left);
            return;
        }
        float x = r.X + 8;
        foreach (var a in st.Alerts.Take(8))
        {
            var col = a.Word.StartsWith("DEMO") ? th.Demo : th.For(a.Severity);
            float tw = Measure(a.Word, 12, true) + 16;
            _fill.Color = col.WithAlpha(40); c.DrawRoundRect(x, r.Y + 4, tw, r.H - 8, 8, 8, _fill);
            Text(c, a.Word, x + 8, r.Y + r.H * 0.70f, 12, col, true, SKTextAlign.Left);
            x += tw + 6;
            if (x > r.Right - 40) break;
        }
    }

    void DrawRpm(SKCanvas c, Box r, ClusterState st, bool compact)
    {
        var th = Theme; Card(c, r, st.Dash.Rpm.Severity);
        Text(c, "ENGINE SPEED", r.X + 14, r.Y + 22, 12, th.TextDim, true, SKTextAlign.Left);
        float cx = r.Cx, cy = r.Y + r.H * 0.58f, rad = Math.Min(r.W, r.H) * 0.36f;
        _stroke.StrokeWidth = rad * 0.12f; _stroke.Color = th.Stroke; _stroke.StrokeCap = SKStrokeCap.Round;
        DrawArc(c, cx, cy, rad, 0, 1);
        float redN = (float)(st.Dash.Options.Redline / st.Dash.Options.RpmMax);
        _stroke.Color = th.Danger.WithAlpha(120); DrawArc(c, cx, cy, rad, redN, 1);
        float vn = (float)st.Dash.Rpm.Norm;
        if (st.Dash.Rpm.HasData && vn > 0)
        {
            _stroke.Color = vn >= redN ? th.Danger : vn >= (float)(st.Shift.StartRpm / st.Dash.Options.RpmMax) ? th.Warn : th.Accent;
            DrawArc(c, cx, cy, rad, 0, vn);
        }
        var vcol = !st.Dash.Rpm.HasData ? th.TextFaint : st.Dash.Rpm.Severity == Severity.Normal ? th.Text : th.For(st.Dash.Rpm.Severity);
        Text(c, st.Dash.Rpm.Value, cx, cy + rad * 0.12f, compact ? 42 : 64, vcol, true, SKTextAlign.Center);
        Text(c, "RPM", cx, cy + rad * 0.42f, 14, th.TextDim, false, SKTextAlign.Center);
        if (st.Dash.Rpm.Badge is { } b) Text(c, b, cx, r.Bottom - 14, 13, th.For(st.Dash.Rpm.Severity), true, SKTextAlign.Center);
    }

    void DrawAfr(SKCanvas c, Box r, ClusterState st, bool compact)
    {
        var th = Theme; var t = st.Dash.Afr; Card(c, r, t.Severity);
        Text(c, ShowLambda ? "LAMBDA" : "AIR / FUEL", r.X + 12, r.Y + 20, 12, th.TextDim, true, SKTextAlign.Left);
        if (t.Badge != null) Text(c, t.Badge, r.Right - 12, r.Y + 20, 12, t.Severity == Severity.Normal ? th.TextDim : th.For(t.Severity), true, SKTextAlign.Right);
        string value = t.Value;
        if (ShowLambda && t.HasData && double.TryParse(t.Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var afr))
            value = (afr / 14.7).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
        var vcol = !t.HasData ? th.TextFaint : t.Severity == Severity.Normal ? th.Text : th.For(t.Severity);
        Text(c, value, r.X + 12, r.Y + r.H * 0.62f, compact ? 28 : 40, vcol, true, SKTextAlign.Left);
        Text(c, ShowLambda ? "λ" : "AFR", r.X + 12 + Measure(value, compact ? 28 : 40, true) + 8, r.Y + r.H * 0.62f, 13, th.TextDim, false, SKTextAlign.Left);
        if (t.Caption != null) Text(c, t.Caption, r.Right - 12, r.Y + r.H * 0.58f, 12, th.TextDim, false, SKTextAlign.Right);
        float bx = r.X + 12, bw = r.W - 24, by = r.Bottom - 16, bh = 8;
        _fill.Color = th.Stroke; c.DrawRoundRect(bx, by, bw, bh, 4, 4, _fill);
        float mid = bx + bw / 2; _fill.Color = th.TextDim; c.DrawRect(mid - 1, by - 3, 2, bh + 6, _fill);
        if (t.Deviation is { } dev)
        {
            float f = (float)Math.Clamp(dev / 3.0, -1, 1);
            _fill.Color = t.Severity == Severity.Normal ? th.Accent : th.For(t.Severity);
            if (f >= 0) c.DrawRoundRect(mid, by, bw / 2 * f, bh, 4, 4, _fill);
            else c.DrawRoundRect(mid + bw / 2 * f, by, -bw / 2 * f, bh, 4, 4, _fill);
        }
    }

    void DrawSlot(SKCanvas c, Box r, GaugeTile t, bool compact)
    {
        var th = Theme; Card(c, r, t.Severity);
        Text(c, t.Label, r.X + 10, r.Y + 18, 11, th.TextDim, true, SKTextAlign.Left);
        if (t.Badge != null)
            Text(c, t.Badge, r.Right - 10, r.Y + 18, 11, t.Badge == "NO DATA" ? th.TextFaint : th.For(t.Severity == Severity.Normal ? Severity.Warn : t.Severity), true, SKTextAlign.Right);
        var vcol = !t.HasData ? th.TextFaint : t.Severity == Severity.Normal ? th.Text : th.For(t.Severity);
        Text(c, t.Value, r.X + 10, r.Y + r.H * 0.68f, compact ? 22 : 28, vcol, true, SKTextAlign.Left);
        if (t.HasData) Text(c, t.Unit, r.X + 14 + Measure(t.Value, compact ? 22 : 28, true), r.Y + r.H * 0.68f, 12, th.TextDim, false, SKTextAlign.Left);
        float bx = r.X + 10, bw = r.W - 20, by = r.Bottom - 12;
        _fill.Color = th.Stroke; c.DrawRoundRect(bx, by, bw, 5, 2, 2, _fill);
        if (t.HasData) { _fill.Color = t.Severity == Severity.Normal ? th.Accent : th.For(t.Severity); c.DrawRoundRect(bx, by, Math.Max(5, bw * (float)t.Norm), 5, 2, 2, _fill); }
    }

    void DrawTrace(SKCanvas c, Box r, ClusterState st, bool compact)
    {
        var th = Theme; Card(c, r, Severity.Normal);
        Text(c, "RPM + AFR ERROR  ·  30 s", r.X + 12, r.Y + 18, 11, th.TextDim, true, SKTextAlign.Left);
        var area = new Box(r.X + 12, r.Y + 24, r.W - 24, r.H - 32);
        var pts = st.Trace;
        if (pts.Count < 2) { Text(c, "Waiting for samples", area.Cx, area.Cy, 12, th.TextFaint, false, SKTextAlign.Center); return; }
        using var rpm = new SKPath(); using var afr = new SKPath();
        double t0 = pts[0].Time, span = Math.Max(0.001, pts[^1].Time - t0);
        for (int i = 0; i < pts.Count; i++)
        {
            float x = area.X + (float)((pts[i].Time - t0) / span) * area.W;
            float yR = area.Bottom - pts[i].RpmNorm * area.H;
            float yA = area.Bottom - pts[i].AfrErrorNorm * area.H;
            if (i == 0) { rpm.MoveTo(x, yR); afr.MoveTo(x, yA); } else { rpm.LineTo(x, yR); afr.LineTo(x, yA); }
        }
        _stroke.StrokeWidth = 2; _stroke.Color = th.Accent; c.DrawPath(rpm, _stroke);
        _stroke.Color = th.Warn; c.DrawPath(afr, _stroke);
        Text(c, "RPM", r.Right - 70, r.Y + 18, 11, th.Accent, true, SKTextAlign.Left);
        Text(c, "AFR Δ", r.Right - 36, r.Y + 18, 11, th.Warn, true, SKTextAlign.Left);
        _ = compact;
    }

    void DrawTablePlaceholder(SKCanvas c, Box r, ClusterState st)
    {
        var th = Theme; Card(c, r, Severity.Normal);
        Text(c, "LIVE VE CURSOR", r.X + 12, r.Y + 20, 12, th.TextDim, true, SKTextAlign.Left);
        string live = st.LiveRpm is { } rpm && st.LiveLoad is { } ld ? $"{rpm:0} rpm  ·  load {ld:0}" : "NO DATA";
        Text(c, live, r.Cx, r.Cy, 18, th.Text, true, SKTextAlign.Center);
    }

    void DrawLink(SKCanvas c, ClusterLayoutPlan plan, ClusterState st)
    {
        var th = Theme;
        var col = st.Dash.Link.Kind switch
        {
            LinkKind.Live => th.Ok, LinkKind.Demo => th.Demo, LinkKind.Reconnecting or LinkKind.Connecting => th.Warn, _ => th.TextDim
        };
        Text(c, st.Dash.Link.Text, plan.Bounds.W - 14, plan.ShiftBar.Y - 0, 1, col, true, SKTextAlign.Right);
        // link text lives in the alert row when there is room; Drive still shows DEMO/LIVE in alerts.
        _ = col;
    }

    void Card(SKCanvas c, Box r, Severity sev)
    {
        var th = Theme;
        _fill.Color = th.Bg1; c.DrawRoundRect(r.X, r.Y, r.W, r.H, 14, 14, _fill);
        _stroke.StrokeWidth = sev == Severity.Normal ? 1 : 1.8f;
        _stroke.Color = sev == Severity.Normal ? th.Stroke : th.For(sev);
        c.DrawRoundRect(r.X, r.Y, r.W, r.H, 14, 14, _stroke);
    }

    void DrawArc(SKCanvas c, float cx, float cy, float rad, float from, float to)
    {
        var rect = new SKRect(cx - rad, cy - rad, cx + rad, cy + rad);
        float start = 135 + 270 * from, sweep = 270 * (to - from);
        using var path = new SKPath();
        path.AddArc(rect, start, sweep);
        c.DrawPath(path, _stroke);
    }

    void Text(SKCanvas c, string s, float x, float y, float size, SKColor col, bool bold, SKTextAlign align)
    {
        _text.TextSize = size; _text.Color = col; _text.TextAlign = align;
        _text.Typeface = Face(bold);
        c.DrawText(s, x, y, _text);
    }

    float Measure(string s, float size, bool bold)
    {
        _text.TextSize = size; _text.Typeface = Face(bold);
        return _text.MeasureText(s);
    }

    SKTypeface Face(bool bold)
    {
        string key = bold ? "b" : "r";
        if (_faces.TryGetValue(key, out var f)) return f;
        return _faces[key] = SKTypeface.FromFamilyName("Inter", bold ? SKFontStyle.Bold : SKFontStyle.Normal) ?? SKTypeface.Default;
    }
}
