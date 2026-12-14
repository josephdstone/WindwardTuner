using WMT.Core.Ini;
using WMT.Core.Settings;
using WMT.Core.Tuning;
using WMT.Core.Vehicles;
using WMT.Core.Wizards;
using Xunit;

namespace WMT.Core.Tests;

public class WizardTests
{
    static (SettingsEditor Ed, string Msq) Make()
    {
        var dir = Directory.CreateTempSubdirectory().FullName; var msq = Path.Combine(dir, "t.msq");
        File.WriteAllText(msq, "<?xml version=\"1.0\"?>\n<msq xmlns=\"http://www.msefi.com/:msq\"><versionInfo signature=\"S\"/><page number=\"0\" size=\"4\">\n" +
            "<constant name=\"RevLimNormal2\" units=\"RPM\" digits=\"0\">7000.0</constant>\n<constant name=\"RevLimOption_retard\">\"Progressive retard\"</constant>\n<constant name=\"RevLimOption_spkcut\">\"Off\"</constant>\n<constant name=\"RevLimOption_fuelcut\">\"On\"</constant>\n" +
            "<constant name=\"nCylinders\">\"4\"</constant>\n<constant name=\"reqFuel\" units=\"ms\" digits=\"1\">10.0</constant>\n<constant name=\"stoich\" digits=\"1\">14.7</constant>\n</page></msq>");
        var rev = new[] { "Off", "Progressive retard", "Fixed angle", "INVALID" }; var onoff = new[] { "Off", "On" };
        var consts = new ConstantsDefinition { Pages = [], Unresolved = [], Constants = [
            new("RevLimNormal2", ConstKind.Scalar, 1, "S16", 0, 1, 0, 0, 0, [], 1, 1, "RPM", 0, 0, 20000),
            new("RevLimOption_retard", ConstKind.Bits, 1, "U08", 0, 1, 0, 0, 1, rev, 1, 1, "", 0),
            new("RevLimOption_spkcut", ConstKind.Bits, 1, "U08", 0, 1, 0, 2, 2, onoff, 1, 1, "", 0),
            new("RevLimOption_fuelcut", ConstKind.Bits, 1, "U08", 0, 1, 0, 5, 5, onoff, 1, 1, "", 0),
            new("reqFuel", ConstKind.Scalar, 1, "U08", 0, 0.1, 0, 0, 0, [], 1, 1, "ms", 1, 0, 25.5),
            new("stoich", ConstKind.Scalar, 1, "U08", 0, 0.1, 0, 0, 0, [], 1, 1, "", 1, 8, 25)] };
        var vals = new Dictionary<string, TuneValue> {
            ["RevLimNormal2"] = new("RevLimNormal2", ConstKind.Scalar, 1, "", [7000], 1, 1, 0, "RPM"),
            ["RevLimOption_retard"] = new("RevLimOption_retard", ConstKind.Bits, 1, "Progressive retard", [], 1, 1, 0, ""),
            ["RevLimOption_spkcut"] = new("RevLimOption_spkcut", ConstKind.Bits, 1, "Off", [], 1, 1, 0, ""),
            ["RevLimOption_fuelcut"] = new("RevLimOption_fuelcut", ConstKind.Bits, 1, "On", [], 1, 1, 0, ""),
            ["reqFuel"] = new("reqFuel", ConstKind.Scalar, 1, "", [10.0], 1, 1, 1, "ms"), ["stoich"] = new("stoich", ConstKind.Scalar, 1, "", [14.7], 1, 1, 1, "") };
        return (new(TuneFile.Load(msq), consts, vals), msq);
    }
    static readonly VehicleProfile V = new() { Id = "v", Name = "Car", Redline = 7200 };
    static Dictionary<string, string> A(params (string, string)[] kv) => kv.ToDictionary(k => k.Item1, k => k.Item2);

    [Fact]
    public void Rev_limiter_plans_only_the_limiter_settings_and_applies_via_the_editor()
    {
        var (ed, msq) = Make(); var w = new RevLimiterWizard(); var orig = File.ReadAllText(msq);
        var plan = w.Plan(V, A(("limit", "7600"), ("method", "Spark cut")), ed);
        Assert.Equal(["RevLimNormal2", "RevLimOption_retard", "RevLimOption_spkcut", "RevLimOption_fuelcut"], plan.Changes.Select(c => c.Setting));
        Assert.Contains(plan.Warnings, x => x.Contains("catalytic")); Assert.Contains(plan.Warnings, x => x.Contains("above the redline"));
        Assert.False(ed.Dirty);                                              // planning changes nothing
        var o = WizardCatalog.Apply(plan, ed); Assert.Equal(4, o.Applied); Assert.Empty(o.Errors);
        Assert.Equal("On", ed.Get("RevLimOption_spkcut")); Assert.Equal("7600", ed.Get("RevLimNormal2"));
        ed.Undo(); Assert.Equal("On", ed.Get("RevLimOption_fuelcut"));   // last step (fuel cut On → Off) is undone through the normal editor
        var copy = msq.Replace("t.msq", "c.msq"); ed.SaveAs(copy); Assert.Equal(orig, File.ReadAllText(msq));
    }

