using System.Globalization;
using System.Text;
using System.Xml.Linq;

namespace WMT.Core.Tune;

/// <summary>
/// Read-only view of a TunerStudio .msq: identity plus the numeric constants/pcVariables.
/// Used to (a) confirm the tune and INI belong together, and (b) resolve constants such as egonum in datalog conditions.
/// </summary>
public sealed class MsqInfo
{
    public string Signature { get; init; } = "";
    public string FirmwareInfo { get; init; } = "";
    public IReadOnlyDictionary<string, string> Text { get; init; } = new Dictionary<string, string>();
    public IReadOnlyDictionary<string, double> Numeric { get; init; } = new Dictionary<string, double>();

    public static MsqInfo Load(string path)
    {
        // The msq is ISO-8859-1 XML; XDocument.Load(path) honours the declaration.
        var doc = XDocument.Load(path);
        var root = doc.Root!;
        XNamespace ns = root.Name.Namespace;
        var vi = root.Element(ns + "versionInfo");
        var text = new Dictionary<string, string>(); var num = new Dictionary<string, double>();
        foreach (var e in root.Descendants().Where(e => e.Name.LocalName is "constant" or "pcVariable"))
        {
            var name = (string?)e.Attribute("name"); if (name == null) continue;
            var v = e.Value.Trim().Trim('"');
            text[name] = v;
            if (double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) num[name] = d;
        }
        return new MsqInfo
        {
            Signature = (string?)vi?.Attribute("signature") ?? "",
            FirmwareInfo = Uri.UnescapeDataString(((string?)vi?.Attribute("firmwareInfo") ?? "").Replace('+', ' ')),
            Text = text, Numeric = num
        };
    }
}
