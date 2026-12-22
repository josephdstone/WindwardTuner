using WMT.Core.Ini;

namespace WMT.Core.Tuning;

public sealed record VeTuneOptions
{
    public double MinRpm { get; init; } = 600;
    public double MinCoolantC { get; init; } = 70;
    public double MinAfr { get; init; } = 9;
    public double MaxAfr { get; init; } = 20;
    public double LagSeconds { get; init; } = 0.2;
    public double MaxTpsRatePerSec { get; init; } = 25;
    public double MaxRpmRatePerSec { get; init; } = 1500;
    public double MaxRatioError { get; init; } = 0.35;
    public double MinWeight { get; init; } = 3;
    public double MinOccupancySeconds { get; init; } = 0.4;
    public double MaxChangePercent { get; init; } = 15;
    public bool UseEgoCorrection { get; init; } = true;
    public double EgoSaturatedPct { get; init; } = 25;
    public double MaxDutyPercent { get; init; } = 90;
    public double EnrichmentActive { get; init; } = 1; // warmup % above 100, or accel ms / gamma % above 0
}

public sealed record CellEvidence(int Row, int Col, double Current, double Proposed, double Weight, double MeanRatio, double StdDev,
    Confidence Confidence, int Hits, double OccupancySeconds, double NeighbourDelta);

public sealed record VeTuneResult(
    IReadOnlyList<CellEvidence> Cells,
    int Used, int Total,
    IReadOnlyDictionary<string, int> Rejected,
    IReadOnlyList<string> MissingColumns);

/// <summary>
/// Guided offline VE analysis. Proposes per-cell changes with occupancy, hit count and neighbour agreement.
/// Nothing is written to a table until the workshop applies accepted cells, and nothing reaches the ECU.
/// </summary>
public static class VeTuneEngine
{
    public static readonly string[] RequiredChannels = ["time", "rpm", "fuelload", "afr1", "afrtgt1", "coolant"];

    public static List<string> MissingColumns(LogData log, EcuDefinition def)
    {
        var miss = new List<string>();
        foreach (var ch in RequiredChannels)
            if (ch != "time" && log.ByChannel(def, ch) is null) miss.Add(ch);
        if (log.Throttle(def) is null) miss.Add("tps or throttle");
        if (log.Rows == 0) miss.Add("no data rows");
        return miss;
    }

    public static List<AnalyzeSampleEx> SamplesFrom(LogData log, EcuDefinition def, bool celsius)
    {
        var miss = MissingColumns(log, def);
        if (miss.Count > 0) throw new InvalidDataException("Log is missing required columns: " + string.Join(", ", miss) + ".");
        double[] Need(string ch) => log.ByChannel(def, ch)!;
        var t = Need("time"); var rpm = Need("rpm"); var load = Need("fuelload"); var afr = Need("afr1"); var tgt = Need("afrtgt1"); var clt = Need("coolant");
        var tps = log.Throttle(def)!;
        var ego = log.ByChannel(def, "egocor1");
        var wue = log.ByChannel(def, "warmupEnrich");
        var acc = log.ByChannel(def, "accelEnrich");
        var gam = log.ByChannel(def, "gammaEnrich");
        var duty = log.ByChannel(def, "dutyCycle1");
        var list = new List<AnalyzeSampleEx>(log.Rows);
        for (int i = 0; i < log.Rows; i++)
        {
            if (double.IsNaN(rpm[i]) || double.IsNaN(load[i]) || double.IsNaN(afr[i]) || double.IsNaN(tgt[i]) || double.IsNaN(clt[i]) || double.IsNaN(t[i])) continue;
            double c = celsius ? clt[i] : (clt[i] - 32) / 1.8;
            list.Add(new(t[i], rpm[i], load[i], afr[i], tgt[i], c,
                !double.IsNaN(tps[i]) ? tps[i] : 0,
                ego != null && !double.IsNaN(ego[i]) ? ego[i] : null,
                wue != null && !double.IsNaN(wue[i]) ? wue[i] : null,
                acc != null && !double.IsNaN(acc[i]) ? acc[i] : null,
                gam != null && !double.IsNaN(gam[i]) ? gam[i] : null,
                duty != null && !double.IsNaN(duty[i]) ? duty[i] : null));
        }
        return list;
    }

