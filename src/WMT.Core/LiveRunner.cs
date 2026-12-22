using WMT.Core.Ini;
using WMT.Core.Logging;
using WMT.Core.Protocol;

namespace WMT.Core;

/// <summary>IsDemo = the values are simulated; UIs must show that.</summary>
public sealed record LiveSample(ChannelFrame Frame, IReadOnlyList<ValidationIssue> Issues, int FrameCount, bool IsDemo = false);

/// <summary>Poll → decode → validate → log → notify. The UI layer only supplies a callback.</summary>
public static class LiveRunner
{
    /// <summary>Channels the instrument cluster needs even when logging is off. Missing INI names are skipped by the poller.</summary>
    public static readonly string[] DashboardChannels =
    [
        "rpm", "afr1", "afrtgt1", "lambda1", "map", "barometer", "boostpsig", "coolant", "mat", "batteryVoltage",
        "tps", "throttle", "advance", "pulseWidth1", "dutyCycle1", "oilPressure", "fuelPressure", "knk_rtd",
        "gear", "vss1", "fuelload", "egocor1", "warmupEnrich", "accelEnrich", "gammaEnrich", "veCurr1"
    ];

    public static async Task RunAsync(Ms3Session session, EcuDefinition def, CsvLogger? logger,
        IReadOnlyDictionary<string, double> tuneConstants, Action<LiveSample> onSample, CancellationToken ct, bool isDemo = false)
    {
        // Poll only as many bytes as the dashboard + the datalog channels need (faster refresh over slow links).
        var wanted = DashboardChannels.Concat(logger?.ChannelNames ?? []).Where(n => n != "time");
        var ranges = Ms3Session.NeededRanges(def, wanted, session.RangeMergeGap);
        if (ranges.Count == 0) throw new InvalidOperationException("No decodable channels selected.");
        var parsed = new Dictionary<string, Expression>();
        int n = 0;
        await foreach (var segs in session.StreamAsync(ranges, ct: ct))
        {
            var frame = new ChannelFrame(def, segs, tuneConstants, parsed);
            logger?.Write(frame);
            onSample(new LiveSample(frame, FrameValidator.Check(frame, def), ++n, isDemo));
        }
    }
}
