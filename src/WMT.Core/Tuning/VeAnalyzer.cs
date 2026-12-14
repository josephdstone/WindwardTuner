using WMT.Core.Ini;

namespace WMT.Core.Tuning;

public readonly record struct AnalyzeSample(double Time, double Rpm, double Load, double Afr, double AfrTarget, double CoolantC, double Tps, double? EgoCorPct);

public sealed record VeOptions
{
    public double MinRpm { get; init; } = 600;
    public double MinCoolantC { get; init; } = 70;
    public double MinAfr { get; init; } = 9;
    public double MaxAfr { get; init; } = 20;
    /// <summary>Wideband lag: the AFR seen at t+Lag describes the mixture burned at t.</summary>
    public double LagSeconds { get; init; } = 0.2;
    /// <summary>Transient filters: skip while throttle or RPM are changing faster than this (accel enrichment, sensor lag).</summary>
    public double MaxTpsRatePerSec { get; init; } = 25;
    public double MaxRpmRatePerSec { get; init; } = 1500;
    public double MaxRatioError { get; init; } = 0.35;
    /// <summary>Cells need at least this much weighted evidence before they get a suggestion.</summary>
    public double MinWeight { get; init; } = 3;
    /// <summary>No single analysis moves a cell more than this percent of its current value.</summary>
    public double MaxChangePercent { get; init; } = 15;
    /// <summary>If the log has EGO correction, add it back so closed-loop trim doesn't hide a VE error.</summary>
    public bool UseEgoCorrection { get; init; } = true;
}

public enum Confidence { None, Low, Medium, High }

public sealed record CellSuggestion(int Row, int Col, double Current, double Proposed, double Weight, double MeanRatio, double StdDev, Confidence Confidence);

public sealed record VeAnalysis(IReadOnlyList<CellSuggestion> Suggestions, int Used, int Total, IReadOnlyDictionary<string, int> Rejected);

