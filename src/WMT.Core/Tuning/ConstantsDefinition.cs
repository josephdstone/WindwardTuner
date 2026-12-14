using System.Globalization;
using System.Text.RegularExpressions;
using WMT.Core.Ini;

namespace WMT.Core.Tuning;

public enum ConstKind { Scalar, Bits, Array }

/// <summary>One tunable value's location and decoding rule, from the INI's [Constants]. Page is 1-based as in the INI.</summary>
public sealed record ConstantDef(string Name, ConstKind Kind, int Page, string Type, int Offset, double Scale, double Translate,
    int BitLo, int BitHi, string[] Options, int Rows, int Cols, string Units, int Digits, double Min = double.NaN, double Max = double.NaN)
{
    public int Width => Type switch { "U08" or "S08" => 1, "U16" or "S16" => 2, "U32" or "S32" or "F32" => 4, _ => throw new NotSupportedException(Type) };
    public int ByteLength => Kind == ConstKind.Array ? Width * Rows * Cols : Width;
}

public sealed record PageInfo(int Number, int Size, string Identifier, string ReadCommand, string? CrcCommand);

/// <summary>The configuration-memory map: which bytes of which ECU page hold which setting. Read-only description; parsing writes nothing.</summary>
public sealed class ConstantsDefinition
{
    public bool BigEndian { get; init; } = true;
    public required IReadOnlyList<PageInfo> Pages { get; init; }
    public required IReadOnlyList<ConstantDef> Constants { get; init; }
    /// <summary>Constants whose scale/translate/options couldn't be resolved from the INI alone (not decoded; reported, never guessed).</summary>
    public required IReadOnlyList<string> Unresolved { get; init; }

    public static ConstantsDefinition Load(string path, bool celsius, OxygenMode o2) => Parse(File.ReadAllLines(path, System.Text.Encoding.Latin1), celsius, o2);   // INIs and .msq files are ISO-8859-1 (°C/°F)

    public static ConstantsDefinition Parse(IReadOnlyList<string> raw, bool celsius, OxygenMode o2)
    {
        var macros = new Dictionary<string, string>();
        foreach (var l in raw) { var m = Regex.Match(l, @"^\s*#define\s+(\w+)\s*=\s*(.*)$"); if (m.Success) macros[m.Groups[1].Value] = m.Groups[2].Value; }

        bool big = true; int nPages = 0; var sizes = new List<int>(); var ids = new List<string>(); var reads = new List<string>(); var crcs = new List<string>();
        var consts = new List<ConstantDef>(); var unresolved = new List<string>();
        string section = ""; int page = 0;
        foreach (var line0 in IniPreprocessor.Process(raw, EcuDefinition.SymbolsFor(celsius, o2)))
        {
            var line = StripComment(line0).Trim();
            if (line.Length == 0) continue;
            if (line[0] == '[') { section = line; continue; }
            if (!section.StartsWith("[Constants]", StringComparison.OrdinalIgnoreCase)) continue;
            int eq = line.IndexOf('='); if (eq < 0) continue;
            string key = line[..eq].Trim(), val = line[(eq + 1)..].Trim();
            switch (key)
            {
                case "endianness": big = !val.StartsWith("little", StringComparison.OrdinalIgnoreCase); continue;
                case "nPages": nPages = int.Parse(val, CultureInfo.InvariantCulture); continue;
                case "pageSize": sizes = TableDefinitions.Split(val).Select(x => int.Parse(x, CultureInfo.InvariantCulture)).ToList(); continue;
                case "pageIdentifier": ids = TableDefinitions.Split(val).Select(x => x.Trim('"')).ToList(); continue;
                case "pageReadCommand": reads = TableDefinitions.Split(val).Select(x => x.Trim('"')).ToList(); continue;
                case "crc32CheckCommand": crcs = TableDefinitions.Split(val).Select(x => x.Trim('"')).ToList(); continue;
                case "page": page = int.Parse(val.Split(' ', ';')[0], CultureInfo.InvariantCulture); continue;
            }
            var f = TableDefinitions.Split(val);
            if (f.Count < 3 || page == 0) continue;
            try
            {
                var c = f[0] switch { "scalar" => Scalar(key, page, f), "bits" => Bits(key, page, f, macros), "array" => Array(key, page, f), _ => null };
                if (c != null) consts.Add(c);
            }
            catch (Exception e) when (e is FormatException or NotSupportedException or UnresolvedSymbolException or ArgumentException) { unresolved.Add(key); }
        }
        var pages = new List<PageInfo>();
        for (int i = 0; i < nPages && i < sizes.Count && i < ids.Count; i++)
            pages.Add(new(i + 1, sizes[i], ids[i], i < reads.Count ? reads[i] : reads.FirstOrDefault() ?? "", i < crcs.Count && crcs[i].Length > 0 ? crcs[i] : null));
        return new() { BigEndian = big, Pages = pages, Constants = consts, Unresolved = unresolved };
    }

