using Microsoft.Maui.Graphics;
using WMT.Core.Ui;

namespace WMT.Ui;

/// <summary>Where each element goes for a given canvas size (pure geometry, unit-tested).</summary>
public sealed record LayoutPlan(RectF Header, RectF Hero, RectF Afr, IReadOnlyList<RectF> Tiles, bool Landscape, float Scale, RectF? Trace = null)
{
    public IEnumerable<RectF> Cards => new[] { Hero, Afr }.Concat(Tiles).Concat(Trace is { } t ? new[] { t } : []);

    public static LayoutPlan Compute(RectF b)
    {
        bool land = b.Width >= b.Height * 1.1f;
        // Content is capped and centred: a maximised desktop window or a big tablet keeps the same proportions
        // instead of stretching tiles into tall empty slabs.
        float cw = Math.Min(b.Width, land ? 1280f : 760f);
        float ch = Math.Min(b.Height, land ? cw * 0.66f : cw * 2.4f);
        float w = cw, x0 = b.X + (b.Width - cw) / 2, y0 = b.Y + (b.Height - ch) / 2;
        float m = Math.Clamp(Math.Min(cw, ch) * 0.04f, 10, 24), g = m * 0.7f;
        float s = Math.Clamp(Math.Min(cw, ch) / 390f, 0.8f, 2.4f);
        float hh = 38 * s;
        var header = new RectF(x0 + m, y0 + m * 0.6f, w - 2 * m, hh);
        float top = header.Bottom + g, bottom = y0 + ch - m, avail = bottom - top;
        var tiles = new List<RectF>();

        if (!land)
        {
            float heroH = Math.Min(w - 2 * m, avail * 0.46f);
            float afrH = (avail - heroH - 4 * g) * 0.30f;
            float tileH = (avail - heroH - afrH - 4 * g) / 3f;
            var hero = new RectF(x0 + m, top, w - 2 * m, heroH);
            var afr = new RectF(x0 + m, hero.Bottom + g, w - 2 * m, afrH);
            float tw = (w - 2 * m - g) / 2f, y = afr.Bottom + g;
            for (int r = 0; r < 3; r++, y += tileH + g)
                for (int c = 0; c < 2; c++) tiles.Add(new RectF(x0 + m + c * (tw + g), y, tw, tileH));
            return new LayoutPlan(header, hero, afr, tiles, false, s);
        }
        else
        {
            float heroW = (w - 2 * m - g) * 0.42f;
            float heroH = Math.Min(avail, heroW * 1.08f);
            RectF? trace = null;
            if (avail - heroH - g >= 72 * Math.Min(s, 1.6f)) trace = new RectF(x0 + m, top + heroH + g, heroW, avail - heroH - g);
            else heroH = avail;
            var hero = new RectF(x0 + m, top, heroW, heroH);
            float rx = hero.Right + g, rw = x0 + w - m - rx;
            float rowH = (avail - 2 * g) / 3f;
            var afr = new RectF(rx, top, rw, rowH);
            float tw = (rw - 2 * g) / 3f;
            for (int r = 0; r < 2; r++)
                for (int c = 0; c < 3; c++) tiles.Add(new RectF(rx + c * (tw + g), top + (r + 1) * (rowH + g), tw, rowH));
            return new LayoutPlan(header, hero, afr, tiles, true, s, trace);
        }
    }
}

/// <summary>
/// The whole dashboard in one draw call. Used by a single GraphicsView in the app (cheapest on old devices,
/// identical on every platform) and by the preview tool that renders PNGs for design review.
/// </summary>
public sealed class DashboardScene : IDrawable
{
    public DashboardState? State { get; set; }
    public Theme Theme { get; set; } = Theme.Dark;
    /// <summary>Vehicle name shown in the header next to the wordmark.</summary>
    public string? Subtitle { get; set; }

    const float ArcStart = 135f, ArcSweep = 270f;

