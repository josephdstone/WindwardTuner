using System.Globalization;

namespace WMT.Core.Ui;

public enum Severity { Normal, Warn, Danger }
public enum LinkKind { Offline, Connecting, Live, Reconnecting, Demo }

/// <summary>One readout: everything a renderer needs, already formatted. Status is never colour-only: <see cref="Badge"/> carries words.</summary>
public sealed record GaugeTile(string Key, string Label, string Value, string Unit, double Norm, Severity Severity,
    string? Badge, double? Deviation, float[] History, string? Caption = null)
{
    public bool HasData => Value != "—";
}

public sealed record DashboardOptions
{
    public double RpmMax { get; init; } = 8000;
    public double Redline { get; init; } = 7200;
    public double MapMaxKpa { get; init; } = 250;
    public bool Celsius { get; init; } = true;
    public double ShiftStartRpm { get; init; } = 6400;
    public bool ShowLambda { get; init; }
    public IReadOnlyList<string> Slots { get; init; } = ["map", "coolant", "oilPressure", "fuelPressure", "mat", "batteryVoltage"];
}

public sealed record LinkBadge(LinkKind Kind, string Text)
{
    public static LinkBadge For(LinkState s, bool demo, string? detail = null) => (s, demo) switch
    {
        (LinkState.Streaming, true) => new(LinkKind.Demo, "DEMO · SIMULATED"),
        (LinkState.Streaming, false) => new(LinkKind.Live, "LIVE"),
        (LinkState.Connecting or LinkState.LoadingConfig, _) => new(LinkKind.Connecting, "CONNECTING"),
        (LinkState.Reconnecting, _) => new(LinkKind.Reconnecting, "RECONNECTING"),
        _ => new(LinkKind.Offline, "OFFLINE")
    };
}

