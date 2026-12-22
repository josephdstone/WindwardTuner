using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using WMT.Core.Ini;

namespace WMT.Core.Protocol;

public sealed class EcuIdentity
{
    public string Signature { get; init; } = "";
    public string VersionText { get; init; } = "";
    public string Firmware { get; init; } = "";
}

public class EcuProtocolException(string msg) : Exception(msg);
public sealed class UnsupportedEcuException(string msg) : EcuProtocolException(msg);

/// <summary>
/// Read-only MS3 session. v0.1 deliberately has NO write/burn commands: nothing in this class can alter ECU memory.
/// </summary>
public sealed class Ms3Session(IEcuTransport transport, EcuDefinition def, byte canId = 0)
{
    /// <summary>Firmware builds WMT has been validated against. Anything else is refused, not guessed at.</summary>
    public static readonly IReadOnlySet<string> SupportedFirmware = new HashSet<string> { "1.6.1" };

    public TimeSpan ReadTimeout { get; set; } = TimeSpan.FromMilliseconds(500);
    public int Retries { get; set; } = 2;
    public EcuIdentity? Identity { get; private set; }
    public int RangeMergeGap => transport.PreferredRangeMergeGap;

    public async Task<EcuIdentity> ConnectAsync(CancellationToken ct = default)
    {
        await transport.OpenAsync(ct);
        await transport.DiscardInputAsync(ct);

        var sig = CommandTemplate.AsciiTrim(await RequestAsync(def.QueryCommand, 0, 20, ct));
        if (sig != def.Signature)
            throw new UnsupportedEcuException($"ECU signature '{sig}' does not match the loaded INI ('{def.Signature}'). Wrong INI or firmware.");

        var ver = CommandTemplate.AsciiTrim(await RequestAsync(def.VersionCommand, 0, 60, ct));
        var m = Regex.Match(ver, @"MS3\s+(\d+\.\d+\.\d+)");
        var fw = m.Success ? m.Groups[1].Value : "";
        if (!SupportedFirmware.Contains(fw))
            throw new UnsupportedEcuException($"Firmware '{(fw == "" ? ver : fw)}' is not supported (supported: {string.Join(", ", SupportedFirmware)}).");

        return Identity = new EcuIdentity { Signature = sig, VersionText = ver, Firmware = fw };
    }

    /// <summary>Requests bytes [0, length) of the realtime block (length ≤ ochBlockSize) — poll only what you display/log.</summary>
    public async Task<byte[]> ReadRealtimeAsync(int length, CancellationToken ct = default)
    {
        if (length <= 0 || length > def.RealtimeBlockSize) throw new ArgumentOutOfRangeException(nameof(length));
        return await RequestAsync(def.RealtimeCommand, 0, length, ct);
    }

    /// <summary>Byte ranges (offset, length) needed to decode the channels, following derived-channel dependencies.</summary>
    public static List<(int Offset, int Length)> NeededRanges(EcuDefinition d, IEnumerable<string> channels, int maxGap = 24)
    {
        var spans = new List<(int s, int e)>(); var seen = new HashSet<string>();
        void Visit(string n)
        {
            if (!seen.Add(n) || !d.Channels.TryGetValue(n, out var c)) return;
            if (c.Kind == ChannelKind.Expression) foreach (Match t in Regex.Matches(c.Expr!, @"[A-Za-z_]\w*")) Visit(t.Value);
            else
            {
                spans.Add((c.Offset, c.Offset + c.Size));
                foreach (var ex in new[] { c.ScaleExpr, c.TranslateExpr }.Where(x => x != null))
                    foreach (Match t in Regex.Matches(ex!, @"[A-Za-z_]\w*")) Visit(t.Value);
            }
        }
        foreach (var n in channels) Visit(n);
        spans.Sort();
        var merged = new List<(int Offset, int Length)>();
        foreach (var (st, en) in spans)
        {
            if (merged.Count > 0 && st - (merged[^1].Offset + merged[^1].Length) <= maxGap)
            {
                var m = merged[^1]; merged[^1] = (m.Offset, Math.Max(m.Offset + m.Length, en) - m.Offset);
            }
            else merged.Add((st, en - st));
        }
        return merged;
    }

    /// <summary>Total bytes up to the highest needed byte (single-block polling).</summary>
    public static int RequiredLength(EcuDefinition d, IEnumerable<string> channels)
        => NeededRanges(d, channels).Select(r => r.Offset + r.Length).DefaultIfEmpty(0).Max();

    public async Task<List<(int Offset, byte[] Data)>> ReadSegmentsAsync(IReadOnlyList<(int Offset, int Length)> ranges, CancellationToken ct = default)
    {
        var res = new List<(int, byte[])>(ranges.Count);
        foreach (var (o, l) in ranges)
        {
            if (o < 0 || l <= 0 || o + l > def.RealtimeBlockSize) throw new ArgumentOutOfRangeException(nameof(ranges));
            res.Add((o, await RequestAsync(def.RealtimeCommand, o, l, ct)));
        }
        return res;
    }