    public static VeTuneResult Analyze(TuneTable ve, IReadOnlyList<AnalyzeSampleEx> samples, VeTuneOptions? o = null)
    {
        o ??= new();
        int R = ve.Rows, C = ve.Cols;
        var w = new double[R * C]; var sr = new double[R * C]; var sr2 = new double[R * C];
        var hits = new int[R * C]; var occ = new double[R * C];
        var rej = new Dictionary<string, int>(StringComparer.Ordinal);
        int used = 0;
        void Rej(string k) => rej[k] = rej.GetValueOrDefault(k) + 1;

        int j = 0;
        for (int i = 0; i < samples.Count; i++)
        {
            var s = samples[i];
            while (j < samples.Count - 1 && samples[j].Time < s.Time + o.LagSeconds) j++;
            if (j < i) j = i;
            var a = samples[j];
            double dt = i > 0 ? s.Time - samples[i - 1].Time : 0.05;
            if (dt <= 0) dt = 0.05;

            if (a.Time - s.Time > o.LagSeconds + 1.0) { Rej("lag gap"); continue; }
            if (s.Rpm < o.MinRpm) { Rej("cranking"); continue; }
            if (s.CoolantC < o.MinCoolantC) { Rej("cold coolant"); continue; }
            if (!(s.Afr >= o.MinAfr && s.Afr <= o.MaxAfr) || !(a.Afr >= o.MinAfr && a.Afr <= o.MaxAfr) || !(a.AfrTarget > 0))
            { Rej(s.Afr > o.MaxAfr || a.Afr > o.MaxAfr ? "fuel cut" : "implausible AFR"); continue; }
            if (s.WarmupEnrich is { } wu && wu > 100 + o.EnrichmentActive) { Rej("WUE enrichment active"); continue; }
            if (s.AccelEnrich is { } ac && ac > o.EnrichmentActive) { Rej("accel enrichment active"); continue; }
            if (s.GammaEnrich is { } ga && Math.Abs(ga - 100) > o.EnrichmentActive && ga > 0) { Rej("ASE enrichment active"); continue; }
            if (s.Duty is { } du && du >= o.MaxDutyPercent) { Rej("high injector duty"); continue; }
            if (o.UseEgoCorrection && s.EgoCorPct is { } eg && Math.Abs(eg) >= o.EgoSaturatedPct) { Rej("EGO saturated"); continue; }
            if (i > 0)
            {
                if (Math.Abs(s.Tps - samples[i - 1].Tps) / dt > o.MaxTpsRatePerSec || Math.Abs(s.Rpm - samples[i - 1].Rpm) / dt > o.MaxRpmRatePerSec)
                { Rej("transient TPS/RPM"); continue; }
            }
            double ratio = a.Afr / a.AfrTarget;
            if (o.UseEgoCorrection && s.EgoCorPct is { } ego) ratio *= 1 + ego / 100;
            if (Math.Abs(ratio - 1) > o.MaxRatioError) { Rej("implausible AFR"); continue; }

            var p = ve.Locate(s.Rpm, s.Load);
            for (int dr = 0; dr <= 1; dr++) for (int dc = 0; dc <= 1; dc++)
            {
                int r = p.Row + dr, c = p.Col + dc; if (r >= R || c >= C) continue;
                double wt = (dr == 0 ? 1 - p.FracY : p.FracY) * (dc == 0 ? 1 - p.FracX : p.FracX);
                if (wt <= 0) continue;
                int k = r * C + c; w[k] += wt; sr[k] += wt * ratio; sr2[k] += wt * ratio * ratio; hits[k]++; occ[k] += dt * wt;
            }
            used++;
        }

        var cells = new List<CellEvidence>();
        for (int r = 0; r < R; r++) for (int c = 0; c < C; c++)
        {
            int k = r * C + c; if (w[k] < o.MinWeight || occ[k] < o.MinOccupancySeconds) continue;
            double mean = sr[k] / w[k], sd = Math.Sqrt(Math.Max(0, sr2[k] / w[k] - mean * mean));
            double neighbour = NeighbourDelta(ve, r, c, mean);
            double cur = ve[r, c], cap = o.MaxChangePercent / 100;
            double prop = cur * Math.Clamp(mean, 1 - cap, 1 + cap);
            if (ve.Min is { } lo) prop = Math.Max(prop, lo);
            if (ve.Max is { } hi) prop = Math.Min(prop, hi);
            prop = Math.Round(prop, ve.Digits, MidpointRounding.AwayFromZero);
            var conf = Grade(w[k], occ[k], sd, neighbour);
            cells.Add(new(r, c, cur, prop, w[k], mean, sd, conf, hits[k], occ[k], neighbour));
        }
        return new(cells, used, samples.Count, rej, []);
    }

