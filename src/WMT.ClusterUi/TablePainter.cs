using SkiaSharp;
using WMT.Core.Tuning;

namespace WMT.ClusterUi;

public sealed class TableView
{
    public TuneTable? Table { get; set; }
    public CellRange? Selection { get; set; }
    public (double X, double Y)? Live { get; set; }
    public IReadOnlyList<CellEvidence>? Evidence { get; set; }
    public HashSet<(int R, int C)> Accepted { get; } = [];
    public float Zoom { get; set; } = 1;
    public float PanX { get; set; }
    public float PanY { get; set; }
    public bool ShowCoverage { get; set; }
}

public sealed class TablePainter
{
    public TableView View { get; } = new();
    public ClusterTheme Theme { get; set; } = ClusterTheme.Night;
    Box _grid; float _cw, _ch;

    public bool TryCellAt(float x, float y, out int row, out int col)
    {
        row = col = 0;
        var t = View.Table; if (t == null || _cw <= 0 || _ch <= 0 || t.Cols <= 0 || t.Rows <= 0) return false;
        if (x < _grid.X || y < _grid.Y || x > _grid.Right || y > _grid.Bottom) return false;
        col = Math.Clamp((int)((x - _grid.X) / _cw), 0, t.Cols - 1);
        row = Math.Clamp(t.Rows - 1 - (int)((y - _grid.Y) / _ch), 0, t.Rows - 1);
        return true;
    }

    public void Draw(SKCanvas canvas, int width, int height)
    {
        var th = Theme;
        using (var bg = new SKPaint { Color = th.Bg0 }) canvas.DrawRect(0, 0, width, height, bg);
        var t = View.Table;
        if (t == null || t.Cols <= 0 || t.Rows <= 0 || t.Z.Length < t.Cols * t.Rows)
        {
            using var msg = new SKPaint { Color = th.TextDim, TextSize = 18, IsAntialias = true, Typeface = SKTypeface.FromFamilyName("Inter") ?? SKTypeface.Default, TextAlign = SKTextAlign.Center };
            canvas.DrawText("Import an INI and tune in Setup to open the VE workshop.", width / 2f, height / 2f, msg);
            return;
        }
        float pad = 12, axisL = 44, axisB = 24, titleH = 28;
        float zoom = View.Zoom <= 0 ? 1 : View.Zoom;
        _grid = new Box(pad + axisL + View.PanX, pad + titleH + View.PanY, Math.Max(1, (width - 2 * pad - axisL) * zoom), Math.Max(1, (height - 2 * pad - titleH - axisB) * zoom));
        _cw = _grid.W / t.Cols; _ch = _grid.H / t.Rows;
        using var fill = new SKPaint { IsAntialias = true };
        using var stroke = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 2 };
        using var text = new SKPaint { IsAntialias = true, Color = th.Text, TextSize = Math.Clamp(Math.Min(_cw / 3.4f, _ch / 1.8f), 8, 16), Typeface = SKTypeface.FromFamilyName("Inter") ?? SKTypeface.Default, TextAlign = SKTextAlign.Center };
        using var dim = new SKPaint { IsAntialias = true, Color = th.TextDim, TextSize = 11, Typeface = text.Typeface, TextAlign = SKTextAlign.Center };

        canvas.DrawText(t.Def.Title, pad, 22, new SKPaint { Color = th.Text, TextSize = 18, IsAntialias = true, Typeface = text.Typeface });

        double lo = t.Z.Min(), hi = t.Z.Max(), span = Math.Max(1e-9, hi - lo);
        var ev = View.Evidence?.ToDictionary(e => (e.Row, e.Col));
        for (int r = 0; r < t.Rows; r++) for (int c = 0; c < t.Cols; c++)
        {
            float x = _grid.X + c * _cw, y = _grid.Y + (t.Rows - 1 - r) * _ch;
            fill.Color = Heat(th, (t[r, c] - lo) / span);
            if (View.ShowCoverage && ev != null)
            {
                if (!ev.TryGetValue((r, c), out var e)) fill.Color = th.Bg2;
                else fill.Color = e.Confidence == Confidence.High ? th.Ok : e.Confidence == Confidence.Medium ? th.Warn : th.Danger;
            }
            canvas.DrawRoundRect(x + 1, y + 1, _cw - 2, _ch - 2, 3, 3, fill);
            text.Color = Ink(fill.Color);
            canvas.DrawText(t[r, c].ToString("F" + t.Digits), x + _cw / 2, y + _ch * 0.62f, text);
            if (ev != null && ev.TryGetValue((r, c), out var sg) && View.Accepted.Contains((r, c)))
            {
                stroke.Color = th.Accent; canvas.DrawRoundRect(x + 1, y + 1, _cw - 2, _ch - 2, 3, 3, stroke);
            }
        }
        for (int c = 0; c < t.Cols; c += Math.Max(1, (int)Math.Ceiling(36 / Math.Max(1, _cw))))
            canvas.DrawText(t.XBins[c].ToString("0"), _grid.X + (c + 0.5f) * _cw, _grid.Bottom + 16, dim);
        dim.TextAlign = SKTextAlign.Right;
        for (int r = 0; r < t.Rows; r += Math.Max(1, (int)Math.Ceiling(18 / Math.Max(1, _ch))))
            canvas.DrawText(t.YBins[r].ToString("0"), _grid.X - 6, _grid.Y + (t.Rows - 1 - r + 0.55f) * _ch, dim);

        if (View.Selection is { } sel)
        {
            var n = sel.Normalised();
            stroke.Color = th.Text; stroke.StrokeWidth = 2.5f;
            canvas.DrawRoundRect(_grid.X + n.Col0 * _cw, _grid.Y + (t.Rows - 1 - n.Row1) * _ch, (n.Col1 - n.Col0 + 1) * _cw, (n.Row1 - n.Row0 + 1) * _ch, 4, 4, stroke);
        }
        if (View.Live is { } lv)
        {
            var p = t.Locate(lv.X, lv.Y);
            float px = _grid.X + (p.Col + (float)p.FracX + 0.5f) * _cw, py = _grid.Y + (t.Rows - 1 - (p.Row + (float)p.FracY) + 0.5f) * _ch;
            stroke.Color = th.Bg0; stroke.StrokeWidth = 5; canvas.DrawCircle(px, py, 8, stroke);
            stroke.Color = th.Accent; stroke.StrokeWidth = 2.5f; canvas.DrawCircle(px, py, 8, stroke);
        }
    }

    static SKColor Heat(ClusterTheme th, double u)
    {
        u = Math.Clamp(u, 0, 1);
        SKColor[] stops = [new SKColor(28, 54, 112), th.AccentDeep, th.Ok, th.Warn];
        double x = u * 3; int i = Math.Min((int)x, 2); float f = (float)(x - i);
        var a = stops[i]; var b = stops[i + 1];
        return new SKColor((byte)(a.Red + (b.Red - a.Red) * f), (byte)(a.Green + (b.Green - a.Green) * f), (byte)(a.Blue + (b.Blue - a.Blue) * f));
    }

    static SKColor Ink(SKColor bg)
    {
        double L(byte v) { double x = v / 255.0; return x <= 0.03928 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4); }
        double rel = 0.2126 * L(bg.Red) + 0.7152 * L(bg.Green) + 0.0722 * L(bg.Blue);
        return rel > 0.35 ? new SKColor(10, 14, 22) : new SKColor(246, 249, 253);
    }
}
