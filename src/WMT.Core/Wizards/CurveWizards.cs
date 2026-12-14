using System.Globalization;
using WMT.Core.Settings;
using WMT.Core.Vehicles;

namespace WMT.Core.Wizards;

/// <summary>
/// Warm-up enrichment: a smooth curve from the richness you choose at the coldest point down to 100 % at the temperature where the engine
/// counts as warm. Uses the tune's own temperature points, so only the percentages change. A starting shape to refine from logs, not a measured one.
/// </summary>
public sealed class WarmupWizard : IWizard
{
    public string Id => "warmup";
    public string Title => "Warm-up enrichment";
    public string Summary => "Shape the extra fuel while the engine warms: richness when cold and the temperature where it ends.";
    static readonly string[] Shapes = ["Even taper", "Hold richer for longer", "Taper off sooner"];

    public IReadOnlyList<WizardQuestion> Questions(VehicleProfile v, SettingsEditor tune)
    {
        var w = tune.GetArray("wueBins"); var t = tune.GetArray("tempTable");
        double peak = w is { Length: > 0 } ? w[0] : 150;
        double warm = t != null && w != null && t.Length == w.Length ? t[Math.Max(0, Array.FindIndex(w, x => x <= 100.0001))] : 160;
        var u = tune.Units("tempTable"); u = u.Length > 0 ? " (" + u + ")" : "";
        return
        [
            new("peak", "Enrichment at the coldest point (%)", QuestionKind.Number, F(peak), null, "100 means none. Cold gasoline engines often want 150 to 250."),
            new("warm", "Fully warm at coolant temperature" + u, QuestionKind.Number, F(warm), null, "The temperature where the extra fuel has ended."),
            new("shape", "Shape", QuestionKind.Choice, Shapes[0], Shapes),
        ];
    }

    public WizardPlan Plan(VehicleProfile v, IReadOnlyDictionary<string, string> a, SettingsEditor tune)
    {
        double peak = WizardCatalog.Num(a, "peak", "Enrichment at the coldest point"), warm = WizardCatalog.Num(a, "warm", "Fully warm temperature");
        var shape = a.GetValueOrDefault("shape") ?? Shapes[0]; if (!Shapes.Contains(shape)) throw new ArgumentException("Choose a shape.");
        if (peak is < 100 or > 255) throw new ArgumentException("Enrichment at the coldest point: enter 100 to 255 %.");
        var w = tune.GetArray("wueBins"); var t = tune.GetArray("tempTable");
        if (w == null || t == null || w.Length != t.Length || w.Length < 3) return new([], ["wueBins / tempTable (not in this tune, or they do not line up)"], []);
        if (!(warm > t[0])) throw new ArgumentException($"Fully warm temperature must be above the coldest point ({t[0]:0}).");
        double exp = shape switch { "Hold richer for longer" => 0.67, "Taper off sooner" => 1.5, _ => 1.0 };
        var after = new double[w.Length];
        for (int i = 0; i < w.Length; i++)
        {
            double u = Math.Clamp((warm - t[i]) / (warm - t[0]), 0, 1);
            after[i] = Math.Round(100 + (peak - 100) * Math.Pow(u, exp));
        }
        after[^1] = 100;                                                                   // the tune's help: the last (warmest) row MUST be 100 %
        for (int i = 1; i < after.Length; i++) after[i] = Math.Min(after[i], after[i - 1]);   // never richer as it warms up
        var warns = new List<string> { "Only the warm-up percentages change; cranking and after-start enrichment are separate settings.", "This is a starting shape. Check cold starts with a log and adjust." };
        if (t[^1] < warm) warns.Add("The warmest point in the tune's temperature list is below your 'fully warm' value, so the curve never reaches 100 % before the last row.");
        var units = tune.Units("wueBins");
        return new([], [], warns, after.SequenceEqual(w) ? [] : [new ArrayChange("wueBins", "Warm-up enrichment", w, after, $"{peak:0} % at {t[0]:0} falling to 100 % at {warm:0}, {shape.ToLowerInvariant()}", units)]);
    }

    static string F(double d) => d.ToString("0.##", CultureInfo.InvariantCulture);
}

