using System.Text;

namespace WMT.Core.Ini;

public enum ChannelKind { Scalar, Bits, Expression }

public sealed record OutputChannel(
    string Name, ChannelKind Kind, string Type, int Offset, string Units,
    double Scale, double Translate, int BitLow, int BitHigh, string? Expr,
    string? ScaleExpr = null, string? TranslateExpr = null)
{
    public int Size => Kind == ChannelKind.Expression ? 0 : Type switch
    {
        "U08" or "S08" => 1, "U16" or "S16" => 2, "U32" or "S32" or "F32" => 4, _ => throw new FormatException($"Unknown type {Type}")
    };
}

public sealed record DatalogEntry(string Channel, string Label, string Type, string Format, string? Condition);

/// <summary>Everything WMT needs from the firmware's INI: identity, poll command, channels, datalog layout.</summary>
public sealed class EcuDefinition
{
    public string Signature { get; init; } = "";
    public string QueryCommand { get; init; } = "";
    public string VersionCommand { get; init; } = "";
    public string RealtimeCommand { get; init; } = "";
    public int RealtimeBlockSize { get; init; }
    public bool BigEndian { get; init; } = true;
    public IReadOnlyDictionary<string, OutputChannel> Channels { get; init; } = new Dictionary<string, OutputChannel>();
    public IReadOnlyList<DatalogEntry> Datalog { get; init; } = [];

    /// <summary>Symbols that select INI branches. These must reflect how the tune is configured.</summary>
    public static IReadOnlyCollection<string> SymbolsFor(bool celsius, OxygenMode o2)
    {
        var s = new List<string>();
        if (celsius) s.Add("CELSIUS");
        if (o2 == OxygenMode.NarrowBandVolts) s.Add("NARROW_BAND_EGO");
        if (o2 == OxygenMode.WidebandLambda) s.Add("LAMBDA");
        return s;
    }

    public static EcuDefinition Load(string path, bool celsius, OxygenMode o2)
        => Parse(File.ReadLines(path, Encoding.Latin1), celsius, o2);

    public static EcuDefinition Parse(IEnumerable<string> lines, bool celsius, OxygenMode o2)
    {
        var syms = SymbolsFor(celsius, o2);
        // File-level defaults declared by the INI itself (e.g. "#set CAN_COMMANDS") are processed in-stream.
        var pp = IniPreprocessor.Process(lines, syms);

        string section = "";
        string signature = "", query = "", version = "", och = "";
        int block = 0; bool big = true;
        var channels = new Dictionary<string, OutputChannel>(StringComparer.Ordinal);
        var datalog = new List<DatalogEntry>();

        foreach (var raw in pp)
        {
            // Cheap pre-filter: most of the INI (menus, dialogs, help text) is UI definition WMT never reads.
            var head = raw.AsSpan().TrimStart();
            if (head.Length == 0 || head[0] == ';') continue;
            if (head[0] == '[') { section = head.TrimEnd().ToString().Trim('[', ']'); continue; }
            if (section is not ("MegaTune" or "OutputChannels" or "Datalog" or "Constants")) continue;
            if (section == "Constants" && !head.StartsWith("endianness")) continue;
            var line = StripComment(raw).Trim();
            if (line.Length == 0) continue;
            int eq = line.IndexOf('=');
            if (eq < 0) continue;
            var key = line[..eq].Trim();
            var val = line[(eq + 1)..].Trim();

            switch (section)
            {
                case "MegaTune":
                    if (key == "signature") signature = Unquote(val);
                    else if (key == "queryCommand") query = Unquote(val);
                    else if (key == "versionInfo") version = Unquote(val);
                    break;
                case "Constants":
                    if (key == "endianness") big = val.Equals("big", StringComparison.OrdinalIgnoreCase);
                    break;
                case "OutputChannels":
                    if (key == "ochBlockSize") block = int.Parse(val);
                    else if (key == "ochGetCommand") och = Unquote(val);
                    else if (TryParseChannel(key, val, out var ch)) channels[ch.Name] = ch;
                    break;
                case "Datalog":
                    if (key == "entry") { var e = ParseDatalog(val); if (e != null) datalog.Add(e); }
                    break;
            }
        }

        if (signature.Length == 0 || och.Length == 0 || block == 0)
            throw new FormatException("INI is missing signature, ochGetCommand or ochBlockSize.");

        return new EcuDefinition
        {
            Signature = signature, QueryCommand = query, VersionCommand = version,
            RealtimeCommand = och, RealtimeBlockSize = block, BigEndian = big,
            Channels = channels, Datalog = datalog
        };
    }

