using System.Globalization;
using Microsoft.Maui.Graphics;
using WMT.Core.Tuning;

namespace WMT.Ui;

/// <summary>
/// Line chart of one 2D curve with draggable points. Every point prints its value (colour and position are never the only carrier),
/// the selected point is ringed and read out in the header, and a dashed line marks the live operating value when given.
/// </summary>
public sealed class CurveScene : IDrawable
{
    public CurveEditor? Curve { get; set; }
    public Theme Theme { get; set; } = Theme.Dark;
    public int SelSeries { get; set; }
    public int SelPoint { get; set; } = -1;
    public double? LiveX { get; set; }

    RectF _plot; double _x0, _x1, _y0, _y1;

    float PX(double x) => _plot.X + (float)((x - _x0) / (_x1 - _x0) * _plot.Width);
    float PY(double y) => _plot.Bottom - (float)((y - _y0) / (_y1 - _y0) * _plot.Height);
    public double XAt(float px) => _x0 + (px - _plot.X) / _plot.Width * (_x1 - _x0);
    public double YAt(float py) => _y0 + (_plot.Bottom - py) / _plot.Height * (_y1 - _y0);

    /// <summary>Nearest point to a touch (any series), within reach of a finger. False if nothing is close.</summary>
    public bool TryPointAt(PointF p, out int series, out int point)
    {
        series = point = -1; if (Curve == null || _plot.Width <= 0) return false;
        float best = 44 * 44;
        for (int s = 0; s < Curve.Series; s++)
            for (int i = 0; i < Curve.Points; i++)
            {
                float dx = PX(Curve.X[i]) - p.X, dy = PY(Curve.Y[s][i]) - p.Y, d = dx * dx + dy * dy;
                if (d < best) { best = d; series = s; point = i; }
            }
        return point >= 0;
    }