/// <summary>
/// Offline VE analysis: for each steady, warm sample compare measured AFR with the target, and spread the ratio over the four
/// surrounding cells. New VE = old VE × (measured / target): lean (measured above target) asks for more fuel.
/// It only PROPOSES; nothing changes until the user applies suggestions to an editor, and nothing reaches the ECU.
/// </summary>
public static class VeAnalyzer
{
    public static VeAnalysis Analyze(TuneTable ve, IReadOnlyList<AnalyzeSample> samples, VeOptions? o = null)
    {
        o ??= new();
        int R = ve.Rows, C = ve.Cols;
        var w = new double[R * C]; var sr = new double[R * C]; var sr2 = new double[R * C];
        var rej = new Dictionary<string, int>(); int used = 0;
        void Rej(string k) => rej[k] = rej.GetValueOrDefault(k) + 1;

        int j = 0;
        for (int i = 0; i < samples.Count; i++)
        {
            var s = samples[i];
            while (j < samples.Count - 1 && samples[j].Time < s.Time + o.LagSeconds) j++;
            if (j < i) j = i;
            var a = samples[j];                                      // lagged AFR reading
            if (a.Time - s.Time > o.LagSeconds + 1.0) { Rej("no lagged reading"); continue; }
            if (s.Rpm < o.MinRpm) { Rej("rpm too low"); continue; }
            if (s.CoolantC < o.MinCoolantC) { Rej("engine cold"); continue; }
            if (!(a.Afr >= o.MinAfr && a.Afr <= o.MaxAfr) || !(a.AfrTarget > 0)) { Rej("afr implausible / fuel cut"); continue; }
            if (i > 0)
            {
                double dt = s.Time - samples[i - 1].Time;
                if (dt > 0 && (Math.Abs(s.Tps - samples[i - 1].Tps) / dt > o.MaxTpsRatePerSec || Math.Abs(s.Rpm - samples[i - 1].Rpm) / dt > o.MaxRpmRatePerSec)) { Rej("transient"); continue; }
            }
            double ratio = a.Afr / a.AfrTarget;
            if (o.UseEgoCorrection && s.EgoCorPct is { } ego) ratio *= 1 + ego / 100;
            if (Math.Abs(ratio - 1) > o.MaxRatioError) { Rej("error too large (sensor or fuel problem?)"); continue; }

            var p = ve.Locate(s.Rpm, s.Load);
            for (int dr = 0; dr <= 1; dr++) for (int dc = 0; dc <= 1; dc++)
            {
                int r = p.Row + dr, c = p.Col + dc; if (r >= R || c >= C) continue;
                double wt = (dr == 0 ? 1 - p.FracY : p.FracY) * (dc == 0 ? 1 - p.FracX : p.FracX);
                if (wt <= 0) continue;
                int k = r * C + c; w[k] += wt; sr[k] += wt * ratio; sr2[k] += wt * ratio * ratio;
            }
            used++;
        }

        var list = new List<CellSuggestion>();
        for (int r = 0; r < R; r++) for (int c = 0; c < C; c++)
        {
            int k = r * C + c; if (w[k] < o.MinWeight) continue;
            double mean = sr[k] / w[k], sd = Math.Sqrt(Math.Max(0, sr2[k] / w[k] - mean * mean));
            double cur = ve[r, c], cap = o.MaxChangePercent / 100;
            double prop = cur * Math.Clamp(mean, 1 - cap, 1 + cap);
            if (ve.Min is { } lo) prop = Math.Max(prop, lo);
            if (ve.Max is { } hi) prop = Math.Min(prop, hi);
            prop = Math.Round(prop, ve.Digits, MidpointRounding.AwayFromZero);
            var conf = w[k] >= 10 && sd < 0.05 ? Confidence.High : w[k] >= 6 && sd < 0.08 ? Confidence.Medium : Confidence.Low;
            list.Add(new(r, c, cur, prop, w[k], mean, sd, conf));
        }
        return new(list, used, samples.Count, rej);
    }

    /// <summary>Apply suggestions at or above a confidence level to an editor (so they can be undone and reviewed in the diff).</summary>
    public static int Apply(TableEditor ed, VeAnalysis a, Confidence min = Confidence.Medium)
    {
        int n = 0;
        foreach (var s in a.Suggestions.Where(s => s.Confidence >= min && s.Proposed != s.Current)) { ed.Set(CellRange.One(s.Row, s.Col), s.Proposed); n++; }
        return n;
    }

    /// <summary>Turn a loaded log into samples using the INI's channel labels. Throws if a required column is missing.</summary>
    public static List<AnalyzeSample> SamplesFrom(LogData log, EcuDefinition def, bool celsius)
    {
        double[] Need(string ch) => log.ByChannel(def, ch) ?? throw new InvalidDataException($"Log has no '{ch}' column; log with the full channel list to analyse.");
        var t = Need("time"); var rpm = Need("rpm"); var load = Need("fuelload"); var afr = Need("afr1"); var tgt = Need("afrtgt1"); var clt = Need("coolant");
        var tps = log.ByChannel(def, "tps"); var ego = log.ByChannel(def, "egocor1");
        var l = new List<AnalyzeSample>(log.Rows);
        for (int i = 0; i < log.Rows; i++)
        {
            if (double.IsNaN(rpm[i]) || double.IsNaN(load[i]) || double.IsNaN(afr[i]) || double.IsNaN(tgt[i]) || double.IsNaN(clt[i]) || double.IsNaN(t[i])) continue;
            double c = celsius ? clt[i] : (clt[i] - 32) / 1.8;
            l.Add(new(t[i], rpm[i], load[i], afr[i], tgt[i], c, tps != null && !double.IsNaN(tps[i]) ? tps[i] : 0, ego != null && !double.IsNaN(ego[i]) ? ego[i] : null));
        }
        return l;
    }
}
