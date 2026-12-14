using System.Globalization;
using WMT.Core.Vehicles;

namespace WMT.Core.Tuning;

public sealed record PlannedChange(string Setting, string Before, string After, string Why);
public sealed record StarterPlan(IReadOnlyList<PlannedChange> Changes, IReadOnlyList<string> NotApplicable, IReadOnlyList<string> Warnings);

/// <summary>
/// Applies what the user told us about their car to a BASE tune (read from the ECU, imported, or copied from another project).
/// It changes only a short, named list of settings, shows exactly what it would change first, and never invents a tune from nothing:
/// the thousands of other settings, and every table, stay as the base tune has them.
/// </summary>
public static class StarterTune
{
    public static StarterPlan Plan(TuneFile baseTune, CarSpec car)
    {
        var changes = new List<PlannedChange>(); var na = new List<string>(); var warn = new List<string>();
        var errs = car.Validate(); if (errs.Count > 0) throw new ArgumentException(errs[0]);
        void Opt(string name, string want, string why)
        {
            if (!baseTune.HasSetting(name)) { na.Add($"{name} (not in this tune)"); return; }
            var cur = baseTune.GetSetting(name)!.Trim('"');
            if (cur != want) changes.Add(new(name, cur, want, why));
        }
        void Num(string name, double want, string why)
        {
            if (!baseTune.HasSetting(name)) { na.Add($"{name} (not in this tune)"); return; }
            if (!double.TryParse(baseTune.GetSetting(name), NumberStyles.Float, CultureInfo.InvariantCulture, out var cur)) { na.Add($"{name} (not a number)"); return; }
            if (Math.Abs(cur - want) > 1e-6) changes.Add(new(name, cur.ToString("0.0#####", CultureInfo.InvariantCulture), want.ToString("0.0#####", CultureInfo.InvariantCulture), why));
        }
        Opt("nCylinders", car.Cylinders.ToString(CultureInfo.InvariantCulture), "Number of cylinders");
        Opt("nInjectors", car.Cylinders.ToString(CultureInfo.InvariantCulture), "One injector per cylinder assumed");
        Opt("twoStroke", "Four-stroke", "Four-stroke engine");
        Opt("engineType", car.OddFire ? "Odd fire" : "Even fire", "Firing order spacing");
        Num("stoich", car.FuelProps.Stoich, $"Stoichiometric AFR for {car.Fuel}");
        double req = car.RequiredFuelMs();
        if (req is <= 0 or > 65.5) warn.Add($"Calculated required fuel {req:0.###} ms is outside what the ECU can store; check engine and injector sizes.");
        else Num("reqFuel", req, $"{car.DisplacementLiters:0.0##} L, {car.Cylinders} cyl, {car.InjectorCcPerMin:0} cc/min, {car.Fuel}");
        if (car.Aspiration != Aspiration.Naturally) warn.Add("Boosted engines need their boost, fuel-pressure and spark settings checked by hand; only the basics above are filled in.");
        warn.Add("Everything else, including all tables, is whatever the base tune had. Verify the whole tune before starting the engine.");
        return new(changes, na, warn);
    }

    /// <summary>Apply a plan to the in-memory tune. Save with <see cref="TuneFile.SaveAs"/> (always a new file).</summary>
    public static void Apply(TuneFile tune, StarterPlan plan)
    {
        foreach (var c in plan.Changes)
        {
            if (double.TryParse(c.After, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && !tune.GetSetting(c.Setting)!.StartsWith('"')) tune.SetScalar(c.Setting, d);
            else tune.SetOption(c.Setting, c.After);
        }
    }
}
