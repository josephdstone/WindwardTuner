namespace WMT.Core.Tuning;

/// <summary>Edit operations with undo/redo on one table. Values are clamped to the INI's limits and rounded to its display precision.</summary>
public sealed class TableEditor
{
    readonly TuneTable _orig;
    readonly Stack<double[]> _undo = new(), _redo = new();
    public TuneTable Table { get; }
    public TableEditor(TuneTable t) { _orig = t; Table = t.Clone(); }

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public bool Dirty => !Table.Z.AsSpan().SequenceEqual(_orig.Z);

    double Fix(double v)
    {
        if (Table.Min is { } lo) v = Math.Max(v, lo);
        if (Table.Max is { } hi) v = Math.Min(v, hi);
        return Math.Round(v, Table.Digits, MidpointRounding.AwayFromZero);
    }

    void Edit(CellRange r, Func<int, int, double, double> f)
    {
        r = r.Normalised();
        if (r.Row0 < 0 || r.Col0 < 0 || r.Row1 >= Table.Rows || r.Col1 >= Table.Cols) throw new ArgumentOutOfRangeException(nameof(r));
        var before = (double[])Table.Z.Clone();
        var after = (double[])before.Clone();
        for (int row = r.Row0; row <= r.Row1; row++)
            for (int col = r.Col0; col <= r.Col1; col++) after[row * Table.Cols + col] = Fix(f(row, col, before[row * Table.Cols + col]));
        if (after.AsSpan().SequenceEqual(before)) return;
        _undo.Push(before); _redo.Clear();
        Array.Copy(after, Table.Z, after.Length);
    }

    public void Set(CellRange r, double value) => Edit(r, (_, _, _) => value);
    public void Add(CellRange r, double delta) => Edit(r, (_, _, v) => v + delta);
    public void ScalePercent(CellRange r, double percent) => Edit(r, (_, _, v) => v * (1 + percent / 100));

    /// <summary>Average each selected cell with its in-table neighbours (3×3 box), reading from the pre-edit values.</summary>
    /// <summary>Bilinear interpolate the interior of a range from its four corner cells.</summary>
    public void Interpolate(CellRange r)
    {
        r = r.Normalised();
        if (r.Row1 - r.Row0 < 1 || r.Col1 - r.Col0 < 1) return;
        double v00 = Table[r.Row0, r.Col0], v01 = Table[r.Row0, r.Col1], v10 = Table[r.Row1, r.Col0], v11 = Table[r.Row1, r.Col1];
        Edit(r, (row, col, _) =>
        {
            double fy = (row - r.Row0) / (double)(r.Row1 - r.Row0);
            double fx = (col - r.Col0) / (double)(r.Col1 - r.Col0);
            double top = v00 + (v01 - v00) * fx, bot = v10 + (v11 - v10) * fx;
            return top + (bot - top) * fy;
        });
    }

    public void Smooth(CellRange r)
    {
        var src = (double[])Table.Z.Clone(); int R = Table.Rows, C = Table.Cols;
        Edit(r, (row, col, _) =>
        {
            double s = 0; int n = 0;
            for (int dr = -1; dr <= 1; dr++) for (int dc = -1; dc <= 1; dc++)
            { int rr = row + dr, cc = col + dc; if (rr >= 0 && rr < R && cc >= 0 && cc < C) { s += src[rr * C + cc]; n++; } }
            return s / n;
        });
    }

    public void Undo() { if (_undo.Count == 0) return; _redo.Push((double[])Table.Z.Clone()); Array.Copy(_undo.Pop(), Table.Z, Table.Z.Length); }
    public void Redo() { if (_redo.Count == 0) return; _undo.Push((double[])Table.Z.Clone()); Array.Copy(_redo.Pop(), Table.Z, Table.Z.Length); }

    public IReadOnlyList<CellChange> Diff()
    {
        var l = new List<CellChange>();
        for (int r = 0; r < Table.Rows; r++) for (int c = 0; c < Table.Cols; c++)
            if (Table[r, c] != _orig[r, c]) l.Add(new(r, c, _orig[r, c], Table[r, c]));
        return l;
    }

    /// <summary>Copy the edited cells into the in-memory tune. Still nothing is written anywhere until <see cref="TuneFile.SaveAs"/>.</summary>
    public void CommitTo(TuneFile tune) => tune.Set(Table.Def.ZBins, Table.Z);
}

public readonly record struct CellChange(int Row, int Col, double Before, double After);