/// <summary>
/// Acceleration enrichment strength: scales the tune's own throttle-rate (or manifold-rate) curve up or down, keeping its shape.
/// Zero points and the deceleration side are left alone. Relative by design: it never invents amounts you have not already got.
/// </summary>
public sealed class AccelWizard : IWizard
{
    public string Id => "accel";
    public string Title => "Accel enrichment strength";
    public string Summary => "Make the accel-pump enrichment stronger or weaker, keeping the shape of your current curve.";
    static readonly string[] Targets = ["Throttle-rate curve", "Manifold-rate curve", "Both"];

    public IReadOnlyList<WizardQuestion> Questions(VehicleProfile v, SettingsEditor tune) =>
    [
        new("pct", "Strength compared with now (%)", QuestionKind.Number, "100", null, "100 keeps it as is, 120 is 20 % stronger, 80 is 20 % weaker. Allowed: 20 to 300."),
        new("which", "Which curve", QuestionKind.Choice, Targets[0], Targets, "Primary fuel set. Check which one your tune uses in Fuel Settings."),
    ];

    public WizardPlan Plan(VehicleProfile v, IReadOnlyDictionary<string, string> a, SettingsEditor tune)
    {
        double pct = WizardCatalog.Num(a, "pct", "Strength"); if (pct is < 20 or > 300) throw new ArgumentException("Strength: enter 20 to 300 %.");
        var which = a.GetValueOrDefault("which") ?? Targets[0]; if (!Targets.Contains(which)) throw new ArgumentException("Choose a curve.");
        double k = pct / 100.0; var changes = new List<ArrayChange>(); var skipped = new List<string>(); var warns = new List<string>();
        void Scale(string name, string label)
        {
            var cur = tune.GetArray(name); if (cur == null) { skipped.Add($"{name} (not in this tune)"); return; }
            var max = tune.MaxOf(name); var after = new double[cur.Length]; bool clipped = false;
            for (int i = 0; i < cur.Length; i++)
            {
                double x = cur[i] > 0 ? cur[i] * k : cur[i];                         // only the enrichment side; decel and zero stay
                if (max is { } m && x > m) { x = m; clipped = true; }
                after[i] = x;
            }
            if (clipped) warns.Add($"{label}: some values hit the maximum allowed ({max:0}) and were limited.");
            if (!after.SequenceEqual(cur)) changes.Add(new(name, label, cur, after, $"Enrichment side scaled to {pct:0} % of its current values", tune.Units(name)));
        }
        if (which != "Manifold-rate curve") Scale("accel_tpsdot_amts", "Throttle-rate enrichment");
        if (which != "Throttle-rate curve") Scale("accel_mapdot_amts", "Manifold-rate enrichment");
        warns.Add("Only the primary fuel set changes, not the second set. Thresholds, timing and cold-engine multipliers are untouched.");
        warns.Add("Check by log: rich spikes right after throttle snaps mean too strong, a lean dip means too weak.");
        return new([], skipped, warns, changes);
    }
}

/// <summary>
/// Cranking fuel and afterstart enrichment (ASE): cold and warm values you choose, blended across the tune's own coolant temperature points
/// with a chosen shape. Primary fuel set only. The temperature points are not changed. The values are a starting point to refine from start logs.
/// </summary>
public sealed class StartupWizard : IWizard
{
    public string Id => "startup";
    public string Title => "Cranking and afterstart";
    public string Summary => "Fuel while cranking and the extra fuel just after the engine fires, cold to warm.";
    static readonly string[] Shapes = ["Even taper", "Hold richer for longer", "Taper off sooner"];
    const string Temps = "temp_table_p5";   // the coolant points the INI uses for these three curves

    public IReadOnlyList<WizardQuestion> Questions(VehicleProfile v, SettingsEditor tune)
    {
        string Cold(string n, double d) => F(tune.GetArray(n) is { Length: > 0 } a ? a[0] : d);
        string Warm(string n, double d) => F(tune.GetArray(n) is { Length: > 0 } a ? a[^1] : d);
        return
        [
            new("crkCold", "Cranking fuel, coldest (%)", QuestionKind.Number, Cold("crankPctTable", 300), null, "Percent of required fuel. Cold engines often want 200 to 400."),
            new("crkWarm", "Cranking fuel, fully warm (%)", QuestionKind.Number, Warm("crankPctTable", 100), null, "Close to 100 when hot."),
            new("aseCold", "Afterstart extra fuel, coldest (%)", QuestionKind.Number, Cold("asePctTable", 40), null, "Typically 5 to 50."),
            new("aseWarm", "Afterstart extra fuel, fully warm (%)", QuestionKind.Number, Warm("asePctTable", 10)),
            new("cntCold", "Afterstart duration, coldest (engine cycles)", QuestionKind.Number, Cold("aseCntTable", 500), null, "How long the extra fuel lasts."),
            new("cntWarm", "Afterstart duration, fully warm (engine cycles)", QuestionKind.Number, Warm("aseCntTable", 200)),
            new("shape", "Shape", QuestionKind.Choice, Shapes[0], Shapes),
        ];
    }

