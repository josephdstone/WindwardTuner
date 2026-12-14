using System.Globalization;
using WMT.Core.Ini;

namespace WMT.Core.Tuning;

/// <summary>A 2D curve from the INI's [CurveEditor]: one X array and one or more Y arrays of the same length, plus labels and axis ranges.</summary>
public sealed record CurveDefinition(string Id, string Title, string XLabel, IReadOnlyList<string> YLabels, string XBins, string? XChannel,
    IReadOnlyList<string> YBins, IReadOnlyList<string> YChannels, double XMin, double XMax, double YMin, double YMax);

public static class CurveDefinitions
{
    public static IReadOnlyDictionary<string, CurveDefinition> Load(string iniPath, bool celsius, OxygenMode o2)
        => Parse(File.ReadAllLines(iniPath, System.Text.Encoding.Latin1), celsius, o2);

    public static IReadOnlyDictionary<string, CurveDefinition> Parse(IEnumerable<string> lines, bool celsius, OxygenMode o2)
    {
        var res = new Dictionary<string, CurveDefinition>(StringComparer.Ordinal);
        string section = ""; string? id = null, title = null, xb = null, xc = null; List<string> labels = [], yb = [], yc = []; double[] xa = [double.NaN, double.NaN], ya = [double.NaN, double.NaN];
        void Flush()
        {
            if (id != null && xb != null && yb.Count > 0)
                res[id] = new(id, title ?? id, labels.Count > 0 ? labels[0] : "X", labels.Skip(1).ToList(), xb, xc, yb, yc, xa[0], xa[1], ya[0], ya[1]);
            id = title = xb = xc = null; labels = []; yb = []; yc = []; xa = [double.NaN, double.NaN]; ya = [double.NaN, double.NaN];
        }
        foreach (var raw in IniPreprocessor.Process(lines, EcuDefinition.SymbolsFor(celsius, o2)))
        {
            var line = Strip(raw).Trim(); if (line.Length == 0) continue;
            if (line[0] == '[') { Flush(); section = line; continue; }
            if (!section.StartsWith("[CurveEditor]", StringComparison.OrdinalIgnoreCase)) continue;
            int eq = line.IndexOf('='); if (eq < 0) continue;
            var key = line[..eq].Trim(); var f = TableDefinitions.Split(line[(eq + 1)..].Trim());
            switch (key)
            {
                case "curve": Flush(); id = f[0]; title = f.Count > 1 ? f[1].Trim('"').Replace("&", "") : f[0]; break;
                case "columnLabel": labels = f.Select(s => s.Trim('"')).ToList(); break;
                case "xAxis": xa = Range(f); break;
                case "yAxis": ya = Range(f); break;
                case "xBins": xb = f[0]; xc = f.Count > 1 ? f[1] : null; break;
                case "yBins": yb.Add(f[0]); yc.Add(f.Count > 1 ? f[1] : ""); break;
            }
        }
        Flush(); return res;
    }

    // Axis limits can be expressions ({rpmhigh}); those become NaN and the chart autoscales to its data.
    static double[] Range(List<string> f) => [Num(f, 0), Num(f, 1)];
    static double Num(List<string> f, int i) => f.Count > i && double.TryParse(f[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : double.NaN;
    static string Strip(string s) { bool q = false; for (int i = 0; i < s.Length; i++) { if (s[i] == '"') q = !q; else if (s[i] == ';' && !q) return s[..i]; } return s; }
}
