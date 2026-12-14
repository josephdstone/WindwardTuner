namespace WMT.Core.Tuning;

/// <summary>A curve's data in user units, edited point by point in memory with undo/redo. Writes into a TuneFile working copy only on request.</summary>
public sealed class CurveEditor
{
    public CurveDefinition Def { get; }
    readonly TuneFile _tune; readonly IReadOnlyDictionary<string, ArrayInfo> _arrays;
    readonly double[] _x0; readonly double[][] _y0;
    public double[] X { get; }
    public double[][] Y { get; }
    readonly List<(int Series, int Point, double Before, double After, bool IsX)> _log = [], _redo = [];

    public CurveEditor(CurveDefinition def, TuneFile tune, IReadOnlyDictionary<string, ArrayInfo> arrays)
    {
        Def = def; _tune = tune; _arrays = arrays;
        foreach (var n in def.YBins.Append(def.XBins)) if (!tune.Has(n)) throw new InvalidDataException($"Tune has no data for curve '{def.Title}'.");
        X = tune.Get(def.XBins); Y = def.YBins.Select(tune.Get).ToArray();
        if (Y.Any(y => y.Length != X.Length)) throw new InvalidDataException($"Curve '{def.Title}' has arrays of different lengths.");
        _x0 = (double[])X.Clone(); _y0 = Y.Select(y => (double[])y.Clone()).ToArray();
    }

    public int Points => X.Length;
    public int Series => Y.Length;
    public bool Dirty => !X.SequenceEqual(_x0) || Y.Where((y, i) => !y.SequenceEqual(_y0[i])).Any();
    public bool CanUndo => _log.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public int ChangedPoints => Enumerable.Range(0, Points).Count(p => X[p] != _x0[p] || Enumerable.Range(0, Series).Any(s => Y[s][p] != _y0[s][p]));

    (double? Min, double? Max) Limits(string array) => _arrays.TryGetValue(array, out var i) ? (i.Min, i.Max) : (null, null);
    int Digits(string array) => _arrays.TryGetValue(array, out var i) ? Math.Clamp(i.Digits, 0, 6) : 1;

    /// <summary>Set one Y value, clamped to the INI's limits for that array.</summary>
    public double SetY(int series, int point, double value) => Apply(series, point, value, false, true);
    /// <summary>Set one X value. It must stay between its neighbours so the curve remains in order.</summary>
    public double SetX(int point, double value) => Apply(0, point, value, true, true);

    double Apply(int series, int point, double value, bool isX, bool record)
    {
        if (point < 0 || point >= Points || (!isX && (series < 0 || series >= Series))) throw new ArgumentOutOfRangeException();
        if (double.IsNaN(value) || double.IsInfinity(value)) throw new ArgumentException("Not a number.");
        var arr = isX ? X : Y[series]; var name = isX ? Def.XBins : Def.YBins[series];
        var (lo, hi) = Limits(name);
        if (lo is { } l && value < l) value = l; if (hi is { } h && value > h) value = h;
        if (isX)
        {
            if (point > 0 && value < X[point - 1]) value = X[point - 1];
            if (point < Points - 1 && value > X[point + 1]) value = X[point + 1];
        }
        value = Math.Round(value, Digits(name));
        if (arr[point] == value) return value;
        if (record) { _log.Add((series, point, arr[point], value, isX)); _redo.Clear(); }
        arr[point] = value; return value;
    }

    public void Undo() { if (_log.Count == 0) return; var e = _log[^1]; _log.RemoveAt(_log.Count - 1); (e.IsX ? X : Y[e.Series])[e.Point] = e.Before; _redo.Add(e); }
    public void Redo() { if (_redo.Count == 0) return; var e = _redo[^1]; _redo.RemoveAt(_redo.Count - 1); (e.IsX ? X : Y[e.Series])[e.Point] = e.After; _log.Add(e); }
    public void Reset() { Array.Copy(_x0, X, X.Length); for (int i = 0; i < Y.Length; i++) Array.Copy(_y0[i], Y[i], Y[i].Length); _log.Clear(); _redo.Clear(); }

    /// <summary>Write edited arrays into the working copy (still in memory; saving goes to a new file elsewhere).</summary>
    public void CommitTo(TuneFile tune)
    {
        if (!X.SequenceEqual(_x0)) tune.Set(Def.XBins, X);
        for (int i = 0; i < Y.Length; i++) if (!Y[i].SequenceEqual(_y0[i])) tune.Set(Def.YBins[i], Y[i]);
    }
}
