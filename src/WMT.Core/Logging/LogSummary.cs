using System.Globalization;

namespace WMT.Core.Logging;

public sealed record ColumnStats(string Name, string Units, double Min, double Max, double Mean, int Blank);

/// <summary>Quick quality report on a finished log: how many samples, how fast, which channels were never decoded.</summary>
public sealed record LogSummary(int Rows, double DurationSeconds, double SamplesPerSecond, IReadOnlyList<ColumnStats> Columns)
{
    public static LogSummary FromCsv(string path)
    {
        using var rd = new StreamReader(path);
        var h1 = rd.ReadLine(); var h2 = rd.ReadLine();
        if (h1 == null || h2 == null) throw new FormatException("Not a WMT log.");
        var names = h1.Split(','); var units = h2.Split(',');
        var min = Enumerable.Repeat(double.PositiveInfinity, names.Length).ToArray();
        var max = Enumerable.Repeat(double.NegativeInfinity, names.Length).ToArray();
        var sum = new double[names.Length]; var cnt = new int[names.Length]; var blank = new int[names.Length];
        int rows = 0; double lastT = 0;
        string? line;
        while ((line = rd.ReadLine()) != null)
        {
            if (line.Length == 0) continue;
            var c = line.Split(','); rows++;
            for (int i = 0; i < names.Length && i < c.Length; i++)
            {
                if (!double.TryParse(c[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) { blank[i]++; continue; }
                min[i] = Math.Min(min[i], v); max[i] = Math.Max(max[i], v); sum[i] += v; cnt[i]++;
                if (i == 0) lastT = v;
            }
        }
        var cols = names.Select((n, i) => new ColumnStats(n, i < units.Length ? units[i] : "",
            cnt[i] == 0 ? double.NaN : min[i], cnt[i] == 0 ? double.NaN : max[i], cnt[i] == 0 ? double.NaN : sum[i] / cnt[i], blank[i])).ToList();
        return new LogSummary(rows, lastT, lastT > 0 ? rows / lastT : 0, cols);
    }
}