    public void Draw(ICanvas canvas, RectF dirty)
    {
        var th = Theme;
        canvas.SaveState();
        canvas.FillColor = th.Bg0; canvas.FillRectangle(dirty);
        var st = State;
        if (st == null) { canvas.RestoreState(); return; }
        var plan = LayoutPlan.Compute(dirty);

        // soft brand glow behind the hero gauge
        var glow = new RadialGradientPaint { StartColor = th.Accent.WithAlpha(th.IsDark ? 0.13f : 0.10f), EndColor = th.Accent.WithAlpha(0f), Center = new Point(0.5, 0.5), Radius = 0.5 };
        var gr = Inflate(plan.Hero, plan.Hero.Width * 0.35f);
        canvas.SetFillPaint(glow, gr); canvas.FillRectangle(gr);

        DrawHeader(canvas, plan, st);
        DrawHero(canvas, plan.Hero, st.Rpm, st, plan.Scale);
        DrawTile(canvas, plan.Afr, st.Afr, plan.Scale, wide: true);
        if (plan.Trace is { } tr) DrawTrace(canvas, tr, st, plan.Scale);
        var order = new[] { st.Map, st.Clt, st.Batt, st.Tps, st.Adv, st.Pw };
        for (int i = 0; i < order.Length; i++) DrawTile(canvas, plan.Tiles[i], order[i], plan.Scale, wide: false);
        canvas.RestoreState();
    }

    // ---------- header ----------
    void DrawHeader(ICanvas c, LayoutPlan p, DashboardState st)
    {
        var h = p.Header; float s = p.Scale; var th = Theme;
        c.FillColor = th.Accent; c.FillRoundedRectangle(h.X, h.Y + h.Height / 2 - 9 * s, 5 * s, 18 * s, 2.5f * s);
        Text(c, "WINDWARD", h.X + 14 * s, h.Y, 140 * s, h.Height, 13 * s, Theme.Bold, th.Text, HorizontalAlignment.Left);
        Text(c, string.IsNullOrWhiteSpace(Subtitle) ? "TUNER" : Subtitle!.ToUpperInvariant(), h.X + 14 * s + 86 * s, h.Y, Math.Max(40 * s, h.Width - 86 * s - 190 * s), h.Height, 13 * s, Theme.Regular, th.TextDim, HorizontalAlignment.Left);

        var (col, label) = st.Link.Kind switch
        {
            LinkKind.Live => (th.Ok, st.Link.Text),
            LinkKind.Demo => (th.Demo, st.Link.Text),
            LinkKind.Reconnecting or LinkKind.Connecting => (th.Warn, st.Link.Text),
            _ => (th.TextDim, st.Link.Text)
        };
        float tw = Measure(c, label, Theme.Bold, 11 * s);
        float pw = tw + 34 * s, ph = 26 * s; var pr = new RectF(h.Right - pw, h.Y + (h.Height - ph) / 2, pw, ph);
        c.FillColor = col.WithAlpha(0.16f); c.FillRoundedRectangle(pr, ph / 2);
        c.StrokeColor = col.WithAlpha(0.55f); c.StrokeSize = 1; c.DrawRoundedRectangle(pr, ph / 2);
        c.FillColor = col; c.FillCircle(pr.X + 12 * s, pr.Y + ph / 2, 3.5f * s);
        Text(c, label, pr.X + 21 * s, pr.Y, pr.Width - 21 * s, ph, 11 * s, Theme.Bold, col, HorizontalAlignment.Left);
    }

