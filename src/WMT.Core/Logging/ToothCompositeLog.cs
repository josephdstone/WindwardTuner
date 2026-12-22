using System.Globalization;
using System.Text;

namespace WMT.Core.Logging;

public enum DiagnosticLogKind { Tooth, Trigger, Composite, SyncError }

public sealed record ToothLogFrame(int Index, double ToothTimeMs, double TimeMs, bool MissingTooth);

public sealed record TriggerLogFrame(int Index, double TriggerTimeMs, double TimeMs);

public sealed record CompositeLogFrame(
    int Index, double PriLevel, double SecLevel, double Trigger, double Sync, double ToothTimeMs, double TimeMs);

public sealed record ToothLogCapture(IReadOnlyList<ToothLogFrame> Frames, bool Simulated, string Source);
public sealed record TriggerLogCapture(IReadOnlyList<TriggerLogFrame> Frames, bool Simulated, string Source);
public sealed record CompositeLogCapture(IReadOnlyList<CompositeLogFrame> Frames, bool Simulated, string Source, bool SyncLoss);

/// <summary>
/// Decodes MS3 diagnostic logger pages and writes MegaLogViewer / TunerStudio CSV.
/// Record layouts follow the published MS3 serial tables (0xf0 tooth, 0xf1 trigger, 0xf2 composite, 0xf3 sync-error)
/// and TunerStudio CSV headers. Exact on-car scaling of tooth ticks still needs a real capture to confirm.
/// </summary>
public static class ToothCompositeDecoder
{
    public const int PageSize = 1024;
    /// <summary>MS3 tooth/trigger logger entries are treated as big-endian U16 microseconds. Confirm on a real ECU.</summary>
    public const double ToothTickUs = 1.0;
    /// <summary>Composite timestamps are treated as big-endian U32 microseconds, matching TunerStudio's 0.001 ms scale.</summary>
    public const double CompositeTickUs = 1.0;

    public static ToothLogCapture DecodeTooth(ReadOnlySpan<byte> page, bool simulated = false, string source = "ECU")
    {
        var frames = new List<ToothLogFrame>();
        double t = 0;
        double median = MedianToothUs(page);
        for (int i = 0; i + 1 < page.Length; i += 2)
        {
            int ticks = (page[i] << 8) | page[i + 1];
            if (ticks == 0) { if (frames.Count > 0) break; continue; }
            double ms = ticks * ToothTickUs / 1000.0;
            t += ms;
            bool missing = median > 0 && ticks > median * 1.6;
            frames.Add(new(frames.Count, ms, t, missing));
        }
        return new(frames, simulated, source);
    }

    public static TriggerLogCapture DecodeTrigger(ReadOnlySpan<byte> page, bool simulated = false, string source = "ECU")
    {
        var tooth = DecodeTooth(page, simulated, source);
        return new(tooth.Frames.Select(f => new TriggerLogFrame(f.Index, f.ToothTimeMs, f.TimeMs)).ToList(), simulated, source);
    }

    public static CompositeLogCapture DecodeComposite(ReadOnlySpan<byte> page, bool simulated = false, string source = "ECU")
    {
        var frames = new List<CompositeLogFrame>();
        double prevMs = 0;
        bool started = false, syncLoss = false;
        for (int i = 0; i + 4 < page.Length; i += 5)
        {
            uint ticks = (uint)(page[i] << 24 | page[i + 1] << 16 | page[i + 2] << 8 | page[i + 3]);
            byte flags = page[i + 4];
            if (ticks == 0 && flags == 0) { if (started) break; continue; }
            double timeMs = ticks * CompositeTickUs / 1000.0;
            double tooth = started ? Math.Max(0, timeMs - prevMs) : timeMs;
            double pri = (flags & 0x01) != 0 ? 1 : 0;
            double sec = (flags & 0x02) != 0 ? 1 : 0;
            double trig = (flags & 0x04) != 0 ? 1 : 0;
            double sync = (flags & 0x08) != 0 ? 1 : 0;
            if (started && sync < 0.5) syncLoss = true;
            frames.Add(new(frames.Count, pri, sec, trig, sync, tooth, timeMs));
            prevMs = timeMs; started = true;
        }
        return new(frames, simulated, source, syncLoss || DetectSyncLoss(frames));
    }

