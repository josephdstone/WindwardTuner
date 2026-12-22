using System.Text.RegularExpressions;

namespace WMT.Core.Tuning;

/// <summary>Strips API keys and bearer tokens from user-facing text and crash logs.</summary>
public static class GrokSecrets
{
    static readonly Regex Bearer = new(@"Bearer\s+[A-Za-z0-9._\-+/=]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly Regex KeyLike = new(@"\b(xai-|sk-)[A-Za-z0-9_\-]{8,}\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static string Redact(string? text, string? apiKey = null)
    {
        if (string.IsNullOrEmpty(text)) return text ?? "";
        var s = text;
        if (!string.IsNullOrWhiteSpace(apiKey) && apiKey.Trim().Length >= 4)
            s = s.Replace(apiKey.Trim(), "[redacted]", StringComparison.Ordinal);
        s = Bearer.Replace(s, "Bearer [redacted]");
        s = KeyLike.Replace(s, "[redacted]");
        return s;
    }
}
