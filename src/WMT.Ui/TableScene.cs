using System.Globalization;
using Microsoft.Maui.Graphics;
using WMT.Core.Tuning;

namespace WMT.Ui;

/// <summary>
/// Heat-map view of one tune table: every cell prints its number (colour is a hint, never the only carrier),
/// axes show the bins, a ring marks the live operating point and a dashed outline marks the selection.
/// Suggested changes from the analyser are drawn as a small signed delta under the value.
/// </summary>
public sealed class TableScene : IDrawable
{
    public TuneTable? Table { get; set; }
    public Theme Theme { get; set; } = Theme.Dark;
    public CellRange? Selection { get; set; }
    public (double X, double Y)? Live { get; set; }
    public IReadOnlyList<CellSuggestion>? Suggestions { get; set; }
    public IReadOnlyCollection<(int Row, int Col)>? Changed { get; set; }

    RectF _grid; float _cw, _ch;
    public int Rows => Table?.Rows ?? 0;
    public int Cols => Table?.Cols ?? 0;

    /// <summary>Hit test in the same coordinates passed to Draw. Returns false outside the grid.</summary>
    public bool TryCellAt(PointF p, out int row, out int col)
    {
        row = col = 0;
        if (Table == null || _cw <= 0 || !_grid.Contains(p)) return false;
        col = Math.Clamp((int)((p.X - _grid.X) / _cw), 0, Cols - 1);
        row = Math.Clamp(Rows - 1 - (int)((p.Y - _grid.Y) / _ch), 0, Rows - 1);   // lowest load at the bottom, like TunerStudio
        return true;
    }

    public void Draw(ICanvas c, RectF dirty)
    {
        var th = Theme;
        c.FillColor = th.Bg0; c.FillRectangle(dirty);
        if (Table == null) return;
        var t = Table; int R = t.Rows, C = t.Cols;
        float W = dirty.Width, H = dirty.Height, s = Math.Clamp(Math.Min(W / 390f, H / 600f), 0.7f, 1.8f);
        float titleH = 34 * s, axisL = 46 * s, axisB = 26 * s, pad = 12 * s;
        _grid = new RectF(dirty.X + pad + axisL, dirty.Y + pad + titleH, W - 2 * pad - axisL, H - 2 * pad - titleH - axisB);
        _cw = _grid.Width / C; _ch = _grid.Height / R;

        Label(c, t.Def.Title, dirty.X + pad, dirty.Y + pad, W - 2 * pad, titleH, 17 * s, th.Text, Theme.Bold, HorizontalAlignment.Left);

        double lo = double.MaxValue, hi = double.MinValue;
        foreach (var v in t.Z) { lo = Math.Min(lo, v); hi = Math.Max(hi, v); }
        double span = Math.Max(1e-9, hi - lo);
        var sugg = Suggestions?.ToDictionary(x => (x.Row, x.Col));
        float fs = Math.Clamp(Math.Min(_cw / 3.6f, _ch / 1.9f), 8f, 15f);

        for (int r = 0; r < R; r++)
            for (int col = 0; col < C; col++)
            {
                float x = _grid.X + col * _cw, y = _grid.Y + (R - 1 - r) * _ch;
                var cell = new RectF(x + 1, y + 1, _cw - 2, _ch - 2);
                var fill = Heat(th, (t[r, col] - lo) / span);
                c.FillColor = fill; c.FillRoundedRectangle(cell, 3 * s);
                var ink = Ink(fill);
                Label(c, t[r, col].ToString("F" + t.Digits, CultureInfo.InvariantCulture), x, y, _cw, sugg != null && sugg.ContainsKey((r, col)) ? _ch * 0.68f : _ch, fs, ink, Theme.Medium, HorizontalAlignment.Center);
                if (sugg != null && sugg.TryGetValue((r, col), out var sg) && sg.Proposed != sg.Current)
                {
                    double d = sg.Proposed - sg.Current;
                    Label(c, (d > 0 ? "+" : "−") + Math.Abs(d).ToString("F" + t.Digits, CultureInfo.InvariantCulture), x, y + _ch * 0.52f, _cw, _ch * 0.42f, fs * 0.78f, ink, Theme.Bold, HorizontalAlignment.Center);
                }
                if (Changed != null && Changed.Contains((r, col))) { c.StrokeColor = th.Warn; c.StrokeSize = 2 * s; c.DrawRoundedRectangle(cell, 3 * s); }
            }

        // axes
        int stepX = Math.Max(1, (int)Math.Ceiling(34 * s / _cw)), stepY = Math.Max(1, (int)Math.Ceiling(18 * s / _ch));
        for (int col = 0; col < C; col += stepX)
            Label(c, t.XBins[col].ToString("F0", CultureInfo.InvariantCulture), _grid.X + col * _cw - 8 * s, _grid.Bottom + 2 * s, _cw + 16 * s, axisB - 2 * s, 9.5f * s, th.TextDim, Theme.Regular, HorizontalAlignment.Center);
        for (int r = 0; r < R; r += stepY)
            Label(c, t.YBins[r].ToString("F0", CultureInfo.InvariantCulture), dirty.X + pad, _grid.Y + (R - 1 - r) * _ch, axisL - 6 * s, _ch, 9.5f * s, th.TextDim, Theme.Regular, HorizontalAlignment.Right);

        if (Selection is { } sel)
        {
            var n = sel.Normalised();
            var sr = new RectF(_grid.X + n.Col0 * _cw, _grid.Y + (R - 1 - n.Row1) * _ch, (n.Col1 - n.Col0 + 1) * _cw, (n.Row1 - n.Row0 + 1) * _ch);
            c.StrokeColor = th.Text; c.StrokeSize = 2.5f * s; c.DrawRoundedRectangle(sr, 4 * s);
        }
        if (Live is { } lv)
        {
            var p = t.Locate(lv.X, lv.Y);
            float px = _grid.X + (p.Col + (float)p.FracX + 0.5f) * _cw, py = _grid.Y + (R - 1 - (p.Row + (float)p.FracY) + 0.5f) * _ch;
            c.StrokeColor = th.Bg0; c.StrokeSize = 5 * s; c.DrawCircle(px, py, 8 * s);
            c.StrokeColor = th.Accent; c.StrokeSize = 2.5f * s; c.DrawCircle(px, py, 8 * s);
        }
    }

