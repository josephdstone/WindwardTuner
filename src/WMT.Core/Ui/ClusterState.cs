using System.Globalization;
using WMT.Core.Ini;

namespace WMT.Core.Ui;

public sealed record ClusterAlert(string Word, Severity Severity, string? Detail = null);

public sealed record ShiftLightState(int Lit, int Segments, string? Word, Severity Severity, double Rpm, double StartRpm, double Redline);

public readonly record struct TracePoint(double Time, float RpmNorm, float AfrErrorNorm);

/// <summary>Motorsport cluster snapshot: classic dashboard tiles plus extra gauges, shift lights, alerts and timestamped traces.</summary>
public sealed record ClusterState(
    DashboardState Dash,
    IReadOnlyList<GaugeTile> Slots,
    GaugeTile Oil, GaugeTile Fuel, GaugeTile Knock, GaugeTile Mat, GaugeTile Duty, GaugeTile Gear,
    ShiftLightState Shift,
    IReadOnlyList<ClusterAlert> Alerts,
    IReadOnlyList<TracePoint> Trace,
    double? LiveRpm, double? LiveLoad,
    string Summary)
{
    public static ClusterState From(
        Func<string, double?> get,
        DashboardOptions o,
        LinkBadge link,
        IReadOnlyList<ValidationIssue>? issues = null,
        SampleHistory? hist = null,
        ClusterTrace? trace = null,
        double sampleTime = 0)
    {
        var dash = DashboardState.From(get, o, link, hist);
        var inv = CultureInfo.InvariantCulture;
        const string None = "—";
        double? rpm = get("rpm"), afr = get("afr1"), tgt = get("afrtgt1"), load = get("fuelload") ?? get("map");
        double? oil = get("oilPressure") ?? get("oilpress"), fuel = get("fuelPressure") ?? get("fuelpress");
        double? knock = get("knk_rtd") ?? get("knock"), mat = get("mat"), duty = get("dutyCycle1");
        double? gear = get("gear"), vss = get("vss1"), lambda = get("lambda1");
        bool running = (rpm ?? 0) > 400;

        GaugeTile Make(string key, string label, double? v, string unit, string fmt, double lo, double hi, Severity sev, string? badge)
            => new(key, label, v is { } d ? d.ToString(fmt, inv) : None, unit, v is { } n ? Math.Clamp((n - lo) / (hi - lo), 0, 1) : 0,
                sev, v is null ? "NO DATA" : badge, null, hist?.Snapshot(key) ?? []);

        var oilSev = oil is null ? Severity.Normal : running && oil < 100 ? Severity.Danger : running && oil < 150 ? Severity.Warn : Severity.Normal;
        var oilT = Make("oil", "OIL PRESS", oil, "kPa", "0", 0, 700, oilSev, oilSev == Severity.Danger ? "LOW OIL" : oilSev == Severity.Warn ? "LOW OIL" : null);
        if (oil is { } ov && hist != null) hist.Push("oil", ov / 700);

        var fuelSev = fuel is null ? Severity.Normal : running && fuel < 200 ? Severity.Danger : running && fuel < 250 ? Severity.Warn : Severity.Normal;
        var fuelT = Make("fuelp", "FUEL PRESS", fuel, "kPa", "0", 0, 600, fuelSev, fuelSev != Severity.Normal ? "LOW FUEL" : null);
        if (fuel is { } fv && hist != null) hist.Push("fuelp", fv / 600);

        var knSev = knock is null ? Severity.Normal : knock >= 4 ? Severity.Danger : knock >= 1 ? Severity.Warn : Severity.Normal;
        var knT = Make("knock", "KNOCK RETARD", knock, "°", "0.0", 0, 10, knSev, knSev != Severity.Normal ? "KNOCK" : null);

        double? matC = mat is { } mv ? (o.Celsius ? mv : (mv - 32) * 5 / 9) : null;
        var matSev = matC is null ? Severity.Normal : matC >= 70 ? Severity.Warn : Severity.Normal;
        var matT = Make("mat", "MAT", mat, o.Celsius ? "°C" : "°F", "0", 0, 80, matSev, matSev == Severity.Warn ? "HOT" : null);

        var dutySev = duty is null ? Severity.Normal : duty >= 90 ? Severity.Danger : duty >= 80 ? Severity.Warn : Severity.Normal;
        var dutyT = Make("duty", "INJ DUTY", duty, "%", "0", 0, 100, dutySev, dutySev != Severity.Normal ? "DUTY" : null);

        string gearVal = gear is { } g ? g.ToString("0", inv) : vss is { } s ? s.ToString("0", inv) : None;
        var gearT = new GaugeTile("gear", gear is null && vss is not null ? "SPEED" : "GEAR", gearVal, gear is null && vss is not null ? "kph" : "",
            0, Severity.Normal, gear is null && vss is null ? "NO DATA" : null, null, []);

        var catalog = new Dictionary<string, GaugeTile>(StringComparer.OrdinalIgnoreCase)
        {
            ["map"] = dash.Map, ["coolant"] = dash.Clt, ["batteryVoltage"] = dash.Batt, ["batt"] = dash.Batt,
            ["oilPressure"] = oilT, ["fuelPressure"] = fuelT, ["knk_rtd"] = knT, ["mat"] = matT,
            ["dutyCycle1"] = dutyT, ["gear"] = gearT, ["vss1"] = gearT, ["tps"] = dash.Tps, ["advance"] = dash.Adv, ["pulseWidth1"] = dash.Pw
        };
        var slots = (o.Slots is { Count: > 0 } ? o.Slots : ["map", "coolant", "oilPressure", "fuelPressure", "mat", "batteryVoltage"])
            .Take(6).Select(k => catalog.TryGetValue(k, out var t) ? t : Make(k, k.ToUpperInvariant(), get(k), "", "0.0", 0, 1, Severity.Normal, null)).ToList();
        while (slots.Count < 4) slots.Add(Make("empty" + slots.Count, "—", null, "", "0", 0, 1, Severity.Normal, "NO DATA"));

        int segs = 16;
        double start = o.ShiftStartRpm > 0 && o.ShiftStartRpm < o.Redline ? o.ShiftStartRpm : o.Redline - 800;
        int lit = 0; string? shiftWord = null; var shiftSev = Severity.Normal;
        if (rpm is { } r)
        {
            if (r >= o.Redline) { lit = segs; shiftWord = "REDLINE"; shiftSev = Severity.Danger; }
            else if (r >= start)
            {
                lit = Math.Clamp((int)Math.Ceiling((r - start) / Math.Max(1, o.Redline - start) * segs), 1, segs);
                shiftWord = "SHIFT"; shiftSev = Severity.Warn;
            }
        }

        var alerts = new List<ClusterAlert>();
        if (link.Kind is LinkKind.Reconnecting) alerts.Add(new("LINK LOST / RECONNECTING", Severity.Warn));
        else if (link.Kind is LinkKind.Offline && dash.Rpm.HasData == false && link.Text != "OFFLINE") alerts.Add(new("LINK LOST / RECONNECTING", Severity.Warn));
        if (dash.Rpm.Badge == "REDLINE") alerts.Add(new("REDLINE", Severity.Danger));
        else if (dash.Rpm.Badge == "SHIFT") alerts.Add(new("SHIFT", Severity.Warn));
        if (dash.Afr.Badge == "LEAN") alerts.Add(new("LEAN", dash.Afr.Severity));
        if (dash.Clt.Badge is "HOT" or "OVERHEAT") alerts.Add(new("HOT", dash.Clt.Severity));
        if (oilT.Badge == "LOW OIL") alerts.Add(new("LOW OIL", oilT.Severity));
        if (fuelT.Badge == "LOW FUEL") alerts.Add(new("LOW FUEL", fuelT.Severity));
        if (knT.Badge == "KNOCK") alerts.Add(new("KNOCK", knT.Severity));
        if (dash.Batt.Badge is "LOW" or "HIGH") alerts.Add(new("VOLT", dash.Batt.Severity, dash.Batt.Badge));
        if (issues is { Count: > 0 }) alerts.Add(new("SENSOR", Severity.Warn, issues[0].Channel + ": " + issues[0].Message));
        if (link.Kind == LinkKind.Demo) alerts.Insert(0, new("DEMO · SIMULATED", Severity.Warn));

        if (trace != null && rpm is { } rr)
        {
            double err = afr is { } aa && tgt is { } tt ? aa - tt : 0;
            trace.Push(sampleTime, (float)Math.Clamp(rr / o.RpmMax, 0, 1), (float)Math.Clamp((err + 3) / 6, 0, 1));
        }

        string summary = dash.Summary + (alerts.Count > 0 ? " Alerts: " + string.Join(", ", alerts.Select(a => a.Word)) + "." : "");
        _ = lambda; _ = o.ShowLambda;
        return new(dash, slots, oilT, fuelT, knT, matT, dutyT, gearT,
            new(lit, segs, shiftWord, shiftSev, rpm ?? 0, start, o.Redline),
            alerts, trace?.Snapshot(30) ?? [], rpm, load, summary);
    }
}

/// <summary>Timestamped RPM and AFR-error samples. Independent of UI redraw throttle so landscape traces stay continuous.</summary>
public sealed class ClusterTrace(int capacity = 1800)
{
    readonly TracePoint[] _buf = new TracePoint[capacity];
    readonly object _gate = new();
    int _head, _count;

    public void Push(double time, float rpmNorm, float afrErrorNorm)
    {
        lock (_gate)
        {
            _buf[_head] = new(time, rpmNorm, afrErrorNorm);
            _head = (_head + 1) % capacity;
            if (_count < capacity) _count++;
        }
    }

    public void Clear() { lock (_gate) { _head = 0; _count = 0; } }

    public TracePoint[] Snapshot(double windowSeconds)
    {
        lock (_gate)
        {
            if (_count == 0) return [];
            int start = (_head - _count + capacity) % capacity;
            double tEnd = _buf[(_head - 1 + capacity) % capacity].Time;
            var list = new List<TracePoint>(_count);
            for (int i = 0; i < _count; i++)
            {
                var p = _buf[(start + i) % capacity];
                if (tEnd - p.Time <= windowSeconds) list.Add(p);
            }
            return list.ToArray();
        }
    }
}