    public async IAsyncEnumerable<List<(int Offset, byte[] Data)>> StreamAsync(IReadOnlyList<(int Offset, int Length)> ranges,
        int maxConsecutiveFailures = 5, [EnumeratorCancellation] CancellationToken ct = default)
    {
        int failures = 0;
        while (!ct.IsCancellationRequested)
        {
            List<(int, byte[])>? seg = null;
            try { seg = await ReadSegmentsAsync(ranges, ct); failures = 0; }
            catch (TimeoutException) when (++failures < maxConsecutiveFailures) { }
            if (seg != null) yield return seg;
        }
    }

    /// <summary>
    /// Read bytes of a configuration page. Read-only: only the INI's page-read ('r') and page-CRC ('k') commands are ever used.
    /// Reads in chunks (BLE links drop long responses) and returns the whole span.
    /// </summary>
    public async Task<byte[]> ReadPageAsync(string readTemplate, string pageId, int size, int chunk = 256, Action<int>? bytesDone = null, CancellationToken ct = default)
    {
        if (!readTemplate.StartsWith('r') || readTemplate.Contains('w')) throw new ArgumentException("Only read commands are allowed here.", nameof(readTemplate));
        var page = new byte[size];
        for (int off = 0; off < size; off += chunk)
        {
            int n = Math.Min(chunk, size - off);
            (await RequestAsync(readTemplate, off, n, ct, pageId)).CopyTo(page, off);
            bytesDone?.Invoke(off + n);
        }
        return page;
    }

    /// <summary>The ECU's own CRC32 of a page (command 'k'), or null when the firmware doesn't answer. Used to prove a read arrived intact.</summary>
    public async Task<uint?> ReadPageCrcAsync(string crcTemplate, string pageId, CancellationToken ct = default)
    {
        if (!crcTemplate.StartsWith('k')) throw new ArgumentException("Not a CRC command.", nameof(crcTemplate));
        try { var b = await RequestAsync(crcTemplate, 0, 4, ct, pageId); return (uint)(b[0] << 24 | b[1] << 16 | b[2] << 8 | b[3]); }
        catch (TimeoutException) { return null; }
    }

    /// <summary>
    /// Read an MS3 diagnostic logger page (0xf0–0xf3 and the other high-speed tables). Read-only: only 'r' is sent.
    /// Tooth/composite start sequencing is not listed in the 1.6.1 INI LoggerDefinition and needs on-car verification.
    /// </summary>
    public async Task<byte[]> ReadLoggerPageAsync(byte table, int size = 1024, int chunk = 256, CancellationToken ct = default)
    {
        if (table < 0xf0) throw new ArgumentOutOfRangeException(nameof(table), "Diagnostic logger tables start at 0xf0.");
        var template = $"r\\$tsCanId\\x{table:x2}%2o%2c";
        var page = new byte[size];
        for (int off = 0; off < size; off += chunk)
        {
            int n = Math.Min(chunk, size - off);
            (await RequestAsync(template, off, n, ct)).CopyTo(page, off);
        }
        return page;
    }

    async Task<byte[]> RequestAsync(string template, int offset, int count, CancellationToken ct, string? pageId = null)
    {
        var cmd = CommandTemplate.Build(template, canId, offset, count, pageId);
        // Identity commands embed their own offset/count in the template; honour those lengths.
        int expected = TemplateCount(template, pageId) ?? count;
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                await transport.WriteAsync(cmd, ct);
                return await ReadExactAsync(expected, ct);
            }
            catch (TimeoutException) when (attempt < Retries)
            {
                await transport.DiscardInputAsync(ct); // resync before retrying
            }
        }
    }

    // For fixed commands like "r\$tsCanId\x0f\x00\x00\x00\x14" the last two bytes are the response length.
    static int? TemplateCount(string t, string? pageId)
    {
        if (t.Contains("%2c")) return null;
        var b = CommandTemplate.Build(t, 0, 0, 0, pageId);
        return b.Length >= 6 ? (b[^2] << 8) | b[^1] : null;
    }

    async Task<byte[]> ReadExactAsync(int n, CancellationToken ct)
    {
        var buf = new byte[n]; int got = 0;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(ReadTimeout);
        try
        {
            while (got < n)
            {
                int r = await transport.ReadAsync(buf.AsMemory(got), cts.Token);
                if (r == 0) throw new EcuProtocolException("Connection closed by ECU link.");
                got += r;
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException($"Timed out after {got}/{n} bytes.");
        }
        return buf;
    }
}