    public void Draw(ICanvas c, RectF dirty)
    {
        var th = Theme; c.FillColor = th.Bg0; c.FillRectangle(dirty);
        if (Curve == null) return;
        var cv = Curve; var d = cv.Def;
        float W = dirty.Width, H = dirty.Height, s = Math.Clamp(Math.Min(W / 390f, H / 480f), 0.7f, 1.8f);
        float pad = 12 * s, titleH = 52 * s, axisL = 52 * s, axisB = 30 * s;
        _plot = new RectF(dirty.X + pad + axisL, dirty.Y + pad + titleH, W - 2 * pad - axisL - 6 * s, H - 2 * pad - titleH - axisB);

        // Axis ranges: the INI's where numeric, widened to hold the data; autoscaled otherwise.
        Range(cv.X, d.XMin, d.XMax, out _x0, out _x1); double yl = double.MaxValue, yh = double.MinValue;
        foreach (var ys in cv.Y) { yl = Math.Min(yl, ys.Min()); yh = Math.Max(yh, ys.Max()); }
        RangeFrom(yl, yh, d.YMin, d.YMax, out _y0, out _y1);

        Text(c, d.Title, dirty.X + pad, dirty.Y + pad, W - 2 * pad, 24 * s, 17 * s, th.Text, Theme.Bold, HorizontalAlignment.Left);
        string read = SelPoint >= 0 && SelPoint < cv.Points && SelSeries < cv.Series
            ? $"{d.XLabel} {F(cv.X[SelPoint])}  →  {(SelSeries < d.YLabels.Count ? d.YLabels[SelSeries] : "Y")} {F(cv.Y[SelSeries][SelPoint])}" : "Tap or drag a point";
        Text(c, read, dirty.X + pad, dirty.Y + pad + 26 * s, W - 2 * pad, 20 * s, 13 * s, th.TextDim, Theme.Medium, HorizontalAlignment.Left);

        c.StrokeSize = 1; c.StrokeColor = th.Stroke; c.FillColor = th.Bg1; c.FillRoundedRectangle(_plot, 6 * s);
        for (int i = 0; i <= 4; i++)
        {
            float gy = _plot.Y + _plot.Height * i / 4f, gx = _plot.X + _plot.Width * i / 4f;
            c.DrawLine(_plot.X, gy, _plot.Right, gy); c.DrawLine(gx, _plot.Y, gx, _plot.Bottom);
            Text(c, F(_y1 - (_y1 - _y0) * i / 4), dirty.X + pad, gy - 8 * s, axisL - 6 * s, 16 * s, 11 * s, th.TextDim, Theme.Regular, HorizontalAlignment.Right);
            Text(c, F(_x0 + (_x1 - _x0) * i / 4), gx - 30 * s, _plot.Bottom + 6 * s, 60 * s, 16 * s, 11 * s, th.TextDim, Theme.Regular, HorizontalAlignment.Center);
        }
        if (LiveX is { } lx && lx >= _x0 && lx <= _x1) { c.StrokeColor = th.Accent; c.StrokeDashPattern = [4, 4]; c.DrawLine(PX(lx), _plot.Y, PX(lx), _plot.Bottom); c.StrokeDashPattern = null; }

        var cols = new[] { th.Accent, th.Warn, th.Ok };
        bool labels = cv.Points <= 12 && cv.Series == 1;
        for (int sr = 0; sr < cv.Series; sr++)
        {
            var col = cols[sr % cols.Length]; c.StrokeColor = col; c.StrokeSize = 2.5f * s;
            for (int i = 1; i < cv.Points; i++) c.DrawLine(PX(cv.X[i - 1]), PY(cv.Y[sr][i - 1]), PX(cv.X[i]), PY(cv.Y[sr][i]));
            for (int i = 0; i < cv.Points; i++)
            {
                float x = PX(cv.X[i]), y = PY(cv.Y[sr][i]); bool sel = sr == SelSeries && i == SelPoint;
                c.FillColor = sel ? col : th.Bg0; c.StrokeColor = col; c.StrokeSize = 2 * s; float r = (sel ? 7 : 5) * s;
                c.FillCircle(x, y, r); c.DrawCircle(x, y, r);
                if (sel) { c.StrokeColor = th.Text; c.StrokeSize = 1.5f * s; c.DrawCircle(x, y, r + 4 * s); }
                if (labels || sel) Text(c, F(cv.Y[sr][i]), x - 24 * s, y - 24 * s, 48 * s, 16 * s, 11 * s, th.Text, Theme.Medium, HorizontalAlignment.Center);
            }
        }
        if (cv.Series > 1) for (int sr = 0; sr < cv.Series; sr++)
        {
            float kx = _plot.X + 8 * s + sr * 110 * s; c.FillColor = cols[sr % cols.Length]; c.FillRoundedRectangle(kx, _plot.Y + 8 * s, 14 * s, 4 * s, 2 * s);
            Text(c, sr < d.YLabels.Count ? d.YLabels[sr] : $"Y{sr + 1}", kx + 18 * s, _plot.Y + 2 * s, 90 * s, 16 * s, 11 * s, th.TextDim, Theme.Regular, HorizontalAlignment.Left);
        }
    }

    static void Range(double[] v, double lo, double hi, out double a, out double b) => RangeFrom(v.Min(), v.Max(), lo, hi, out a, out b);
    static void RangeFrom(double dl, double dh, double lo, double hi, out double a, out double b)
    {
        a = double.IsNaN(lo) ? dl : Math.Min(lo, dl); b = double.IsNaN(hi) ? dh : Math.Max(hi, dh);
        if (double.IsNaN(lo) || double.IsNaN(hi)) { double pad = Math.Max(1e-6, (b - a) * 0.08); if (double.IsNaN(lo)) a -= pad; if (double.IsNaN(hi)) b += pad; }
        if (b - a < 1e-9) b = a + 1;
    }
    static string F(double v) => Math.Abs(v) >= 100 || v == Math.Round(v) ? v.ToString("0", CultureInfo.InvariantCulture) : v.ToString("0.#", CultureInfo.InvariantCulture);

    static void Text(ICanvas c, string text, float x, float y, float w, float h, float size, Color col, Font font, HorizontalAlignment ha)
    {
        float bh = Math.Max(h, size * 1.5f), by = y - (bh - h) / 2, bw = Math.Max(w, text.Length * size * 0.9f), bx = ha switch { HorizontalAlignment.Center => x - (bw - w) / 2, HorizontalAlignment.Right => x + w - bw, _ => x };
        c.FontColor = col; c.Font = font; c.FontSize = size; c.DrawString(text, bx, by, bw, bh, ha, VerticalAlignment.Center, TextFlow.OverflowBounds);
    }
}
