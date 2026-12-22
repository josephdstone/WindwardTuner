using WMT.Core.Logging;

namespace WMT.Core.Protocol;

/// <summary>
/// Read-only MS3 diagnostic logger capture. Pages are fetched with the existing 'r' command:
/// 0xf0 tooth, 0xf1 trigger, 0xf2 composite, 0xf3 sync-error composite.
/// MS3 1.6.1 INI [LoggerDefinition] lists MAP/MAF/Engine loggers with explicit dataReadCommand values;
/// tooth/composite start is built into TunerStudio and is not spelled out as a startCommand in that INI.
/// Reading the logger tables is the documented protocol path. Whether a particular firmware also needs a
/// start/stop command before the page fills must be confirmed on a real car. This class never sends 'w' or 'b'.
/// Live dash and tune-read sessions do not call this type, so their r/k-only tests stay unchanged.
/// </summary>
public sealed class DiagnosticLogger(Ms3Session session)
{
    public const byte ToothTable = 0xf0;
    public const byte TriggerTable = 0xf1;
    public const byte CompositeTable = 0xf2;
    public const byte SyncErrorTable = 0xf3;

    public async Task<ToothLogCapture> CaptureToothAsync(CancellationToken ct = default)
    {
        var page = await session.ReadLoggerPageAsync(ToothTable, ToothCompositeDecoder.PageSize, ct: ct);
        return ToothCompositeDecoder.DecodeTooth(page, source: "ECU tooth logger");
    }

    public async Task<TriggerLogCapture> CaptureTriggerAsync(CancellationToken ct = default)
    {
        var page = await session.ReadLoggerPageAsync(TriggerTable, ToothCompositeDecoder.PageSize, ct: ct);
        return ToothCompositeDecoder.DecodeTrigger(page, source: "ECU trigger logger");
    }

    public async Task<CompositeLogCapture> CaptureCompositeAsync(bool syncError = false, CancellationToken ct = default)
    {
        var page = await session.ReadLoggerPageAsync(syncError ? SyncErrorTable : CompositeTable, ToothCompositeDecoder.PageSize, ct: ct);
        return ToothCompositeDecoder.DecodeComposite(page, source: syncError ? "ECU sync-error logger" : "ECU composite logger");
    }
}