    // ---------- hero RPM arc ----------
    void DrawHero(ICanvas c, RectF r, GaugeTile t, DashboardState st, float s)
    {
        var th = Theme; var o = st.Options;
        Card(c, r, t.Severity, s);
        float cs = Math.Min(r.Width, r.Height) / 340f;                      // local scale from the card itself
        float cx = r.Center.X, rad = Math.Min(r.Width * 0.42f, r.Height * 0.44f);
        float cy = r.Y + r.Height * 0.545f, sw = rad * 0.115f;
        Text(c, t.Label, r.X + 16 * cs, r.Y + 12 * cs, r.Width * 0.5f, 16 * cs, 11 * cs, Theme.Bold, th.TextDim, HorizontalAlignment.Left);

        // track + redline zone
        c.StrokeLineCap = LineCap.Round; c.StrokeSize = sw; c.StrokeColor = th.Stroke;
        c.DrawPath(Arc(cx, cy, rad, 0, 1, 90));
        float redN = (float)(o.Redline / o.RpmMax);
        c.StrokeColor = th.Danger.WithAlpha(0.42f); c.StrokeLineCap = LineCap.Butt;
        c.DrawPath(Arc(cx, cy, rad, redN, 1, 12));

        // ticks and labels
        c.StrokeLineCap = LineCap.Butt;
        for (double v = 0; v <= o.RpmMax + 1; v += 500)
        {
            bool major = v % 1000 == 0; float n = (float)(v / o.RpmMax);
            var (ux, uy) = Dir(n);
            float r0 = rad - sw * 0.9f, r1 = rad - sw * (major ? 1.7f : 1.35f);
            c.StrokeSize = (major ? 2f : 1f) * cs; c.StrokeColor = (v >= o.Redline ? th.Danger : th.TextFaint).WithAlpha(major ? 0.95f : 0.6f);
            c.DrawLine(cx + ux * r0, cy + uy * r0, cx + ux * r1, cy + uy * r1);
            if (major)
            {
                float lr = rad - sw * 2.7f; float fs = rad * 0.08f;
                Text(c, ((int)(v / 1000)).ToString(), cx + ux * lr - 14 * cs, cy + uy * lr - 9 * cs, 28 * cs, 18 * cs, fs, Theme.Medium, v >= o.Redline ? th.Danger : th.TextDim, HorizontalAlignment.Center);
            }
        }

        // value arc (gradient by position) + glowing tip
        float vn = (float)Math.Clamp(t.Norm, 0, 1);
        if (vn > 0.002f)
        {
            c.StrokeLineCap = LineCap.Round; c.StrokeSize = sw;
            int segs = Math.Max(2, (int)Math.Ceiling(vn * 54));
            for (int i = 0; i < segs; i++)
            {
                float a = vn * i / segs, b = vn * (i + 1) / segs;
                c.StrokeColor = ArcColor((a + b) / 2, redN);
                var seg = new PathF(); var (x0, y0) = Pt(cx, cy, rad, a); var (x1, y1) = Pt(cx, cy, rad, b);
                seg.MoveTo(x0, y0); seg.LineTo(x1, y1); c.DrawPath(seg);
            }
            var (tx, ty) = Pt(cx, cy, rad, vn);
            var tipCol = ArcColor(vn, redN);
            c.FillColor = tipCol.WithAlpha(0.22f); c.FillCircle(tx, ty, sw * 1.5f);
            c.FillColor = th.IsDark ? Colors.White : th.Bg1; c.FillCircle(tx, ty, sw * 0.34f);
        }

        // centre readout
        float big = rad * 0.50f;
        var vcol = !t.HasData ? th.TextFaint : t.Severity == Severity.Normal ? th.Text : th.For(t.Severity);
        Text(c, t.Value, cx - rad, cy - big * 0.72f, rad * 2, big * 1.5f, big, Theme.Bold, vcol, HorizontalAlignment.Center);
        Text(c, "RPM", cx - rad, cy + big * 0.52f, rad * 2, rad * 0.2f, rad * 0.11f, Theme.Medium, th.TextDim, HorizontalAlignment.Center);
        if (t.Badge != null) Pill(c, t.Badge, cx, cy + rad * 0.80f, rad * 0.10f, t.Severity == Severity.Normal ? th.TextDim : th.For(t.Severity));
    }

    static Color Mix(Color a, Color b, float t) => Theme.Lerp(a, b, t);
    Color ArcColor(float p, float redN)
    {
        var th = Theme;
        if (p >= redN - 0.03f) return Mix(th.Warn, th.Danger, (p - (redN - 0.03f)) / 0.05f);
        if (p >= redN - 0.16f) return Mix(th.Accent, th.Warn, (p - (redN - 0.16f)) / 0.13f);
        return Mix(th.AccentDeep, th.Accent, p / Math.Max(0.01f, redN - 0.16f));
    }

