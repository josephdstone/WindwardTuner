using System.Text;

namespace WMT.Core.Protocol;

/// <summary>
/// Expands the INI's command strings, e.g. "r\$tsCanId\x07%2o%2c":
/// \$tsCanId = CAN id byte, \xNN = literal byte, %2o = 16-bit offset, %2c = 16-bit count, %2i = 16-bit id (big endian).
/// </summary>
public static class CommandTemplate
{
    public static byte[] Build(string template, byte canId = 0, int offset = 0, int count = 0, string? pageId = null)
    {
        var o = new List<byte>();
        for (int i = 0; i < template.Length;)
        {
            char c = template[i];
            if (c == '\\')
            {
                if (template.AsSpan(i).StartsWith("\\$tsCanId")) { o.Add(canId); i += 9; continue; }
                if (i + 3 < template.Length && template[i + 1] == 'x') { o.Add(Convert.ToByte(template.Substring(i + 2, 2), 16)); i += 4; continue; }
                throw new FormatException($"Unsupported escape in command template '{template}'");
            }
            if (c == '%')
            {
                if (i + 3 > template.Length) throw new FormatException($"Truncated token in '{template}'");
                var tok = template.Substring(i, 3);
                switch (tok)
                {
                    case "%2o": o.Add((byte)(offset >> 8)); o.Add((byte)offset); break;
                    case "%2c": o.Add((byte)(count >> 8)); o.Add((byte)count); break;
                    case "%2i":   // the page identifier (itself a template such as "\$tsCanId\x04")
                        if (pageId == null) throw new FormatException($"Template '{template}' needs a page identifier.");
                        o.AddRange(Build(pageId, canId)); break;
                    default: throw new NotSupportedException($"Unsupported token {tok} in '{template}'");
                }
                i += 3; continue;
            }
            o.Add((byte)c); i++;
        }
        return o.ToArray();
    }

    public static string AsciiTrim(byte[] b) => Encoding.ASCII.GetString(b).TrimEnd('\0', ' ');
}