    [Fact]
    public void Rev_limiter_second_run_is_a_noop_and_bad_answers_are_refused()
    {
        var (ed, _) = Make(); var w = new RevLimiterWizard();
        Assert.Empty(w.Plan(V, A(("limit", "7000"), ("method", "Progressive spark retard + fuel cut")), ed).Changes);
        Assert.Throws<ArgumentException>(() => w.Plan(V, A(("limit", "abc"), ("method", "Fuel cut")), ed));
        Assert.Throws<ArgumentException>(() => w.Plan(V, A(("limit", "50"), ("method", "Fuel cut")), ed));
        Assert.Throws<ArgumentException>(() => w.Plan(V, A(("limit", "7000"), ("method", "Magic")), ed));
    }

    [Fact]
    public void Editor_limits_still_apply_to_wizard_changes()
    {
        var (ed, _) = Make();
        var plan = new WizardPlan([new("RevLimNormal2", "7000", "30000", "x")], [], []);
        var o = WizardCatalog.Apply(plan, ed); Assert.Equal(0, o.Applied); Assert.Single(o.Errors); Assert.Equal("7000", ed.Get("RevLimNormal2"));
    }

    [Fact]
    public void Engine_basics_changes_fuel_settings_and_matches_new_project_logic()
    {
        var (ed, _) = Make(); var w = new EngineBasicsWizard();
        var plan = w.Plan(V, A(("cyl", "4"), ("liters", "1.8"), ("cc", "440"), ("fuel", "E85"), ("asp", "Naturally aspirated"), ("odd", "No")), ed);
        Assert.Contains(plan.Changes, c => c.Setting == "stoich" && c.After.StartsWith("9.8")); Assert.Contains(plan.Changes, c => c.Setting == "reqFuel");
        Assert.DoesNotContain(plan.Changes, c => c.Setting == "nCylinders");                     // already 4
        WizardCatalog.Apply(plan, ed); Assert.Equal("9.8", ed.Get("stoich"));
        Assert.DoesNotContain(w.Plan(V, A(("cyl", "4"), ("liters", "1.8"), ("cc", "440"), ("fuel", "E85"), ("asp", "Naturally aspirated"), ("odd", "No")), ed).Changes, c => c.Setting is "stoich");   // second run sees the edit
    }

    [Fact]
    public void Questions_default_from_the_project()
    {
        var v = V with { Car = new CarSpec { Cylinders = 6, DisplacementLiters = 3.0 } };
        var (ed, _) = Make();
        Assert.Equal("6", new EngineBasicsWizard().Questions(v, ed).First(q => q.Id == "cyl").Default);
        Assert.Equal("7200", new RevLimiterWizard().Questions(v, ed).First(q => q.Id == "limit").Default);
        Assert.Equal(5, WizardCatalog.All.Count);
    }

    [Fact]
    public void Real_tune_wizards_plan_against_real_settings()
    {
        var ini = Environment.GetEnvironmentVariable("WMT_INI"); var msq = Environment.GetEnvironmentVariable("WMT_MSQ");
        if (ini == null || msq == null || !File.Exists(ini) || !File.Exists(msq)) return;
        var consts = ConstantsDefinition.Load(ini, false, OxygenMode.WidebandAfr); var before = File.ReadAllBytes(msq);
        var ed = new SettingsEditor(TuneFile.Load(msq), consts, MsqValues.Load(msq));
        var plan = new RevLimiterWizard().Plan(V, A(("limit", "7500"), ("method", "Fuel cut")), ed);
        Assert.Empty(plan.Skipped); Assert.Contains(plan.Changes, c => c.Setting == "RevLimNormal2" && c.Before == "7000");
        var o = WizardCatalog.Apply(plan, ed); Assert.Empty(o.Errors); Assert.Equal("7500", ed.Get("RevLimNormal2"));
        var basics = new EngineBasicsWizard().Plan(V, A(("cyl", "4"), ("liters", "1.8"), ("cc", "440"), ("fuel", "Gasoline"), ("asp", "Naturally aspirated"), ("odd", "No")), ed);
        Assert.DoesNotContain(basics.Skipped, s => s.StartsWith("reqFuel"));
        Assert.Equal(before, File.ReadAllBytes(msq));
    }
}
