using System.Diagnostics;
using System.Globalization;
using System.Text;
using WMT.Core.Ini;

namespace WMT.Core.Logging;

/// <summary>
/// Writes a CSV log of the firmware's own [Datalog] channel list. Rows are formatted straight into the writer
/// (no per-row string allocation), and the file is flushed on a short timer rather than every row, which keeps
/// flash writes and GC pressure low on older phones while bounding a crash to ~1 s of lost samples.
/// Channels that cannot be decoded are logged as empty cells, never as 0.
/// </summary>
public enum LogFormat { Csv, Msl }

public sealed class CsvLogger : IDisposable
{
    sealed record Col(DatalogEntry E, string Format, bool IsTime);
    readonly StreamWriter _w;
    readonly Col[] _cols;
    readonly char _sep;
    readonly long _startTicks = Stopwatch.GetTimestamp();
    long _lastFlush = Stopwatch.GetTimestamp();
    readonly long _flushTicks;
    public string Path { get; }
    public int Rows { get; private set; }
    public IReadOnlyList<string> ChannelNames { get; }

    public CsvLogger(string path, EcuDefinition def, IReadOnlyDictionary<string, double>? tuneConstants = null,
        IReadOnlyCollection<string>? onlyChannels = null, TimeSpan? flushInterval = null, LogFormat format = LogFormat.Csv, string? signature = null)
    {
        Path = path; _sep = format == LogFormat.Msl ? '\t' : ',';
        _flushTicks = (long)((flushInterval ?? TimeSpan.FromSeconds(1)).TotalSeconds * Stopwatch.Frequency);
        var cols = new List<Col>();
        foreach (var e in def.Datalog)
        {
            bool time = e.Channel == "time";
            if (!time && !def.Channels.ContainsKey(e.Channel)) continue;
            if (onlyChannels != null && !time && !onlyChannels.Contains(e.Channel)) continue;
            if (e.Condition != null && !ConditionHolds(e.Condition, tuneConstants)) continue;
            cols.Add(new Col(e, ToNetFormat(e.Format), time));
        }
        _cols = cols.ToArray();
        ChannelNames = _cols.Select(c => c.E.Channel).ToArray();

        _w = new StreamWriter(new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read, 16 * 1024), new UTF8Encoding(false), 16 * 1024);
        _w.NewLine = "\n";
        if (format == LogFormat.Msl)
        {   // TunerStudio/MegaLogViewer-style: preamble, tab-separated labels, tab-separated units. Layout is from memory of TS logs, not byte-verified.
            _w.WriteLine(signature ?? def.Signature);
            _w.WriteLine("Capture Date: " + DateTime.Now.ToString("ddd MMM dd HH:mm:ss yyyy", CultureInfo.InvariantCulture));
        }
        _w.WriteLine(string.Join(_sep, _cols.Select(c => format == LogFormat.Msl ? c.E.Label : Csv(c.E.Label))));
        _w.WriteLine(string.Join(_sep, _cols.Select(c => format == LogFormat.Msl ? (c.IsTime ? "s" : def.Channels[c.E.Channel].Units) : Csv(c.IsTime ? "s" : def.Channels[c.E.Channel].Units))));
        _w.Flush();
    }

    /// <summary>Datalog conditions like "egonum > 0" use tune constants. If they can't be resolved, keep the column.</summary>
    static bool ConditionHolds(string cond, IReadOnlyDictionary<string, double>? k)
    {
        try
        {
            return Expression.Parse(cond).Evaluate(n => k != null && k.TryGetValue(n, out var v) ? v : throw new UnresolvedSymbolException(n)) != 0;
        }
        catch (Exception e) when (e is UnresolvedSymbolException or NotSupportedException or FormatException) { return true; }
    }

    public void Write(ChannelFrame f)
    {
        Span<char> buf = stackalloc char[40];
        double t = (Stopwatch.GetTimestamp() - _startTicks) / (double)Stopwatch.Frequency;
        for (int i = 0; i < _cols.Length; i++)
        {
            if (i > 0) _w.Write(_sep);
            var c = _cols[i];
            double? v = c.IsTime ? t : f.TryGet(c.E.Channel);
            if (v is { } d && double.IsFinite(d) && d.TryFormat(buf, out int n, c.Format, CultureInfo.InvariantCulture))
                _w.Write(buf[..n]);
        }
        _w.Write('\n');
        Rows++;
        long now = Stopwatch.GetTimestamp();
        if (now - _lastFlush >= _flushTicks) { _w.Flush(); _lastFlush = now; }
    }

    /// <summary>Force buffered rows to disk (also happens on Dispose and about once a second while logging).</summary>
    public void Flush() { _w.Flush(); _lastFlush = Stopwatch.GetTimestamp(); }

    // "%.2f" -> "F2", "%d" -> "F0"
    static string ToNetFormat(string f)
        => f.StartsWith("%.") && f.EndsWith('f') && int.TryParse(f.AsSpan(2, f.Length - 3), out var p) ? "F" + p : "F0";

    static string Csv(string s) => s.Contains(',') || s.Contains('"') ? $"\"{s.Replace("\"", "\"\"")}\"" : s;

    public void Dispose() => _w.Dispose();
}