    public static VeTuneResult AnalyzeLogs(TuneTable ve, IEnumerable<(LogData Log, EcuDefinition Def, bool Celsius)> logs, VeTuneOptions? o = null)
    {
        var all = new List<AnalyzeSampleEx>();
        var missing = new List<string>();
        foreach (var (log, def, c) in logs)
        {
            var miss = MissingColumns(log, def);
            if (miss.Count > 0) { missing.AddRange(miss); continue; }
            all.AddRange(SamplesFrom(log, def, c));
        }
        if (all.Count == 0 && missing.Count > 0)
            throw new InvalidDataException("Log is missing required columns: " + string.Join(", ", missing.Distinct()) + ".");
        var r = Analyze(ve, all, o);
        return r with { MissingColumns = missing.Distinct().ToList() };
    }

    public static int ApplyAccepted(TableEditor ed, IEnumerable<CellEvidence> accepted)
    {
        int n = 0;
        foreach (var s in accepted.Where(s => s.Proposed != s.Current)) { ed.Set(CellRange.One(s.Row, s.Col), s.Proposed); n++; }
        return n;
    }

    /// <summary>Optional neighbour blend of accepted proposals. Separate from analysis so the user must trigger it.</summary>
    public static IReadOnlyList<CellEvidence> SmoothProposals(TuneTable ve, IReadOnlyList<CellEvidence> cells)
    {
        var map = cells.ToDictionary(c => (c.Row, c.Col));
        var next = new List<CellEvidence>(cells.Count);
        foreach (var s in cells)
        {
            double sum = s.Proposed, n = 1;
            for (int dr = -1; dr <= 1; dr++) for (int dc = -1; dc <= 1; dc++)
            {
                if (dr == 0 && dc == 0) continue;
                if (map.TryGetValue((s.Row + dr, s.Col + dc), out var nb)) { sum += nb.Proposed; n++; }
            }
            double prop = Math.Round(sum / n, ve.Digits, MidpointRounding.AwayFromZero);
            if (ve.Min is { } lo) prop = Math.Max(prop, lo);
            if (ve.Max is { } hi) prop = Math.Min(prop, hi);
            next.Add(s with { Proposed = prop });
        }
        return next;
    }

    static Confidence Grade(double weight, double occ, double sd, double neighbour)
    {
        if (weight >= 10 && occ >= 1.5 && sd < 0.05 && neighbour < 0.06) return Confidence.High;
        if (weight >= 6 && occ >= 0.8 && sd < 0.08 && neighbour < 0.10) return Confidence.Medium;
        return Confidence.Low;
    }

    static double NeighbourDelta(TuneTable ve, int r, int c, double mean)
    {
        // Compare this cell's suggested ratio with neighbouring VE slope as a weak consistency hint.
        double cur = ve[r, c]; if (cur <= 0) return 0;
        double acc = 0; int n = 0;
        for (int dr = -1; dr <= 1; dr++) for (int dc = -1; dc <= 1; dc++)
        {
            int rr = r + dr, cc = c + dc;
            if ((dr == 0 && dc == 0) || rr < 0 || cc < 0 || rr >= ve.Rows || cc >= ve.Cols) continue;
            acc += Math.Abs(ve[rr, cc] / cur - 1); n++;
        }
        return n == 0 ? 0 : acc / n + Math.Abs(mean - 1) * 0; // neighbour VE roughness; ratio disagreement handled by sd
    }
}

public readonly record struct AnalyzeSampleEx(
    double Time, double Rpm, double Load, double Afr, double AfrTarget, double CoolantC, double Tps, double? EgoCorPct,
    double? WarmupEnrich, double? AccelEnrich, double? GammaEnrich, double? Duty);
