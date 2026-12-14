using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace WMT.Core.Tuning;

/// <summary>A decoded setting as stored in a .msq: scalars as numbers, bit-fields as the option text, arrays as rows×cols numbers.</summary>
public sealed record TuneValue(string Name, ConstKind Kind, int Page, string Text, double[] Numbers, int Rows, int Cols, int Digits, string Units);

/// <summary>Raw ECU configuration pages ⇄ named values. Decode is what a tune read uses; Encode exists so tests can feed the decoder a known memory image.</summary>
public static class TuneCodec
{
    public static List<TuneValue> Decode(ConstantsDefinition d, IReadOnlyList<byte[]> pages, out List<string> skipped)
    {
        skipped = []; var res = new List<TuneValue>(d.Constants.Count);
        foreach (var c in d.Constants)
        {
            if (c.Page < 1 || c.Page > pages.Count || c.Offset + c.ByteLength > pages[c.Page - 1].Length) { skipped.Add(c.Name); continue; }
            var pg = pages[c.Page - 1];
            switch (c.Kind)
            {
                case ConstKind.Scalar: { double v = Scale(c, Raw(c, pg, c.Offset, d.BigEndian)); res.Add(new(c.Name, c.Kind, c.Page, "", [v], 1, 1, c.Digits, c.Units)); break; }
                case ConstKind.Array:
                    {
                        var a = new double[c.Rows * c.Cols];
                        for (int i = 0; i < a.Length; i++) a[i] = Scale(c, Raw(c, pg, c.Offset + i * c.Width, d.BigEndian));
                        res.Add(new(c.Name, c.Kind, c.Page, "", a, c.Rows, c.Cols, c.Digits, c.Units)); break;
                    }
                case ConstKind.Bits:
                    {
                        long raw = (long)Raw(c, pg, c.Offset, d.BigEndian); int w = c.BitHi - c.BitLo + 1;
                        int idx = (int)((raw >> c.BitLo) & ((1L << w) - 1));
                        res.Add(new(c.Name, c.Kind, c.Page, idx < c.Options.Length ? c.Options[idx] : "INVALID", [], 1, 1, 0, "")); break;
                    }
            }
        }
        return res;
    }

    /// <summary>Build memory pages from values (missing values stay 0). Test and simulation use only: nothing sends this to an ECU.</summary>
    public static byte[][] Encode(ConstantsDefinition d, IReadOnlyDictionary<string, TuneValue> values)
    {
        var pages = d.Pages.Select(p => new byte[p.Size]).ToArray();
        foreach (var c in d.Constants)
        {
            if (!values.TryGetValue(c.Name, out var v) || c.Page > pages.Length) continue;
            var pg = pages[c.Page - 1];
            switch (c.Kind)
            {
                case ConstKind.Scalar when v.Numbers.Length == 1: Put(c, pg, c.Offset, d.BigEndian, Unscale(c, v.Numbers[0])); break;
                case ConstKind.Array when v.Numbers.Length == c.Rows * c.Cols:
                    for (int i = 0; i < v.Numbers.Length; i++) Put(c, pg, c.Offset + i * c.Width, d.BigEndian, Unscale(c, v.Numbers[i])); break;
                case ConstKind.Bits:
                    {
                        int idx = Array.IndexOf(c.Options, v.Text); if (idx < 0) break;
                        long cur = (long)Raw(c, pg, c.Offset, d.BigEndian), mask = ((1L << (c.BitHi - c.BitLo + 1)) - 1) << c.BitLo;
                        Put(c, pg, c.Offset, d.BigEndian, (cur & ~mask) | ((long)idx << c.BitLo) & mask); break;
                    }
            }
        }
        return pages;
    }

    static double Scale(ConstantDef c, double raw) => Math.Round((raw + c.Translate) * c.Scale, 9);
    static long Unscale(ConstantDef c, double user) => (long)Math.Round(user / c.Scale - c.Translate);

    static double Raw(ConstantDef c, byte[] p, int o, bool big)
    {
        switch (c.Type)
        {
            case "U08": return p[o];
            case "S08": return (sbyte)p[o];
            case "U16": return big ? (p[o] << 8 | p[o + 1]) : (p[o + 1] << 8 | p[o]);
            case "S16": return (short)(big ? (p[o] << 8 | p[o + 1]) : (p[o + 1] << 8 | p[o]));
            case "U32": return (uint)(big ? (p[o] << 24 | p[o + 1] << 16 | p[o + 2] << 8 | p[o + 3]) : (p[o + 3] << 24 | p[o + 2] << 16 | p[o + 1] << 8 | p[o]));
            case "S32": return big ? (p[o] << 24 | p[o + 1] << 16 | p[o + 2] << 8 | p[o + 3]) : (p[o + 3] << 24 | p[o + 2] << 16 | p[o + 1] << 8 | p[o]);
            default: throw new NotSupportedException(c.Type);
        }
    }

