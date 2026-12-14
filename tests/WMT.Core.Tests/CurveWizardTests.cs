using WMT.Core.Ini;
using WMT.Core.Settings;
using WMT.Core.Tuning;
using WMT.Core.Vehicles;
using WMT.Core.Wizards;
using Xunit;

namespace WMT.Core.Tests;

public class CurveWizardTests
{
    static TuneValue Arr(string n, double[] v, string u, int dg = 0) => new(n, ConstKind.Array, 1, "", v, v.Length, 1, dg, u);
    static string Xml(string n, double[] v, string u) => $"<constant cols=\"1\" digits=\"0\" name=\"{n}\" rows=\"{v.Length}\" units=\"{u}\">\n{string.Join("\n", v.Select(x => " " + x.ToString(System.Globalization.CultureInfo.InvariantCulture)))}\n</constant>\n";
    static (SettingsEditor Ed, string Msq) Make()
    {
        double[] temp = [-40, -20, 0, 20, 60, 100, 140, 180, 200, 220], wue = [172, 168, 162, 155, 148, 130, 109, 105, 102, 100];
        double[] amts = [0, 0, 2, 5, 7, 9, 10, 12], neg = [-3, 0, 2, 5, 7, 9, 10, 450];
        var dir = Directory.CreateTempSubdirectory().FullName; var msq = Path.Combine(dir, "t.msq");
        File.WriteAllText(msq, "<?xml version=\"1.0\"?>\n<msq xmlns=\"http://www.msefi.com/:msq\"><versionInfo signature=\"S\"/><page number=\"0\" size=\"4\">\n" + Xml("tempTable", temp, "F") + Xml("wueBins", wue, "%") + Xml("accel_tpsdot_amts", neg, "%") + Xml("accel_mapdot_amts", amts, "%") + "</page></msq>");
        var consts = new ConstantsDefinition { Pages = [], Unresolved = [], Constants = [
            new("tempTable", ConstKind.Array, 1, "S16", 0, 1, 0, 0, 0, [], 10, 1, "F", 0, -40, 220),
            new("wueBins", ConstKind.Array, 1, "U08", 0, 1, 0, 0, 0, [], 10, 1, "%", 0, double.NaN, 255),
            new("accel_tpsdot_amts", ConstKind.Array, 1, "S16", 0, 1, 0, 0, 0, [], 8, 1, "%", 0, -500, 500),
            new("accel_mapdot_amts", ConstKind.Array, 1, "S16", 0, 1, 0, 0, 0, [], 8, 1, "%", 0, -500, 500)] };
        var vals = new Dictionary<string, TuneValue> { ["tempTable"] = Arr("tempTable", temp, "F"), ["wueBins"] = Arr("wueBins", wue, "%"), ["accel_tpsdot_amts"] = Arr("accel_tpsdot_amts", neg, "%"), ["accel_mapdot_amts"] = Arr("accel_mapdot_amts", amts, "%") };
        return (new(TuneFile.Load(msq), consts, vals), msq);
    }
    static readonly VehicleProfile V = new() { Id = "v", Name = "Car", Redline = 7200 };
    static Dictionary<string, string> A(params (string, string)[] kv) => kv.ToDictionary(k => k.Item1, k => k.Item2);

    [Fact]
    public void Set_array_checks_limits_length_and_undoes()
    {
        var (ed, msq) = Make(); var orig = File.ReadAllText(msq);
        Assert.False(ed.SetArray("wueBins", [1, 2]).Ok); Assert.False(ed.SetArray("wueBins", Enumerable.Repeat(300.0, 10).ToArray()).Ok); Assert.False(ed.SetArray("nope", [1]).Ok);
        Assert.False(ed.Dirty);
        Assert.True(ed.SetArray("wueBins", [200, 190, 180, 170, 150, 130, 110, 105, 102, 100]).Ok); Assert.True(ed.Dirty); Assert.Equal(200, ed.GetArray("wueBins")![0]);
        ed.Undo(); Assert.False(ed.Dirty); Assert.Equal(172, ed.GetArray("wueBins")![0]); ed.Redo(); Assert.Equal(200, ed.GetArray("wueBins")![0]);
        var copy = msq.Replace("t.msq", "c.msq"); ed.SaveAs(copy); Assert.Equal(orig, File.ReadAllText(msq)); Assert.Equal(200, MsqValues.Load(copy)["wueBins"].Numbers[0]);
    }

