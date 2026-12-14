using WMT.Core.Ini;
using WMT.Core.Protocol;

namespace WMT.Core.Tuning;

public sealed record TuneReadProgress(int Page, int PageCount, int BytesDone, int BytesTotal);

public sealed record TuneReadResult(IReadOnlyList<byte[]> Pages, IReadOnlyList<TuneValue> Values, ConstantsDefinition Definition,
    EcuIdentity Identity, int CrcVerified, int CrcUnavailable, IReadOnlyList<string> Warnings);

/// <summary>
/// Downloads the whole configuration (tune) from the ECU, page by page, proves each page arrived intact against the ECU's own CRC,
/// and decodes it with the INI's memory map. Read-only: it can only issue the INI's read and checksum commands.
/// </summary>
public static class TuneReader
{
    public static async Task<TuneReadResult> ReadAsync(Ms3Session session, string iniPath, OxygenMode o2, IProgress<TuneReadProgress>? progress = null, int chunk = 256, CancellationToken ct = default)
    {
        var id = session.Identity ?? throw new InvalidOperationException("Connect before reading the tune.");
        var def = ConstantsDefinition.Load(iniPath, true, o2);
        if (def.Pages.Count == 0) throw new InvalidDataException("This INI describes no configuration pages.");
        long total = def.Pages.Sum(p => (long)p.Size); int done = 0, verified = 0, unavailable = 0;
        var pages = new List<byte[]>(); var warnings = new List<string>();
        foreach (var p in def.Pages)
        {
            ct.ThrowIfCancellationRequested();
            byte[] data = [];
            for (int attempt = 0; ; attempt++)
            {
                int baseDone = done;
                data = await session.ReadPageAsync(p.ReadCommand, p.Identifier, p.Size, chunk, n => progress?.Report(new(p.Number, def.Pages.Count, baseDone + n, (int)total)), ct);
                if (p.CrcCommand == null) { unavailable++; break; }
                var ecuCrc = await session.ReadPageCrcAsync(p.CrcCommand, p.Identifier, ct);
                if (ecuCrc == null) { unavailable++; warnings.Add($"Page {p.Number}: ECU gave no checksum, so this page could not be verified."); break; }
                if (ecuCrc == Crc32.Of(data)) { verified++; break; }
                if (attempt >= 1) throw new EcuProtocolException($"Page {p.Number} failed its checksum twice (ECU {ecuCrc:X8}, received {Crc32.Of(data):X8}). Not trusting this read; try again with a stronger link.");
            }
            pages.Add(data); done += p.Size;
        }
        var values = TuneDecoder.DecodeAuto(iniPath, o2, pages, out var used, out var skipped);
        if (used.Unresolved.Count > 0) warnings.Add($"{used.Unresolved.Count} settings depend on other settings and were not decoded.");
        if (skipped.Count > 0) warnings.Add($"{skipped.Count} settings fell outside their page and were skipped.");
        return new(pages, values, used, id, verified, unavailable, warnings);
    }

    /// <summary>Save as a TunerStudio-style .msq so it can be viewed, edited and compared like any imported tune.</summary>
    public static void SaveMsq(TuneReadResult r, string path, string comment = "Read from ECU by Windward Tuner")
        => MsqWriter.Write(path, r.Identity.Signature, r.Identity.VersionText, r.Definition.Pages.Count, comment, r.Values);
}