    public static bool DetectSyncLoss(IReadOnlyList<CompositeLogFrame> frames)
    {
        bool seenSync = false;
        foreach (var f in frames)
        {
            if (f.Sync >= 0.5) seenSync = true;
            else if (seenSync) return true;
        }
        return false;
    }

    public static byte[] EncodeTooth(IReadOnlyList<ToothLogFrame> frames)
    {
        var page = new byte[PageSize];
        int n = Math.Min(frames.Count, PageSize / 2);
        for (int i = 0; i < n; i++)
        {
            int ticks = (int)Math.Clamp(Math.Round(frames[i].ToothTimeMs * 1000.0 / ToothTickUs), 1, 65535);
            page[i * 2] = (byte)(ticks >> 8); page[i * 2 + 1] = (byte)ticks;
        }
        return page;
    }

    public static byte[] EncodeComposite(IReadOnlyList<CompositeLogFrame> frames)
    {
        var page = new byte[PageSize];
        int n = Math.Min(frames.Count, PageSize / 5);
        for (int i = 0; i < n; i++)
        {
            uint ticks = (uint)Math.Clamp(Math.Round(frames[i].TimeMs * 1000.0 / CompositeTickUs), 1, uint.MaxValue);
            int o = i * 5;
            page[o] = (byte)(ticks >> 24); page[o + 1] = (byte)(ticks >> 16); page[o + 2] = (byte)(ticks >> 8); page[o + 3] = (byte)ticks;
            byte flags = 0;
            if (frames[i].PriLevel >= 0.5) flags |= 0x01;
            if (frames[i].SecLevel >= 0.5) flags |= 0x02;
            if (frames[i].Trigger >= 0.5) flags |= 0x04;
            if (frames[i].Sync >= 0.5) flags |= 0x08;
            page[o + 4] = flags;
        }
        return page;
    }

    static double MedianToothUs(ReadOnlySpan<byte> page)
    {
        var vals = new List<int>();
        for (int i = 0; i + 1 < page.Length; i += 2)
        {
            int ticks = (page[i] << 8) | page[i + 1];
            if (ticks == 0) { if (vals.Count > 0) break; continue; }
            vals.Add(ticks);
        }
        if (vals.Count == 0) return 0;
        vals.Sort();
        return vals[vals.Count / 2];
    }
}

/// <summary>TunerStudio / MegaLogViewer CSV for tooth and composite captures.</summary>
public static class TriggerLogCsv
{
    public static string Tooth(ToothLogCapture cap, string firmware = "MS3")
    {
        var sb = new StringBuilder();
        sb.AppendLine("#Firmware: " + firmware + (cap.Simulated ? " DEMO MODE - SIMULATED DATA" : ""));
        sb.AppendLine("ToothTime,Time");
        sb.AppendLine("ms,ms");
        foreach (var f in cap.Frames)
            sb.AppendLine(F(f.ToothTimeMs) + "," + F(f.TimeMs));
        return sb.ToString();
    }

    public static string Trigger(TriggerLogCapture cap, string firmware = "MS3")
    {
        var sb = new StringBuilder();
        sb.AppendLine("#Firmware: " + firmware + (cap.Simulated ? " DEMO MODE - SIMULATED DATA" : ""));
        sb.AppendLine("ToothTime,Time");
        sb.AppendLine("ms,ms");
        foreach (var f in cap.Frames)
            sb.AppendLine(F(f.TriggerTimeMs) + "," + F(f.TimeMs));
        return sb.ToString();
    }

