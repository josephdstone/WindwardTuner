using System.Globalization;
using WMT.Core.Ini;

namespace WMT.Core.Tuning;

/// <summary>A datalog loaded into column arrays (NaN = blank). Reads both WMT CSV and TunerStudio-style tab-separated .msl.</summary>
public sealed class LogData
{
    public required string[] Labels { get; init; }
    public required string[] Units { get; init; }
    public required double[][] Columns { get; init; }
    public int Rows => Columns.Length == 0 ? 0 : Columns[0].Length;

    public static LogData Load(string path)
    {
        char sep = ','; int header = -1; var lines = new List<string>();
        foreach (var l in File.ReadLines(path)) lines.Add(l);
        for (int i = 0; i < Math.Min(lines.Count, 8); i++)
        {
            var first = lines[i].Split('\t', ',')[0].Trim().Trim('"');
            if (first.Equals("Time", StringComparison.OrdinalIgnoreCase)) { header = i; sep = lines[i].Contains('\t') ? '\t' : ','; break; }
        }
        if (header < 0) throw new InvalidDataException("Not a recognised log: no 'Time' header row.");
        var labels = SplitRow(lines[header], sep);
        var units = header + 1 < lines.Count ? SplitRow(lines[header + 1], sep) : new string[labels.Length];
        int firstData = header + 2;
        int n = Math.Max(0, lines.Count - firstData);
        var cols = new double[labels.Length][]; for (int c = 0; c < cols.Length; c++) cols[c] = new double[n];
        int rows = 0;
        for (int i = firstData; i < lines.Count; i++)
        {
            if (string.IsNullOrWhiteSpace(lines[i])) continue;
            var cells = SplitRow(lines[i], sep);
            for (int c = 0; c < cols.Length; c++)
                cols[c][rows] = c < cells.Length && double.TryParse(cells[c], NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : double.NaN;
            rows++;
        }
        if (rows != n) for (int c = 0; c < cols.Length; c++) Array.Resize(ref cols[c], rows);
        return new() { Labels = labels, Units = units, Columns = cols };
    }

    static string[] SplitRow(string line, char sep)
    {
        if (sep == '\t') return line.Split('\t').Select(s => s.Trim()).ToArray();
        var r = new List<string>(); var sb = new System.Text.StringBuilder(); bool q = false;
        foreach (char ch in line)
        {
            if (ch == '"') q = !q; else if (ch == ',' && !q) { r.Add(sb.ToString().Trim()); sb.Clear(); } else sb.Append(ch);
        }
        r.Add(sb.ToString().Trim()); return r.ToArray();
    }

    /// <summary>Find the column carrying a firmware channel, via the INI's datalog labels (a channel can have several labels by mode).</summary>
    public double[]? ByChannel(EcuDefinition def, string channel)
    {
        foreach (var e in def.Datalog.Where(e => e.Channel == channel))
        {
            int i = Array.FindIndex(Labels, l => l.Equals(e.Label, StringComparison.OrdinalIgnoreCase));
            if (i >= 0) return Columns[i];
        }
        int byName = Array.FindIndex(Labels, l => l.Equals(channel, StringComparison.OrdinalIgnoreCase));
        return byName >= 0 ? Columns[byName] : null;
    }

    /// <summary>Throttle position from <c>tps</c>, falling back to <c>throttle</c> when the log only has one of the two.</summary>
    public double[]? Throttle(EcuDefinition def) => ByChannel(def, "tps") ?? ByChannel(def, "throttle");
}