    static void Put(ConstantDef c, byte[] p, int o, bool big, long v)
    {
        int w = c.Width; for (int i = 0; i < w; i++) p[o + (big ? w - 1 - i : i)] = (byte)(v >> (8 * i));
    }
}

/// <summary>Values read from an existing .msq, by name.</summary>
public static class MsqValues
{
    public static Dictionary<string, TuneValue> Load(string path)
    {
        var doc = XDocument.Load(path); var res = new Dictionary<string, TuneValue>(StringComparer.Ordinal);
        XNamespace ns = doc.Root!.Name.Namespace;
        foreach (var pg in doc.Root.Elements(ns + "page"))
        {
            int page = int.TryParse((string?)pg.Attribute("number"), out var pn) ? pn + 1 : 0;
            foreach (var e in pg.Elements(ns + "constant"))
            {
                var name = (string?)e.Attribute("name"); if (name == null) continue;
                int.TryParse((string?)e.Attribute("rows"), out int rows); int.TryParse((string?)e.Attribute("cols"), out int cols);
                int.TryParse((string?)e.Attribute("digits"), out int dg); var units = (string?)e.Attribute("units") ?? "";
                var txt = e.Value.Trim();
                if (rows > 0 && cols > 0 && rows * cols >= 1 && e.Attribute("rows") != null)
                {
                    var nums = txt.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(s => double.Parse(s, CultureInfo.InvariantCulture)).ToArray();
                    res[name] = new(name, ConstKind.Array, page, "", nums, rows, cols, dg, units);
                }
                else if (double.TryParse(txt, NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) res[name] = new(name, ConstKind.Scalar, page, "", [d], 1, 1, dg, units);
                else res[name] = new(name, ConstKind.Bits, page, txt.Trim('"'), [], 1, 1, 0, "");
            }
        }
        return res;
    }
}

/// <summary>Writes decoded values as a TunerStudio-style .msq (pages numbered from 0, as TunerStudio does). Format follows the user's own file.</summary>
public static class MsqWriter
{
    public static void Write(string path, string signature, string firmwareInfo, int nPages, string comment, IEnumerable<TuneValue> values)
    {
        var inv = CultureInfo.InvariantCulture;
        XNamespace ns = "http://www.msefi.com/:msq";
        var root = new XElement(ns + "msq",
            new XElement(ns + "bibliography", new XAttribute("author", "Windward Tuner"), new XAttribute("tuneComment", comment), new XAttribute("writeDate", DateTime.Now.ToString("ddd MMM dd HH:mm:ss 'local' yyyy", inv))),
            new XElement(ns + "versionInfo", new XAttribute("fileFormat", "5.0"), new XAttribute("firmwareInfo", Uri.EscapeDataString(firmwareInfo).Replace("%20", "+")), new XAttribute("nPages", nPages), new XAttribute("signature", signature)));
        foreach (var g in values.GroupBy(v => v.Page).OrderBy(g => g.Key))
        {
            var pe = new XElement(ns + "page", new XAttribute("number", g.Key - 1));
            foreach (var v in g)
            {
                var el = new XElement(ns + "constant", new XAttribute("name", v.Name));
                if (v.Kind == ConstKind.Array)
                {
                    el.Add(new XAttribute("rows", v.Rows), new XAttribute("cols", v.Cols), new XAttribute("digits", v.Digits));
                    var sb = new StringBuilder("\n");
                    for (int r = 0; r < v.Rows; r++) { sb.Append("         "); for (int c = 0; c < v.Cols; c++) sb.Append(Fmt(v.Numbers[r * v.Cols + c])).Append(' '); sb.Append('\n'); }
                    el.Add(new XText(sb.Append("      ").ToString()));
                }
                else if (v.Kind == ConstKind.Scalar) { el.Add(new XAttribute("digits", v.Digits)); el.Add(new XText(Fmt(v.Numbers[0]))); }
                else el.Add(new XText("\"" + v.Text + "\""));
                if (v.Units.Length > 0) el.SetAttributeValue("units", v.Units);
                pe.Add(el);
            }
            root.Add(pe);
        }
        var doc = new XDocument(new XDeclaration("1.0", "ISO-8859-1", null), root);
        var tmp = path + ".tmp";
        using (var w = XmlWriter.Create(tmp, new XmlWriterSettings { Encoding = Encoding.Latin1, Indent = false })) doc.Save(w);
        File.Move(tmp, path, true);
    }

    static string Fmt(double v) { var s = v.ToString("0.0#####", CultureInfo.InvariantCulture); return s; }
}