    public WizardPlan Plan(VehicleProfile v, IReadOnlyDictionary<string, string> a, SettingsEditor tune)
    {
        double cc = N(a, "crkCold", "Cranking fuel, coldest"), cw = N(a, "crkWarm", "Cranking fuel, fully warm"), ac = N(a, "aseCold", "Afterstart extra fuel, coldest"),
               aw = N(a, "aseWarm", "Afterstart extra fuel, fully warm"), nc = N(a, "cntCold", "Afterstart duration, coldest"), nw = N(a, "cntWarm", "Afterstart duration, fully warm");
        var shape = a.GetValueOrDefault("shape") ?? Shapes[0]; if (!Shapes.Contains(shape)) throw new ArgumentException("Choose a shape.");
        Range("Cranking fuel", cc, cw, 50, 1000); Range("Afterstart extra fuel", ac, aw, 0, 200); Range("Afterstart duration", nc, nw, 0, 2500);
        var t = tune.GetArray(Temps); var skipped = new List<string>(); var arrays = new List<ArrayChange>(); var warns = new List<string>();
        if (t == null || t.Length < 3) return new([], [$"{Temps} (not in this tune)"], []);
        double exp = shape switch { "Hold richer for longer" => 0.67, "Taper off sooner" => 1.5, _ => 1.0 };
        void Make(string name, string label, double cold, double warm, string what)
        {
            var cur = tune.GetArray(name); if (cur == null || cur.Length != t.Length) { skipped.Add($"{name} (not in this tune, or it does not line up with {Temps})"); return; }
            var after = new double[cur.Length];
            for (int i = 0; i < after.Length; i++)
            {
                double u = (t[i] - t[0]) / (t[^1] - t[0]);                         // 0 coldest .. 1 warmest
                after[i] = Math.Round(warm + (cold - warm) * Math.Pow(1 - u, exp));
            }
            for (int i = 1; i < after.Length; i++) after[i] = Math.Min(after[i], after[i - 1]);   // never more as it warms up
            if (!after.SequenceEqual(cur)) arrays.Add(new(name, label, cur, after, $"{what}: {cold:0} at {t[0]:0} blending to {warm:0} at {t[^1]:0}, {shape.ToLowerInvariant()}", tune.Units(name)));
        }
        Make("crankPctTable", "Cranking fuel", cc, cw, "Percent of required fuel");
        Make("asePctTable", "Afterstart extra fuel", ac, aw, "Extra fuel after the engine fires");
        Make("aseCntTable", "Afterstart duration", nc, nw, "Engine cycles the extra fuel lasts");
        if (cc > 600) warns.Add("Cranking above 600 % floods most engines. Use the flood-clear setting if it happens.");
        if (ac > 100) warns.Add("Afterstart extra fuel above 100 % is unusual. Check it.");
        warns.Add("Primary fuel set only. Priming pulse, cranking taper, cranking RPM and flood clear are not changed.");
        warns.Add("These are starting values. Adjust from a log of cold and hot starts.");
        return new([], skipped, warns, arrays);
    }

    static void Range(string what, double cold, double warm, double lo, double hi)
    {
        if (cold < lo || cold > hi || warm < lo || warm > hi) throw new ArgumentException($"{what}: enter values from {lo:0} to {hi:0}.");
        if (cold < warm) throw new ArgumentException($"{what}: the coldest value should not be lower than the warm one.");
    }
    static double N(IReadOnlyDictionary<string, string> a, string id, string label) => WizardCatalog.Num(a, id, label);
    static string F(double d) => d.ToString("0.##", CultureInfo.InvariantCulture);
}