    [Fact]
    public void Warmup_builds_a_monotonic_curve_ending_at_100()
    {
        var (ed, _) = Make(); var w = new WarmupWizard();
        var q = w.Questions(V, ed); Assert.Equal("172", q[0].Default); Assert.Equal("220", q[1].Default);        // defaults come from the tune: its peak, and the first row already at 100 %
        var plan = w.Plan(V, A(("peak", "200"), ("warm", "180"), ("shape", "Even taper")), ed);
        var after = plan.Arrays.Single().After;
        Assert.Equal(200, after[0]); Assert.Equal(100, after[^1]); Assert.Equal(100, after[7]);              // 180 F row reached 100
        for (int i = 1; i < after.Length; i++) Assert.True(after[i] <= after[i - 1]);
        Assert.False(ed.Dirty); Assert.Empty(WizardCatalog.Apply(plan, ed).Errors); Assert.Equal(200, ed.GetArray("wueBins")![0]);
        var sooner = w.Plan(V, A(("peak", "200"), ("warm", "180"), ("shape", "Taper off sooner")), ed).Arrays.Single().After;
        var longer = w.Plan(V, A(("peak", "200"), ("warm", "180"), ("shape", "Hold richer for longer")), ed).Arrays.Single().After;
        Assert.True(sooner[3] < longer[3]);
    }

    [Fact]
    public void Warmup_refuses_nonsense()
    {
        var (ed, _) = Make(); var w = new WarmupWizard();
        Assert.Throws<ArgumentException>(() => w.Plan(V, A(("peak", "50"), ("warm", "180"), ("shape", "Even taper")), ed));
        Assert.Throws<ArgumentException>(() => w.Plan(V, A(("peak", "150"), ("warm", "-50"), ("shape", "Even taper")), ed));
        Assert.Throws<ArgumentException>(() => w.Plan(V, A(("peak", "150"), ("warm", "x"), ("shape", "Even taper")), ed));
        Assert.Throws<ArgumentException>(() => w.Plan(V, A(("peak", "150"), ("warm", "180"), ("shape", "Zig")), ed));
    }

    [Fact]
    public void Accel_scales_only_the_enrichment_side_and_limits_to_the_maximum()
    {
        var (ed, _) = Make(); var w = new AccelWizard();
        var plan = w.Plan(V, A(("pct", "120"), ("which", "Throttle-rate curve")), ed);
        var after = plan.Arrays.Single().After;
        Assert.Equal(-3, after[0]); Assert.Equal(0, after[1]); Assert.Equal(2.4, after[2], 6); Assert.Equal(500, after[7]);   // decel and zero untouched, 450*1.2 limited to 500
        Assert.Contains(plan.Warnings, s => s.Contains("maximum"));
        Assert.Equal(2, w.Plan(V, A(("pct", "150"), ("which", "Both")), ed).Arrays.Count);
        Assert.Empty(w.Plan(V, A(("pct", "100"), ("which", "Both")), ed).Arrays);
        Assert.Throws<ArgumentException>(() => w.Plan(V, A(("pct", "5"), ("which", "Both")), ed));
    }

    [Fact]
    public void Catalog_lists_four_wizards_and_missing_settings_are_reported_not_guessed()
    {
        Assert.Equal(5, WizardCatalog.All.Count);
        var ed = new SettingsEditor(TuneFile.Load(Make().Msq), new ConstantsDefinition { Pages = [], Unresolved = [], Constants = [] }, new());
        Assert.NotEmpty(new WarmupWizard().Plan(V, A(("peak", "150"), ("warm", "180"), ("shape", "Even taper")), ed).Skipped);
        Assert.NotEmpty(new AccelWizard().Plan(V, A(("pct", "120"), ("which", "Both")), ed).Skipped);
    }

