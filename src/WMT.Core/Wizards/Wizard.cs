using WMT.Core.Settings;
using WMT.Core.Tuning;
using WMT.Core.Vehicles;

namespace WMT.Core.Wizards;

public enum QuestionKind { Number, Choice }
public sealed record WizardQuestion(string Id, string Label, QuestionKind Kind, string Default, IReadOnlyList<string>? Choices = null, string? Hint = null);
/// <summary>A whole list setting (e.g. a warm-up curve) replaced by new values of the same length.</summary>
public sealed record ArrayChange(string Name, string Label, double[] Before, double[] After, string Why, string Units);
public sealed record WizardPlan(IReadOnlyList<PlannedChange> Changes, IReadOnlyList<string> Skipped, IReadOnlyList<string> Warnings, IReadOnlyList<ArrayChange>? ArrayChanges = null)
{
    public IReadOnlyList<ArrayChange> Arrays => ArrayChanges ?? [];
    public bool IsEmpty => Changes.Count == 0 && Arrays.Count == 0;
}
public sealed record WizardOutcome(int Applied, IReadOnlyList<string> Errors);

/// <summary>
/// A guided way to change a short, named list of settings from a few plain-language answers. A wizard only PLANS: it shows each
/// before → after with the reason, and changes nothing until the user applies it to the unsaved working copy (which can be undone and is
/// saved only as a new tune version). Wizards never touch tables and never send anything to the ECU.
/// </summary>
public interface IWizard
{
    string Id { get; }
    string Title { get; }
    string Summary { get; }
    IReadOnlyList<WizardQuestion> Questions(VehicleProfile v, SettingsEditor tune);
    /// <exception cref="ArgumentException">An answer is missing or not usable; the message says which.</exception>
    WizardPlan Plan(VehicleProfile v, IReadOnlyDictionary<string, string> answers, SettingsEditor tune);
}

public static class WizardCatalog
{
    public static IReadOnlyList<IWizard> All { get; } = [new EngineBasicsWizard(), new RevLimiterWizard(), new WarmupWizard(), new AccelWizard(), new StartupWizard()];

    public static WizardOutcome Apply(WizardPlan plan, SettingsEditor ed)
    {
        int n = 0; var errs = new List<string>();
        foreach (var c in plan.Changes) { var r = ed.Set(c.Setting, c.After); if (r.Ok) n++; else errs.Add($"{c.Setting}: {r.Error}"); }
        foreach (var c in plan.Arrays) { var r = ed.SetArray(c.Name, c.After); if (r.Ok) n++; else errs.Add($"{c.Label}: {r.Error}"); }
        return new(n, errs);
    }

    internal static double Num(IReadOnlyDictionary<string, string> a, string id, string label)
        => a.TryGetValue(id, out var s) && double.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) && double.IsFinite(d)
            ? d : throw new ArgumentException($"{label}: enter a number.");
}

/// <summary>Cylinders, engine size, injectors and fuel → the basic fuel settings (same logic as a new project's starting tune).</summary>
public sealed class EngineBasicsWizard : IWizard
{
    public string Id => "engine-basics";
    public string Title => "Engine basics";
    public string Summary => "Cylinders, injector count, stoich and required fuel from your engine, injectors and fuel.";

    static readonly string[] Fuels = ["Gasoline", "E10", "E85"];
    static readonly string[] Asp = ["Naturally aspirated", "Turbocharged", "Supercharged"];

    public IReadOnlyList<WizardQuestion> Questions(VehicleProfile v, SettingsEditor tune) =>
    [
        new("cyl", "Cylinders", QuestionKind.Number, v.Car.Cylinders.ToString()),
        new("liters", "Engine size (L)", QuestionKind.Number, v.Car.DisplacementLiters.ToString(System.Globalization.CultureInfo.InvariantCulture)),
        new("cc", "Injector size (cc/min)", QuestionKind.Number, v.Car.InjectorCcPerMin.ToString(System.Globalization.CultureInfo.InvariantCulture), null, "From the injector's data sheet, at your fuel pressure."),
        new("fuel", "Fuel", QuestionKind.Choice, Fuels[(int)v.Car.Fuel], Fuels),
        new("asp", "Aspiration", QuestionKind.Choice, Asp[(int)v.Car.Aspiration], Asp),
        new("odd", "Odd-fire engine", QuestionKind.Choice, v.Car.OddFire ? "Yes" : "No", ["No", "Yes"]),
    ];

