using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace WMT.Core.Tuning;

/// <summary>
/// A TunerStudio .msq opened for offline editing. Only array constants (tables and bins) are exposed for change;
/// everything else in the file is carried through untouched. Saving always goes to a NEW path, never over the source.
/// Nothing here talks to an ECU.
/// </summary>
public sealed class TuneFile
{
    sealed class Arr { public required XElement El; public int Rows, Cols, Digits; public string Units = ""; public double[] V = []; public bool Dirty; }
    readonly XDocument _doc;
    readonly Dictionary<string, Arr> _arrays = new(StringComparer.Ordinal);
    public string Signature { get; }
    public string SourcePath { get; }

    TuneFile(XDocument d, string path)
    {
        _doc = d; SourcePath = path;
        XNamespace ns = d.Root!.Name.Namespace;
        Signature = (string?)d.Root.Element(ns + "versionInfo")?.Attribute("signature") ?? "";
        foreach (var e in d.Root.Descendants(ns + "constant"))
        {
            var name = (string?)e.Attribute("name");
            if (name == null || !int.TryParse((string?)e.Attribute("rows"), out int rows) || !int.TryParse((string?)e.Attribute("cols"), out int cols)) continue;
            if (rows * cols <= 1) continue;
            var vals = e.Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (vals.Length != rows * cols) continue;
            var v = new double[vals.Length]; bool ok = true;
            for (int i = 0; i < v.Length && ok; i++) ok = double.TryParse(vals[i], NumberStyles.Float, CultureInfo.InvariantCulture, out v[i]);
            if (!ok) continue;
            _arrays[name] = new Arr { El = e, Rows = rows, Cols = cols, Digits = int.TryParse((string?)e.Attribute("digits"), out var dg) ? dg : 1, Units = (string?)e.Attribute("units") ?? "", V = v };
        }
    }

    public static TuneFile Load(string path) => new(XDocument.Load(path, LoadOptions.PreserveWhitespace), path);

    /// <summary>Single-value settings (scalars and bit-field options) by name, as TunerStudio wrote them; used to apply car options to a base tune.</summary>
    public bool HasSetting(string name) => FindSingle(name) != null;
    XElement? FindSingle(string name)
    {
        XNamespace ns = _doc.Root!.Name.Namespace;
        return _doc.Root.Descendants(ns + "constant").FirstOrDefault(e => (string?)e.Attribute("name") == name && e.Attribute("rows") == null);
    }
    public string? GetSetting(string name) => FindSingle(name)?.Value.Trim();
    /// <summary>Set a scalar (digits as in the file). Throws if the setting isn't a plain scalar in this tune.</summary>
    public void SetScalar(string name, double value)
    {
        var e = FindSingle(name) ?? throw new ArgumentException($"Tune has no setting '{name}'.");
        if (!double.TryParse(e.Value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out _)) throw new ArgumentException($"'{name}' is not a number setting.");
        int digits = int.TryParse((string?)e.Attribute("digits"), out var d) ? d : 1;
        e.Value = Math.Round(value, Math.Max(digits, 3)).ToString("0.0#####", CultureInfo.InvariantCulture);
    }
    /// <summary>Set a bit-field option by its text, e.g. "Odd fire". Throws if the setting isn't an option setting.</summary>
    public void SetOption(string name, string text)
    {
        var e = FindSingle(name) ?? throw new ArgumentException($"Tune has no setting '{name}'.");
        if (!e.Value.Trim().StartsWith('"')) throw new ArgumentException($"'{name}' is not an option setting.");
        e.Value = "\"" + text + "\"";
    }

    public bool Has(string array) => _arrays.ContainsKey(array);
    public IEnumerable<string> ArrayNames => _arrays.Keys;
    public (int Rows, int Cols, int Digits, string Units) Shape(string array) { var a = _arrays[array]; return (a.Rows, a.Cols, a.Digits, a.Units); }
    public double[] Get(string array) => (double[])_arrays[array].V.Clone();

    public void Set(string array, double[] values)
    {
        var a = _arrays[array];
        if (values.Length != a.V.Length) throw new ArgumentException("Array size cannot change.");
        a.V = (double[])values.Clone(); a.Dirty = true;
    }

    /// <summary>Writes the tune, with edited arrays re-serialised, to <paramref name="path"/>. Refuses to overwrite the file it was loaded from.</summary>
    public void SaveAs(string path)
    {
        if (Path.GetFullPath(path) == Path.GetFullPath(SourcePath)) throw new IOException("Refusing to overwrite the original tune; save under a new name.");
        var inv = CultureInfo.InvariantCulture;
        foreach (var a in _arrays.Values.Where(a => a.Dirty))
        {
            var sb = new StringBuilder("\n");
            for (int r = 0; r < a.Rows; r++)
            {
                sb.Append("         ");
                for (int c = 0; c < a.Cols; c++) sb.Append(a.V[r * a.Cols + c].ToString("F" + a.Digits, inv)).Append(' ');
                sb.Append('\n');
            }
            sb.Append("      ");
            a.El.Value = sb.ToString();
        }
        using var w = XmlWriter.Create(path, new XmlWriterSettings { Encoding = Encoding.Latin1, Indent = false });
        _doc.Save(w);
    }
}