    [Fact]
    public void Real_tune_warmup_and_accel_apply_and_save_to_a_new_file()
    {
        var ini = Environment.GetEnvironmentVariable("WMT_INI"); var msq = Environment.GetEnvironmentVariable("WMT_MSQ");
        if (ini == null || msq == null || !File.Exists(ini) || !File.Exists(msq)) return;
        var consts = ConstantsDefinition.Load(ini, false, OxygenMode.WidebandAfr); var before = File.ReadAllBytes(msq);
        var ed = new SettingsEditor(TuneFile.Load(msq), consts, MsqValues.Load(msq)); var wue0 = ed.GetArray("wueBins")!;
        var plan = new WarmupWizard().Plan(V, A(("peak", "190"), ("warm", "170"), ("shape", "Even taper")), ed);
        Assert.Empty(plan.Skipped); Assert.Empty(WizardCatalog.Apply(plan, ed).Errors);
        var wue = ed.GetArray("wueBins")!; Assert.Equal(190, wue[0]); Assert.Equal(100, wue[^1]); Assert.Equal(wue0.Length, wue.Length);
        var ap = new AccelWizard().Plan(V, A(("pct", "110"), ("which", "Throttle-rate curve")), ed); Assert.Empty(ap.Skipped); Assert.Empty(WizardCatalog.Apply(ap, ed).Errors);
        var copy = Path.Combine(Directory.CreateTempSubdirectory().FullName, "w.msq"); ed.SaveAs(copy);
        Assert.Equal(before, File.ReadAllBytes(msq)); Assert.Equal(190, MsqValues.Load(copy)["wueBins"].Numbers[0]);
    }
}

public class StartupWizardTests
{
    static TuneValue Arr(string n, double[] v, string u) => new(n, ConstKind.Array, 1, "", v, v.Length, 1, 0, u);
    static string Xml(string n, double[] v, string u) => $"<constant cols=\"1\" digits=\"0\" name=\"{n}\" rows=\"{v.Length}\" units=\"{u}\">\n{string.Join("\n", v.Select(x => " " + x.ToString(System.Globalization.CultureInfo.InvariantCulture)))}\n</constant>\n";
    static SettingsEditor Make(bool withTemps = true)
    {
        double[] t = [0, 25, 50, 75, 100, 125, 150, 175, 200, 225], crk = [386, 361, 325, 280, 235, 201, 177, 154, 135, 125], ase = [47, 43, 39, 37, 35, 38, 38, 28, 29, 31], cnt = [520, 520, 520, 500, 270, 330, 330, 330, 330, 300];
        var dir = Directory.CreateTempSubdirectory().FullName; var msq = Path.Combine(dir, "t.msq");
        File.WriteAllText(msq, "<?xml version=\"1.0\"?>\n<msq xmlns=\"http://www.msefi.com/:msq\"><versionInfo signature=\"S\"/><page number=\"0\" size=\"4\">\n" + (withTemps ? Xml("temp_table_p5", t, "F") : "") + Xml("crankPctTable", crk, "%") + Xml("asePctTable", ase, "%") + Xml("aseCntTable", cnt, "cycles") + "</page></msq>");
        ConstantDef C(string n, double lo, double hi) => new(n, ConstKind.Array, 1, "S16", 0, 1, 0, 0, 0, [], 10, 1, "", 0, lo, hi);
        var consts = new ConstantsDefinition { Pages = [], Unresolved = [], Constants = [C("temp_table_p5", -40, 300), C("crankPctTable", 1, 10000), C("asePctTable", 0, 400), C("aseCntTable", 0, 2500)] };
        var vals = new Dictionary<string, TuneValue> { ["crankPctTable"] = Arr("crankPctTable", crk, "%"), ["asePctTable"] = Arr("asePctTable", ase, "%"), ["aseCntTable"] = Arr("aseCntTable", cnt, "cycles") };
        if (withTemps) vals["temp_table_p5"] = Arr("temp_table_p5", t, "F");
        return new(TuneFile.Load(msq), consts, vals);
    }
    static readonly VehicleProfile V = new() { Id = "v", Name = "Car" };
    static Dictionary<string, string> A(string shape = "Even taper", string crkCold = "300", string crkWarm = "100") => new() { ["crkCold"] = crkCold, ["crkWarm"] = crkWarm, ["aseCold"] = "40", ["aseWarm"] = "10", ["cntCold"] = "500", ["cntWarm"] = "200", ["shape"] = shape };

