using System.Globalization;
using WMT.Core.Ini;

namespace WMT.Core.Tuning;

/// <summary>A 3D table as declared in the INI's [TableEditor]: which constants hold its bins and cells, and which live channels drive its cursor.</summary>
public sealed record TableDefinition(string Id, string Title, string XBins, string XChannel, string YBins, string YChannel, string ZBins,
    string? UpLabel, string? DownLabel);

/// <summary>Limits and display digits for an array constant, from its [Constants] line.</summary>
public sealed record ArrayInfo(string Name, string Units, double? Min, double? Max, int Digits);

/// <summary>Reads table and array declarations from the INI. Tables are discovered from the file, not hard-coded, so other MS3 INIs work too.</summary>
public static class TableDefinitions
{
    public static (IReadOnlyList<TableDefinition> Tables, IReadOnlyDictionary<string, ArrayInfo> Arrays) Load(string iniPath, bool celsius, OxygenMode o2)
        => Parse(File.ReadLines(iniPath), celsius, o2);

    public static (IReadOnlyList<TableDefinition> Tables, IReadOnlyDictionary<string, ArrayInfo> Arrays) Parse(IEnumerable<string> lines, bool celsius, OxygenMode o2)
    {
        var tables = new List<TableDefinition>(); var arrays = new Dictionary<string, ArrayInfo>(StringComparer.Ordinal);
        string section = "";
        string? id = null, title = null, x = null, xc = "", y = null, yc = "", z = null, up = null, down = null;
        void Flush()
        {
            if (id != null && x != null && y != null && z != null) tables.Add(new(id, title ?? id, x, xc ?? "", y, yc ?? "", z, up, down));
            id = title = x = y = z = up = down = null; xc = yc = "";
        }
        foreach (var raw in IniPreprocessor.Process(lines, EcuDefinition.SymbolsFor(celsius, o2)))
        {
            var line = StripComment(raw).Trim();
            if (line.Length == 0) continue;
            if (line[0] == '[') { Flush(); section = line; continue; }
            int eq = line.IndexOf('=');
            if (eq < 0) continue;
            var key = line[..eq].Trim(); var val = line[(eq + 1)..].Trim();
            if (section.StartsWith("[Constants]", StringComparison.OrdinalIgnoreCase)) { ParseArray(key, val, arrays); continue; }
            if (!section.StartsWith("[TableEditor]", StringComparison.OrdinalIgnoreCase)) continue;
            var f = Split(val);
            switch (key)
            {
                case "table": Flush(); if (f.Count >= 3) { id = f[0]; title = f[2].Trim('"'); } break;
                case "xBins": if (f.Count >= 1) { x = f[0]; xc = f.Count > 1 ? f[1] : ""; } break;
                case "yBins": if (f.Count >= 1) { y = f[0]; yc = f.Count > 1 ? f[1] : ""; } break;
                case "zBins": if (f.Count >= 1) z = f[0]; break;
                case "upDownLabel": if (f.Count >= 2) { up = f[0].Trim('"'); down = f[1].Trim('"'); } break;
            }
        }
        Flush();
        return (tables, arrays);
    }

    static void ParseArray(string name, string val, Dictionary<string, ArrayInfo> arrays)
    {
        var f = Split(val);
        if (f.Count < 10 || f[0] != "array") return;
        string units = f[4].StartsWith('"') ? f[4].Trim('"') : "";
        arrays[name] = new(name, units, Num(f[7]), Num(f[8]), int.TryParse(f[9], out var d) ? d : 1);
    }

    static double? Num(string s) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null;

    static string StripComment(string s)
    {
        bool q = false;
        for (int i = 0; i < s.Length; i++) { if (s[i] == '"') q = !q; else if (s[i] == ';' && !q) return s[..i]; }
        return s;
    }

    /// <summary>Comma split that respects quotes and {braces} (units can be expressions containing commas).</summary>
    internal static List<string> Split(string s)
    {
        var r = new List<string>(); int depth = 0; bool q = false, any = false; int start = 0;
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c == '"') q = !q;
            else if (!q && c == '{') depth++;
            else if (!q && c == '}') depth--;
            else if (!q && depth == 0 && c == ',') { r.Add(s[start..i].Trim()); start = i + 1; any = true; }
        }
        if (any || s.Length > 0) r.Add(s[start..].Trim());
        return r;
    }
}