public sealed record DashboardState(GaugeTile Rpm, GaugeTile Afr, GaugeTile Map, GaugeTile Clt, GaugeTile Batt,
    GaugeTile Tps, GaugeTile Adv, GaugeTile Pw, LinkBadge Link, string Summary, DashboardOptions Options)
{
    /// <summary>Build from decoded values. <paramref name="get"/> returns null for anything not decodable (shown as "—", never 0).</summary>
    public static DashboardState From(Func<string, double?> get, DashboardOptions o, LinkBadge link, SampleHistory? hist = null)
    {
        var inv = CultureInfo.InvariantCulture;
        double? rpm = get("rpm"), afr = get("afr1"), tgt = get("afrtgt1"), map = get("map"), baro = get("barometer"),
                clt = get("coolant"), batt = get("batteryVoltage"), tps = get("tps") ?? get("throttle"),
                adv = get("advance"), pw = get("pulseWidth1");
        float[] H(string k, double? v, double lo, double hi)
        {
            if (v is { } d && hist != null) hist.Push(k, (d - lo) / (hi - lo));
            return hist?.Snapshot(k) ?? [];
        }
        static double N(double v, double lo, double hi) => Math.Clamp((v - lo) / (hi - lo), 0, 1);
        const string None = "—";

        // RPM
        var rpmSev = rpm is null ? Severity.Normal : rpm >= o.Redline ? Severity.Danger : rpm >= o.Redline - 500 ? Severity.Warn : Severity.Normal;
        var rpmT = new GaugeTile("rpm", "ENGINE SPEED", rpm is { } r ? r.ToString("0", inv) : None, "RPM", rpm is { } r2 ? N(r2, 0, o.RpmMax) : 0,
            rpmSev, rpmSev == Severity.Danger ? "REDLINE" : rpmSev == Severity.Warn ? "SHIFT" : rpm is null ? "NO DATA" : null, null, H("rpm", rpm, 0, o.RpmMax));

        // AFR (with deviation from the ECU's own target)
        string? afrBadge = null; var afrSev = Severity.Normal; double? dev = null;
        if (afr is { } a)
        {
            if (tgt is { } t && t > 0) dev = a - t;
            bool load = (tps ?? 0) > 40, decel = (tps ?? 100) < 2;
            if (!decel && dev is { } dd)
            {
                if (dd > 1.5 || (load && a > 15.5)) { afrSev = Severity.Danger; afrBadge = "LEAN"; }
                else if (dd > 0.6) { afrSev = Severity.Warn; afrBadge = "LEAN"; }
                else if (dd < -1.5) { afrSev = Severity.Warn; afrBadge = "RICH"; }
                else if (dd < -0.6) { afrBadge = "RICH"; }
                else afrBadge = "ON TARGET";
            }
            else if (decel) afrBadge = "DECEL";
        }
        var afrT = new GaugeTile("afr", "AIR / FUEL", afr is { } af ? af.ToString("0.0", inv) : None, "AFR",
            afr is { } af2 ? N(af2, 10, 18) : 0, afrSev, afr is null ? "NO DATA" : afrBadge, dev, H("afr", afr, 10, 18),
            tgt is { } tg && tg > 0 ? $"TARGET {tg.ToString("0.0", inv)}" : null);

        // MAP (+ boost/vacuum hint)
        string mapUnit = "kPa"; string? mapBadge = null; var mapSev = Severity.Normal;
        if (map is { } m)
        {
            double bar = baro is > 60 and < 120 ? baro.Value : 101.3;   // an unset/implausible baro reading must not inflate boost
            if (m > bar + 3) { mapBadge = $"BOOST {((m - bar) * 0.14504).ToString("0.0", inv)} psi"; }
            if (m > o.MapMaxKpa * 0.92) mapSev = Severity.Warn;
        }
        var mapT = new GaugeTile("map", "MANIFOLD", map is { } mp ? mp.ToString("0", inv) : None, mapUnit, map is { } mp2 ? N(mp2, 0, o.MapMaxKpa) : 0,
            mapSev, map is null ? "NO DATA" : mapBadge, null, H("map", map, 0, o.MapMaxKpa));

        // Coolant (thresholds in C; display in the user's unit)
        double? cC = clt is { } cv ? (o.Celsius ? cv : (cv - 32) * 5 / 9) : null;
        var cltSev = cC is null ? Severity.Normal : cC >= 108 ? Severity.Danger : cC >= 100 ? Severity.Warn : Severity.Normal;
        string? cltBadge = cC is null ? "NO DATA" : cltSev == Severity.Danger ? "OVERHEAT" : cltSev == Severity.Warn ? "HOT" : cC < 60 ? "WARMING" : null;
        var cltT = new GaugeTile("clt", "COOLANT", clt is { } cl ? cl.ToString("0", inv) : None, o.Celsius ? "°C" : "°F", cC is { } c2 ? N(c2, 40, 120) : 0,
            cltSev, cltBadge, null, H("clt", cC, 40, 120));

        // Battery
        bool running = (rpm ?? 0) > 400;
        var battSev = batt is null ? Severity.Normal : running && batt < 11.5 ? Severity.Danger : (running && batt < 12.4) || batt > 15.2 ? Severity.Warn : Severity.Normal;
        var battT = new GaugeTile("batt", "BATTERY", batt is { } b ? b.ToString("0.0", inv) : None, "V", batt is { } b2 ? N(b2, 9, 16) : 0, battSev,
            batt is null ? "NO DATA" : battSev == Severity.Danger ? "LOW" : battSev == Severity.Warn ? (batt > 15.2 ? "HIGH" : "LOW") : null, null, H("batt", batt, 9, 16));

        var tpsT = new GaugeTile("tps", "THROTTLE", tps is { } tp ? tp.ToString("0", inv) : None, "%", tps is { } tp2 ? N(tp2, 0, 100) : 0, Severity.Normal,
            tps is null ? "NO DATA" : null, null, H("tps", tps, 0, 100));
        var advT = new GaugeTile("adv", "SPARK ADVANCE", adv is { } ad ? ad.ToString("0.0", inv) : None, "°", adv is { } ad2 ? N(ad2, -10, 45) : 0, Severity.Normal,
            adv is null ? "NO DATA" : null, null, H("adv", adv, -10, 45));
        var pwT = new GaugeTile("pw", "INJECTOR PW", pw is { } p ? p.ToString("0.00", inv) : None, "ms", pw is { } p2 ? N(p2, 0, 20) : 0, Severity.Normal,
            pw is null ? "NO DATA" : null, null, H("pw", pw, 0, 20));

        return new DashboardState(rpmT, afrT, mapT, cltT, battT, tpsT, advT, pwT, link, Describe(link, rpmT, afrT, mapT, cltT, battT, tpsT), o);
    }

    /// <summary>Plain-language summary for screen readers (the canvas itself is invisible to assistive tech).</summary>
    static string Describe(LinkBadge link, GaugeTile rpm, GaugeTile afr, GaugeTile map, GaugeTile clt, GaugeTile batt, GaugeTile tps)
    {
        string S(GaugeTile t, string name, string unit) => t.HasData ? $"{name} {t.Value} {unit}{(t.Badge is { } b && b != "NO DATA" ? ", " + b.ToLowerInvariant() : "")}." : $"{name} no data.";
        return $"{(link.Kind == LinkKind.Demo ? "Demo mode, simulated data. " : link.Kind == LinkKind.Live ? "" : link.Text.ToLowerInvariant() + ". ")}" +
               S(rpm, "Engine speed", "rpm") + " " + S(afr, "Air fuel ratio", "") + " " + S(map, "Manifold pressure", "kilopascals") + " " +
               S(clt, "Coolant", clt.Unit == "°C" ? "degrees Celsius" : "degrees Fahrenheit") + " " + S(batt, "Battery", "volts") + " " + S(tps, "Throttle", "percent");
    }
}

/// <summary>Fixed-size ring buffers of normalised samples for sparklines. Allocation-free after warm-up apart from the snapshot copy.</summary>
public sealed class SampleHistory(int capacity = 90)
{
    sealed class Ring(int n) { public float[] Buf = new float[n]; public int Head, Count; }
    readonly Dictionary<string, Ring> _r = new();
    readonly object _gate = new();

    public void Push(string key, double normalised)
    {
        lock (_gate)
        {
            if (!_r.TryGetValue(key, out var r)) _r[key] = r = new Ring(capacity);
            r.Buf[r.Head] = (float)Math.Clamp(normalised, 0, 1);
            r.Head = (r.Head + 1) % capacity; if (r.Count < capacity) r.Count++;
        }
    }

    public void Clear() { lock (_gate) _r.Clear(); }

    public float[] Snapshot(string key)
    {
        lock (_gate)
        {
            if (!_r.TryGetValue(key, out var r) || r.Count == 0) return [];
            var o = new float[r.Count]; int start = (r.Head - r.Count + capacity) % capacity;
            for (int i = 0; i < r.Count; i++) o[i] = r.Buf[(start + i) % capacity];
            return o;
        }
    }
}