    static void Label(ICanvas c, string text, float x, float y, float w, float h, float size, Color col, Font font, HorizontalAlignment ha)
    {
        // DrawString drops text taller than its box and wraps when narrower than the text: give it room both ways.
        float bh = Math.Max(h, size * 1.5f), by = y - (bh - h) / 2, bw = Math.Max(w, text.Length * size * 0.9f), bx = ha switch { HorizontalAlignment.Center => x - (bw - w) / 2, HorizontalAlignment.Right => x + w - bw, _ => x };
        c.FontColor = col; c.Font = font; c.FontSize = size;
        c.DrawString(text, bx, by, bw, bh, ha, VerticalAlignment.Center, TextFlow.OverflowBounds);
    }

    static Color Heat(Theme th, double u)
    {
        u = Math.Clamp(u, 0, 1);
        // deep blue -> accent -> green -> amber, kept dark enough at the low end that light ink stays readable
        Color[] stops = [Color.FromRgb(28, 54, 112), th.AccentDeep, th.Ok, th.Warn];
        double x = u * (stops.Length - 1); int i = Math.Min((int)x, stops.Length - 2); float f = (float)(x - i);
        return Color.FromRgb(stops[i].Red + (stops[i + 1].Red - stops[i].Red) * f, stops[i].Green + (stops[i + 1].Green - stops[i].Green) * f, stops[i].Blue + (stops[i + 1].Blue - stops[i].Blue) * f);
    }

    /// <summary>Pick whichever of near-black / near-white has the higher WCAG contrast against the cell colour.</summary>
    static Color Ink(Color bg)
    {
        var dark = Color.FromRgb(10, 14, 22); var light = Color.FromRgb(246, 249, 253);
        return Contrast(bg, dark) >= Contrast(bg, light) ? dark : light;
    }
    static double Lin(float v) => v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
    static double Rel(Color c) => 0.2126 * Lin(c.Red) + 0.7152 * Lin(c.Green) + 0.0722 * Lin(c.Blue);
    internal static double Contrast(Color a, Color b) { double x = Rel(a), y = Rel(b); return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05); }
    static double Luma(Color c) => 0.2126 * c.Red + 0.7152 * c.Green + 0.0722 * c.Blue;
}