    public WizardPlan Plan(VehicleProfile v, IReadOnlyDictionary<string, string> a, SettingsEditor tune)
    {
        var car = v.Car with
        {
            Cylinders = (int)WizardCatalog.Num(a, "cyl", "Cylinders"), DisplacementLiters = WizardCatalog.Num(a, "liters", "Engine size"), InjectorCcPerMin = WizardCatalog.Num(a, "cc", "Injector size"),
            Fuel = (FuelType)Math.Max(0, Array.IndexOf(Fuels, a.GetValueOrDefault("fuel"))), Aspiration = (Aspiration)Math.Max(0, Array.IndexOf(Asp, a.GetValueOrDefault("asp"))),
            OddFire = a.GetValueOrDefault("odd") == "Yes",
        };
        var p = StarterTune.Plan(tune.Tune, car);
        // StarterTune reads the loaded file; if earlier unsaved edits already changed a setting, compare with what the user currently sees.
        var changes = p.Changes.Select(c => tune.Get(c.Setting) is { } cur ? c with { Before = cur } : c).Where(c => c.Before != c.After).ToList();
        return new(changes, p.NotApplicable, p.Warnings);
    }
}

/// <summary>Hard rev limit and how it is enforced. Sets the limit and the limiter type; leaves every other limiter setting as it is.</summary>
public sealed class RevLimiterWizard : IWizard
{
    public string Id => "rev-limiter";
    public string Title => "Rev limiter";
    public string Summary => "Set the hard rev limit and choose fuel cut, spark cut or progressive retard.";
    static readonly string[] Methods = ["Fuel cut", "Progressive spark retard + fuel cut", "Spark cut"];

    public IReadOnlyList<WizardQuestion> Questions(VehicleProfile v, SettingsEditor tune) =>
    [
        new("limit", "Hard rev limit (RPM)", QuestionKind.Number, v.Redline.ToString(System.Globalization.CultureInfo.InvariantCulture), null, "Never above what your engine is built for."),
        new("method", "How to limit", QuestionKind.Choice, Methods[0], Methods, "Fuel cut is the simplest and the kindest to the exhaust."),
    ];

    public WizardPlan Plan(VehicleProfile v, IReadOnlyDictionary<string, string> a, SettingsEditor tune)
    {
        double limit = WizardCatalog.Num(a, "limit", "Hard rev limit");
        if (limit is < 1000 or > 20000) throw new ArgumentException("Hard rev limit: enter a value between 1000 and 20000 RPM.");
        var method = a.GetValueOrDefault("method") ?? Methods[0]; if (!Methods.Contains(method)) throw new ArgumentException("Choose how to limit.");
        var changes = new List<PlannedChange>(); var skipped = new List<string>(); var warn = new List<string>();
        void Set(string name, string want, string why)
        {
            var cur = tune.Get(name); if (cur == null) { skipped.Add($"{name} (not in this tune)"); return; }
            if (cur != want) changes.Add(new(name, cur, want, why));
        }
        Set("RevLimNormal2", limit.ToString("0", System.Globalization.CultureInfo.InvariantCulture), "Hard rev limit");
        var (retard, spk, fuel) = method switch { "Fuel cut" => ("Off", "Off", "On"), "Spark cut" => ("Off", "On", "Off"), _ => ("Progressive retard", "Off", "On") };
        Set("RevLimOption_retard", retard, "Spark retard limiting"); Set("RevLimOption_spkcut", spk, "Spark cut limiting"); Set("RevLimOption_fuelcut", fuel, "Fuel cut limiting");
        if (method == "Spark cut") warn.Add("Spark cut can damage a catalytic converter and is loud. The tune's own help warns about this.");
        if (limit > v.Redline + 300) warn.Add($"This is above the redline set for this project ({v.Redline:0} RPM). Check your engine can take it.");
        if (limit < v.Redline - 300) warn.Add($"This is below the redline set for this project ({v.Redline:0} RPM), so you will not reach it.");
        warn.Add("Only these limiter settings change. Coolant-based limits and launch or flat-shift limits stay as they are.");
        return new(changes, skipped, warn);
    }
}