    [Fact]
    public void Defaults_come_from_the_tune_and_the_curves_blend_cold_to_warm()
    {
        var ed = Make(); var w = new StartupWizard();
        var q = w.Questions(V, ed); Assert.Equal("386", q[0].Default); Assert.Equal("125", q[1].Default); Assert.Equal("47", q[2].Default); Assert.Equal("520", q[4].Default);
        var plan = w.Plan(V, A(), ed); Assert.Equal(3, plan.Arrays.Count);
        var crk = plan.Arrays.First(x => x.Name == "crankPctTable").After;
        Assert.Equal(300, crk[0]); Assert.Equal(100, crk[^1]); for (int i = 1; i < crk.Length; i++) Assert.True(crk[i] <= crk[i - 1]);
        Assert.False(ed.Dirty); Assert.Empty(WizardCatalog.Apply(plan, ed).Errors); Assert.Equal(300, ed.GetArray("crankPctTable")![0]);
        var longer = w.Plan(V, A("Hold richer for longer"), ed).Arrays.First(x => x.Name == "crankPctTable").After;
        var sooner = w.Plan(V, A("Taper off sooner"), ed).Arrays.First(x => x.Name == "crankPctTable").After;
        Assert.True(longer[4] > sooner[4]);
    }

    [Fact]
    public void Refuses_nonsense_and_reports_missing_temperature_points()
    {
        var ed = Make(); var w = new StartupWizard();
        Assert.Throws<ArgumentException>(() => w.Plan(V, A(crkCold: "30"), ed));          // below 50 %
        Assert.Throws<ArgumentException>(() => w.Plan(V, A(crkCold: "90", crkWarm: "120"), ed));   // cold lower than warm
        Assert.Throws<ArgumentException>(() => w.Plan(V, A(crkCold: "abc"), ed));
        Assert.Throws<ArgumentException>(() => w.Plan(V, A(shape: "Zig"), ed));
        Assert.Contains("temp_table_p5", Assert.Single(w.Plan(V, A(), Make(false)).Skipped));
        Assert.Contains(w.Plan(V, A(crkCold: "700"), ed).Warnings, s => s.Contains("floods"));
    }

    [Fact]
    public void Real_tune_startup_wizard_applies_and_saves_to_a_new_file()
    {
        var ini = Environment.GetEnvironmentVariable("WMT_INI"); var msq = Environment.GetEnvironmentVariable("WMT_MSQ");
        if (ini == null || msq == null || !File.Exists(ini) || !File.Exists(msq)) return;
        var consts = ConstantsDefinition.Load(ini, false, OxygenMode.WidebandAfr); var before = File.ReadAllBytes(msq);
        var ed = new SettingsEditor(TuneFile.Load(msq), consts, MsqValues.Load(msq));
        var plan = new StartupWizard().Plan(V, A(), ed); Assert.Empty(plan.Skipped); Assert.Empty(WizardCatalog.Apply(plan, ed).Errors);
        var copy = Path.Combine(Directory.CreateTempSubdirectory().FullName, "s.msq"); ed.SaveAs(copy);
        Assert.Equal(before, File.ReadAllBytes(msq)); var back = MsqValues.Load(copy); Assert.Equal(300, back["crankPctTable"].Numbers[0]); Assert.Equal(10, back["asePctTable"].Numbers[^1]);
    }
}