    static bool TryParseChannel(string name, string val, out OutputChannel ch)
    {
        ch = null!;
        if (val.StartsWith('{'))
        {
            var parts = SplitTop(val);
            var expr = parts[0].Trim()[1..^1].Trim();
            var units = parts.Count > 1 ? Unquote(parts[1]) : "";
            ch = new OutputChannel(name, ChannelKind.Expression, "", 0, units, 1, 0, 0, 0, expr);
            return true;
        }
        var p = SplitTop(val);
        if (p.Count >= 4 && p[0] == "scalar")
        {
            // Scale/translate are normally numbers but a few channels use "{ expr }" (e.g. unit-dependent scales).
            string? se = p.Count > 4 && p[4].StartsWith('{') ? p[4][1..^1].Trim() : null;
            string? te = p.Count > 5 && p[5].StartsWith('{') ? p[5][1..^1].Trim() : null;
            ch = new OutputChannel(name, ChannelKind.Scalar, p[1], int.Parse(p[2]), Unquote(p[3]),
                se == null && p.Count > 4 ? D(p[4]) : 1, te == null && p.Count > 5 ? D(p[5]) : 0, 0, 0, null, se, te);
            return true;
        }
        if (p.Count >= 4 && p[0] == "bits")
        {
            var r = p[3].Trim('[', ']').Split(':');
            ch = new OutputChannel(name, ChannelKind.Bits, p[1], int.Parse(p[2]), "", 1, 0, int.Parse(r[0]), int.Parse(r[1]), null);
            return true;
        }
        return false;
    }

    static DatalogEntry? ParseDatalog(string val)
    {
        var p = SplitTop(val);
        if (p.Count < 4) return null;
        string? cond = p.Count > 4 && p[4].StartsWith('{') ? p[4][1..^1].Trim() : null;
        return new DatalogEntry(p[0], Unquote(p[1]), p[2], Unquote(p[3]), cond);
    }

    static double D(string s) => double.Parse(s, System.Globalization.CultureInfo.InvariantCulture);

    internal static string Unquote(string s)
    {
        s = s.Trim();
        return s.Length >= 2 && s[0] == '"' && s[^1] == '"' ? s[1..^1] : s;
    }

    /// <summary>Remove ';' comments that are not inside quotes or braces.</summary>
    static string StripComment(string s)
    {
        bool q = false; int depth = 0;
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c == '"') q = !q;
            else if (!q && c == '{') depth++;
            else if (!q && c == '}') depth--;
            else if (!q && depth == 0 && c == ';') return s[..i];
        }
        return s;
    }

    /// <summary>Split on commas that are outside quotes, braces and parentheses.</summary>
    internal static List<string> SplitTop(string s)
    {
        var res = new List<string>(); int depth = 0; bool q = false; int start = 0;
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c == '"') q = !q;
            else if (q) continue;
            else if (c is '{' or '(' or '[') depth++;
            else if (c is '}' or ')' or ']') depth--;
            else if (c == ',' && depth == 0) { res.Add(s[start..i].Trim()); start = i + 1; }
        }
        res.Add(s[start..].Trim());
        return res;
    }
}

public enum OxygenMode { WidebandAfr, WidebandLambda, NarrowBandVolts }