    // ---------- tiles ----------
    void DrawTile(ICanvas c, RectF r, GaugeTile t, float scale, bool wide)
    {
        var th = Theme; float s = Math.Clamp(Math.Min(r.Height / (wide ? 104f : 92f), r.Width / (wide ? 300f : 168f)), 0.7f, 2.6f);
        Card(c, r, t.Severity, scale);
        float pad = 14 * s;
        var col = t.Severity == Severity.Normal ? th.Accent : th.For(t.Severity);
        Text(c, t.Label, r.X + pad, r.Y + 10 * s, r.Width * 0.55f, 14 * s, 10.5f * s, Theme.Bold, th.TextDim, HorizontalAlignment.Left);
        var badge = t.Badge;
        if (badge != null)
        {   // never clip a status word to a fragment such as "NO". Prefer the full badge; drop it only if even the full word cannot fit.
            float labelW = Measure(c, t.Label, Theme.Bold, 10.5f * s), room = r.Width - 2 * pad - labelW - 8 * s;
            if (Measure(c, badge, Theme.Bold, 9.5f * s) + 14 * s > room && badge != "NO DATA")
            {
                var first = badge.Split(' ')[0];
                badge = Measure(c, first, Theme.Bold, 9.5f * s) + 14 * s <= room ? first : null;
            }
            else if (badge == "NO DATA" && Measure(c, badge, Theme.Bold, 9.5f * s) + 14 * s > room)
                badge = "NO DATA";
        }
        if (badge != null)
        {
            var bc = t.Severity == Severity.Normal ? (badge is "NO DATA" ? th.TextFaint : th.TextDim) : th.For(t.Severity);
            float bw = Measure(c, badge, Theme.Bold, 9.5f * s) + 14 * s, bh = 17 * s; var br = new RectF(r.Right - pad - bw, r.Y + 8 * s, bw, bh);
            c.FillColor = bc.WithAlpha(0.16f); c.FillRoundedRectangle(br, bh / 2);
            Text(c, badge, br.X, br.Y, br.Width, br.Height, 9.5f * s, Theme.Bold, bc, HorizontalAlignment.Center);
        }

        float barH = 6 * s, barY = r.Bottom - pad * 0.95f - barH - (wide ? 15 * s : 0);
        float vs = (wide ? 40 : 34) * s; float vy = r.Y + (wide ? 22 : 26) * s;
        var vcol = !t.HasData ? th.TextFaint : t.Severity == Severity.Normal ? th.Text : th.For(t.Severity);
        Text(c, t.Value, r.X + pad, vy, r.Width * 0.6f, vs * 1.2f, vs, Theme.Bold, vcol, HorizontalAlignment.Left);

        // unit sits after a fixed reserve (digits -> '0') so it doesn't jitter as the value changes
        string reserve = new string(t.Value.Select(ch => char.IsDigit(ch) ? '0' : ch).ToArray());
        float vw = Measure(c, reserve, Theme.Bold, vs);
        float unitW = Measure(c, t.Unit, Theme.Regular, 12 * s);
        float valueEnd = r.X + pad + vw;
        if (valueEnd + 4 * s + unitW < r.Right - pad)
        { Text(c, t.Unit, valueEnd + 4 * s, vy + vs * 0.48f, unitW, vs * 0.6f, 12 * s, Theme.Regular, th.TextDim, HorizontalAlignment.Left); valueEnd += 4 * s + unitW; }

        // sparkline fills whatever room is left to the right (skipped when too narrow to read)
        float sx = Math.Max(r.X + r.Width * 0.5f, valueEnd + 12 * s);
        float sTop = r.Y + 30 * s, sH = Math.Min(barY - sTop - 8 * s, 46 * s);
        var spark = new RectF(sx, barY - 8 * s - sH, r.Right - pad - sx, sH);
        if (spark.Width > 34 * s) Sparkline(c, spark, t.History, col, s);

        // bar: AFR shows deviation from the ECU's target about a centre mark; the rest show 0..1 fill
        float bx = r.X + pad, bw2 = r.Width - 2 * pad;
        c.FillColor = th.Stroke; c.FillRoundedRectangle(bx, barY, bw2, barH, barH / 2);
        if (t.Key == "afr")
        {
            float mid = bx + bw2 / 2; c.FillColor = th.TextDim; c.FillRectangle(mid - 1 * s, barY - 3 * s, 2 * s, barH + 6 * s);
            if (t.Deviation is { } dev)
            {
                float f = (float)Math.Clamp(dev / 3.0, -1, 1); float half = bw2 / 2;
                c.FillColor = col; if (f >= 0) c.FillRoundedRectangle(mid, barY, half * f, barH, barH / 2); else c.FillRoundedRectangle(mid + half * f, barY, -half * f, barH, barH / 2);
            }
            if (wide)
            {
                Text(c, "RICH", bx, barY + barH + 3 * s, 60 * s, 14 * s, 9 * s, Theme.Medium, th.TextFaint, HorizontalAlignment.Left);
                Text(c, "LEAN", bx + bw2 - 60 * s, barY + barH + 3 * s, 60 * s, 14 * s, 9 * s, Theme.Medium, th.TextFaint, HorizontalAlignment.Right);
                if (t.Caption != null) Text(c, t.Caption, mid - 60 * s, barY + barH + 3 * s, 120 * s, 14 * s, 9.5f * s, Theme.Medium, th.TextDim, HorizontalAlignment.Center);
            }
        }
        else if (t.HasData && t.Norm > 0)
        {
            c.FillColor = col; c.FillRoundedRectangle(bx, barY, Math.Max(barH, bw2 * (float)t.Norm), barH, barH / 2);
        }
    }