    public static string Composite(CompositeLogCapture cap, string firmware = "MS3")
    {
        var sb = new StringBuilder();
        sb.AppendLine("#Firmware: " + firmware + (cap.Simulated ? " DEMO MODE - SIMULATED DATA" : ""));
        sb.AppendLine("PriLevel,SecLevel,Trigger,Sync,ToothTime,Time");
        sb.AppendLine("Flag,Flag,Flag,Flag,ms,ms");
        foreach (var f in cap.Frames)
            sb.AppendLine($"{F(f.PriLevel)},{F(f.SecLevel)},{F(f.Trigger)},{F(f.Sync)},{F(f.ToothTimeMs)},{F(f.TimeMs)}");
        return sb.ToString();
    }

    public static void Write(string path, string csv) => File.WriteAllText(path, csv);

    static string F(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);
}

/// <summary>
/// Simulated 36-1 crank + cam capture so the logger UI can be exercised with no ECU.
/// Optional sync-loss drops the Sync flag and injects a short noise tooth.
/// </summary>
public static class FakeTriggerLog
{
    public static ToothLogCapture Tooth(double rpm = 900, int revolutions = 8, bool syncLoss = false)
    {
        var frames = BuildTooth(rpm, revolutions, syncLoss);
        return new(frames, true, "DEMO · SIMULATED");
    }

    public static TriggerLogCapture Trigger(double rpm = 900, int revolutions = 8, int cylinders = 4)
    {
        double revMs = 60000.0 / rpm;
        double step = revMs / Math.Max(1, cylinders);
        var frames = new List<TriggerLogFrame>();
        double t = 0;
        int n = revolutions * cylinders;
        for (int i = 0; i < n; i++) { t += step; frames.Add(new(i, step, t)); }
        return new(frames, true, "DEMO · SIMULATED");
    }

    public static CompositeLogCapture Composite(double rpm = 900, int revolutions = 2, bool syncLoss = true)
    {
        double toothMs = 60000.0 / rpm / 36.0;
        var frames = new List<CompositeLogFrame>();
        double t = 0;
        bool cam = false, pri = false;
        int lostAt = syncLoss ? revolutions * 36 / 2 : int.MaxValue;
        int eventIndex = 0;
        void Edge(double dt, bool trigger, bool sync)
        {
            t += dt;
            frames.Add(new(frames.Count, pri ? 1 : 0, cam ? 1 : 0, trigger ? 1 : 0, sync ? 1 : 0, dt, t));
            eventIndex++;
        }
        for (int rev = 0; rev < revolutions; rev++)
        {
            for (int tooth = 0; tooth < 36; tooth++)
            {
                bool missing = tooth == 35;
                bool sync = eventIndex < lostAt;
                if (missing)
                {
                    pri = false;
                    Edge(toothMs * 2, false, sync);
                    continue;
                }
                pri = true;
                Edge(toothMs * 0.45, false, sync);
                pri = false;
                Edge(toothMs * 0.55, false, eventIndex < lostAt);
                if (tooth == 10)
                {
                    cam = !cam;
                    Edge(toothMs * 0.12, true, eventIndex < lostAt);
                }
                if (syncLoss && eventIndex == lostAt)
                    Edge(toothMs * 0.2, false, false);
            }
        }
        return new(frames, true, "DEMO · SIMULATED", ToothCompositeDecoder.DetectSyncLoss(frames) || syncLoss);
    }

    static List<ToothLogFrame> BuildTooth(double rpm, int revolutions, bool syncLoss)
    {
        double toothMs = 60000.0 / rpm / 36.0;
        var frames = new List<ToothLogFrame>();
        double t = 0;
        int lostAt = syncLoss ? revolutions * 35 / 2 : int.MaxValue;
        for (int rev = 0; rev < revolutions; rev++)
        {
            for (int tooth = 0; tooth < 35; tooth++)
            {
                t += toothMs;
                frames.Add(new(frames.Count, toothMs, t, false));
                if (syncLoss && frames.Count == lostAt)
                {
                    t += toothMs * 0.18;
                    frames.Add(new(frames.Count, toothMs * 0.18, t, false));
                }
            }
            t += toothMs * 2;
            frames.Add(new(frames.Count, toothMs * 2, t, true));
        }
        return frames;
    }
}
