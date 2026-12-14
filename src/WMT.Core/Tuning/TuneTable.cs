namespace WMT.Core.Tuning;

public readonly record struct CellRange(int Row0, int Col0, int Row1, int Col1)
{
    public CellRange Normalised() => new(Math.Min(Row0, Row1), Math.Min(Col0, Col1), Math.Max(Row0, Row1), Math.Max(Col0, Col1));
    public static CellRange One(int r, int c) => new(r, c, r, c);
}

/// <summary>Where a live (x, y) operating point falls on a table: the lower-left cell, fractions to the next, and the nearest cell.</summary>
public readonly record struct CursorPos(int Row, int Col, double FracY, double FracX, int NearestRow, int NearestCol);

/// <summary>An editable 3D table in user units. Rows follow the Y bins (load), columns follow the X bins (RPM).</summary>
public sealed class TuneTable
{
    public required TableDefinition Def { get; init; }
    public required double[] XBins { get; init; }
    public required double[] YBins { get; init; }
    public required double[] Z { get; init; }          // row-major, rows = YBins.Length
    public int Rows => YBins.Length;
    public int Cols => XBins.Length;
    public string Units { get; init; } = "";
    public int Digits { get; init; } = 1;
    public double? Min { get; init; }
    public double? Max { get; init; }
    public double this[int r, int c] { get => Z[r * Cols + c]; set => Z[r * Cols + c] = value; }

    public static TuneTable From(TableDefinition def, TuneFile tune, IReadOnlyDictionary<string, ArrayInfo> arrays)
    {
        if (!tune.Has(def.ZBins) || !tune.Has(def.XBins) || !tune.Has(def.YBins)) throw new InvalidDataException($"Tune has no data for table '{def.Title}'.");
        var (rows, cols, dg, units) = tune.Shape(def.ZBins);
        var x = tune.Get(def.XBins); var y = tune.Get(def.YBins);
        if (x.Length != cols || y.Length != rows) throw new InvalidDataException($"Table '{def.Title}' bins ({x.Length}×{y.Length}) do not match its cells ({cols}×{rows}).");
        arrays.TryGetValue(def.ZBins, out var info);
        return new() { Def = def, XBins = x, YBins = y, Z = tune.Get(def.ZBins), Units = units, Digits = dg, Min = info?.Min, Max = info?.Max };
    }

    public TuneTable Clone() => new() { Def = Def, XBins = XBins, YBins = YBins, Z = (double[])Z.Clone(), Units = Units, Digits = Digits, Min = Min, Max = Max };

    /// <summary>Locate an operating point. Values off the ends clamp to the edge.</summary>
    public CursorPos Locate(double x, double y)
    {
        var (c, fx) = Find(XBins, x); var (r, fy) = Find(YBins, y);
        return new(r, c, fy, fx, fy >= 0.5 && r + 1 < Rows ? r + 1 : r, fx >= 0.5 && c + 1 < Cols ? c + 1 : c);
    }

    static (int, double) Find(double[] bins, double v)
    {
        if (bins.Length < 2 || v <= bins[0]) return (0, 0);
        if (v >= bins[^1]) return (bins.Length - 2, 1);
        int i = Array.BinarySearch(bins, v); if (i < 0) i = ~i - 1;
        i = Math.Clamp(i, 0, bins.Length - 2);
        double span = bins[i + 1] - bins[i];
        return (i, span <= 0 ? 0 : (v - bins[i]) / span);
    }
}