    void DrawTrace(ICanvas c, RectF r, DashboardState st, float scale)
    {
        var th = Theme; float s = Math.Clamp(r.Height / 150f, 0.8f, 2.2f);
        Card(c, r, Severity.Normal, scale);
        Text(c, "RPM TRACE", r.X + 16 * s, r.Y + 12 * s, 120 * s, 16 * s, 10.5f * s, Theme.Bold, th.TextDim, HorizontalAlignment.Left);
        Text(c, "last 9 s", r.Right - 16 * s - 80 * s, r.Y + 12 * s, 80 * s, 16 * s, 10 * s, Theme.Regular, th.TextFaint, HorizontalAlignment.Right);
        var h = st.Rpm.History; var area = new RectF(r.X + 16 * s, r.Y + 36 * s, r.Width - 32 * s, r.Height - 52 * s);
        float redY = area.Bottom - area.Height * (float)(st.Options.Redline / st.Options.RpmMax);
        c.StrokeColor = th.Danger.WithAlpha(0.45f); c.StrokeSize = 1; c.StrokeDashPattern = new float[] { 4 * s, 4 * s };
        c.DrawLine(area.X, redY, area.Right, redY); c.StrokeDashPattern = null;
        if (h.Length < 3) return;
        var line = new PathF(); var fill = new PathF();
        for (int i = 0; i < h.Length; i++)
        {
            float x = area.X + area.Width * i / (h.Length - 1), y = area.Bottom - area.Height * Math.Clamp(h[i], 0, 1);
            if (i == 0) { line.MoveTo(x, y); fill.MoveTo(x, area.Bottom); fill.LineTo(x, y); } else { line.LineTo(x, y); fill.LineTo(x, y); }
        }
        fill.LineTo(area.Right, area.Bottom); fill.Close();
        c.SetFillPaint(new LinearGradientPaint { StartColor = th.Accent.WithAlpha(0.34f), EndColor = th.Accent.WithAlpha(0f), StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) }, area);
        c.FillPath(fill);
        c.StrokeLineJoin = LineJoin.Round; c.StrokeLineCap = LineCap.Round; c.StrokeColor = th.Accent; c.StrokeSize = 2.2f * s; c.DrawPath(line);
    }

    void Sparkline(ICanvas c, RectF r, float[] h, Color col, float s)
    {
        if (h.Length < 3 || r.Height < 8 * s) return;
        var p = new PathF();
        for (int i = 0; i < h.Length; i++)
        {
            float x = r.X + r.Width * i / (h.Length - 1), y = r.Bottom - r.Height * Math.Clamp(h[i], 0, 1);
            if (i == 0) p.MoveTo(x, y); else p.LineTo(x, y);
        }
        c.StrokeLineJoin = LineJoin.Round; c.StrokeLineCap = LineCap.Round;
        c.StrokeColor = col.WithAlpha(0.16f); c.StrokeSize = 6 * s; c.DrawPath(p);
        c.StrokeColor = col.WithAlpha(0.9f); c.StrokeSize = 2 * s; c.DrawPath(p);
    }

    // ---------- primitives ----------
    void Card(ICanvas c, RectF r, Severity sev, float s)
    {
        var th = Theme; float rad = 20 * s;
        c.FillColor = th.Bg1; c.FillRoundedRectangle(r, rad);
        var edge = sev == Severity.Normal ? th.Stroke : th.For(sev).WithAlpha(0.7f);
        if (sev != Severity.Normal) { c.FillColor = th.For(sev).WithAlpha(th.IsDark ? 0.07f : 0.06f); c.FillRoundedRectangle(r, rad); }
        c.StrokeColor = edge; c.StrokeSize = sev == Severity.Normal ? 1 : 1.5f; c.DrawRoundedRectangle(r, rad);
        c.StrokeColor = (th.IsDark ? Colors.White : Colors.Black).WithAlpha(th.IsDark ? 0.05f : 0.03f); c.StrokeSize = 1;
        c.DrawLine(r.X + rad, r.Y + 1, r.Right - rad, r.Y + 1);
    }

    void Pill(ICanvas c, string text, float cx, float cy, float fs, Color col)
    {
        float tw = Measure(c, text, Theme.Bold, fs), w = tw + fs * 1.8f, h = fs * 2.0f;
        var r = new RectF(cx - w / 2, cy - h / 2, w, h);
        c.FillColor = col.WithAlpha(0.16f); c.FillRoundedRectangle(r, h / 2);
        c.StrokeColor = col.WithAlpha(0.5f); c.StrokeSize = 1; c.DrawRoundedRectangle(r, h / 2);
        Text(c, text, r.X, r.Y, r.Width, r.Height, fs, Theme.Bold, col, HorizontalAlignment.Center);
    }

    readonly Dictionary<(string, string, int, float), float> _measured = new();

    /// <summary>Text width, cached: measuring costs as much as drawing on some canvases and most strings repeat every frame.</summary>
    float Measure(ICanvas c, string s, Font f, float size)
    {
        var key = (s, f.Name, f.Weight, MathF.Round(size, 1));
        if (_measured.TryGetValue(key, out var w)) return w;
        if (_measured.Count > 600) _measured.Clear();
        return _measured[key] = c.GetStringSize(s, f, size).Width;
    }

    /// <summary>
    /// DrawString drops text taller than its box and wraps text wider than it, so widen/heighten the box around its anchor.
    /// Result: text is never silently lost, whatever the device size or font scale. Measuring is skipped when even a
    /// pessimistic width (0.9 em per character) fits the box.
    /// </summary>
    void Text(ICanvas c, string s, float x, float y, float w, float h, float size, Font font, Color col, HorizontalAlignment ha)
    {
        if (s.Length * size * 0.9f > w - 4)
        {
            float tw = Measure(c, s, font, size) + 4;
            if (tw > w) { x -= ha == HorizontalAlignment.Center ? (tw - w) / 2 : ha == HorizontalAlignment.Right ? tw - w : 0; w = tw; }
        }
        float minH = size * 1.5f; if (minH > h) { y -= (minH - h) / 2; h = minH; }
        c.Font = font; c.FontSize = size; c.FontColor = col;
        c.DrawString(s, x, y, w, h, ha, VerticalAlignment.Center, TextFlow.OverflowBounds);
    }

    static RectF Inflate(RectF r, float d) => new(r.X - d, r.Y - d, r.Width + 2 * d, r.Height + 2 * d);
    static (float, float) Dir(float n) { double a = (ArcStart + ArcSweep * n) * Math.PI / 180; return ((float)Math.Cos(a), (float)Math.Sin(a)); }
    static (float, float) Pt(float cx, float cy, float rad, float n) { var (ux, uy) = Dir(n); return (cx + ux * rad, cy + uy * rad); }
    static PathF Arc(float cx, float cy, float rad, float from, float to, int steps)
    {
        var p = new PathF();
        for (int i = 0; i <= steps; i++) { var (x, y) = Pt(cx, cy, rad, from + (to - from) * i / steps); if (i == 0) p.MoveTo(x, y); else p.LineTo(x, y); }
        return p;
    }
}