    static double TryNum(string t) => double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : double.NaN;   // limits can be "INVALID" or expressions: then no limit is enforced

    static ConstantDef Scalar(string n, int page, List<string> f)
    {   // scalar, U08, offset, "units", scale, translate, lo, hi, digits
        if (f.Count < 9) throw new FormatException(n);
        return new(n, ConstKind.Scalar, page, f[1], Int(f[2]), Num(f[4]), Num(f[5]), 0, 0, [], 1, 1, Units(f[3]), (int)Num(f[8]), TryNum(f[6]), TryNum(f[7]));
    }

    static ConstantDef Array(string n, int page, List<string> f)
    {   // array, U16, offset, [CxR], "units", scale, translate, lo, hi, digits
        if (f.Count < 10) throw new FormatException(n);
        var m = Regex.Match(f[3], @"^\[\s*(\d+)\s*(?:x\s*(\d+))?\s*\]$"); if (!m.Success) throw new FormatException(n);
        int cols = int.Parse(m.Groups[1].Value), rows = m.Groups[2].Success ? int.Parse(m.Groups[2].Value) : 1;     // INI order is [cols x rows]
        if (m.Groups[2].Success == false) { rows = cols; cols = 1; }                                                // 1-D arrays are a single column of N rows
        return new(n, ConstKind.Array, page, f[1], Int(f[2]), Num(f[5]), Num(f[6]), 0, 0, [], rows, cols, Units(f[4]), (int)Num(f[9]), TryNum(f[7]), TryNum(f[8]));
    }

    static ConstantDef Bits(string n, int page, List<string> f, Dictionary<string, string> macros)
    {   // bits, U08, offset, [lo:hi], options...
        var m = Regex.Match(f[3], @"^\[\s*(\d+)\s*:\s*(\d+)\s*\]$"); if (!m.Success) throw new FormatException(n);
        var opts = new List<string>();
        void Add(IEnumerable<string> toks, int depth)
        {
            foreach (var t in toks)
            {
                if (t.Length == 0) continue;
                if (t[0] == '$') { if (depth > 6 || !macros.TryGetValue(t[1..], out var body)) throw new FormatException("macro " + t); Add(TableDefinitions.Split(body), depth + 1); }
                else if (t[0] == '"') opts.Add(t.Trim('"'));
                else { var ix = Regex.Match(t, "^(\\d+)\\s*=\\s*\"(.*)\"$"); if (!ix.Success) throw new FormatException(t); int i = int.Parse(ix.Groups[1].Value); while (opts.Count <= i) opts.Add("INVALID"); opts[i] = ix.Groups[2].Value; }
            }
        }
        Add(f.Skip(4), 0);
        return new(n, ConstKind.Bits, page, f[1], Int(f[2]), 1, 0, int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), opts.ToArray(), 1, 1, "", 0);
    }

    static int Int(string s) => int.Parse(s, CultureInfo.InvariantCulture);
    static string Units(string s) => s.StartsWith('"') ? s.Trim('"') : "";
    /// <summary>Numeric, or an expression we can evaluate without other constants; otherwise the constant is reported unresolved.</summary>
    static double Num(string s)
    {
        if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) return d;
        if (s.StartsWith('{')) return Expression.Parse(s.Trim('{', '}', ' ')).Evaluate(n => throw new UnresolvedSymbolException(n));
        throw new FormatException(s);
    }

    static string StripComment(string s) { bool q = false; for (int i = 0; i < s.Length; i++) { if (s[i] == '"') q = !q; else if (s[i] == ';' && !q) return s[..i]; } return s; }
}

/// <summary>
/// Temperature constants are stored in °C or °F according to a setting INSIDE the tune (tempUnits), and the INI's scale rules differ
/// per unit. So decode once to learn the unit, then re-read the INI for that unit if needed.
/// </summary>
public static class TuneDecoder
{
    public static List<TuneValue> DecodeAuto(string iniPath, OxygenMode o2, IReadOnlyList<byte[]> pages, out ConstantsDefinition used, out List<string> skipped)
    {
        var c = ConstantsDefinition.Load(iniPath, true, o2);
        var vals = TuneCodec.Decode(c, pages, out skipped);
        var tu = vals.FirstOrDefault(v => v.Name == "tempUnits");
        if (tu != null && tu.Text.TrimEnd().EndsWith("F", StringComparison.Ordinal))
        {
            c = ConstantsDefinition.Load(iniPath, false, o2);
            vals = TuneCodec.Decode(c, pages, out skipped);
        }
        used = c; return vals;
    }
}
