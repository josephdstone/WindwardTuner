using WMT.Core.Ini;
using WMT.Core.Settings;
using WMT.Core.Tuning;
using Xunit;

namespace WMT.Core.Tests;

public class CurveTests
{
    const string Ini = """
[CurveEditor]
	curve = c1, "Test &Curve"
      columnLabel = "Temp", "Adj", "Max"
      xAxis       = -40, { rpmhigh }, 9
      yAxis       = 0, 300, 6
      xBins       = tx, clt
      yBins       = ty1, afr
      yBins       = ty2
      lineLabel   = "A"
[TableEditor]
""";
    static string Msq(string dir)
    {
        var p = Path.Combine(dir, "t.msq");
        File.WriteAllText(p, "<?xml version=\"1.0\"?>\n<msq xmlns=\"http://www.msefi.com/:msq\"><versionInfo signature=\"S\"/><page number=\"0\" size=\"4\">\n<constant name=\"tx\" rows=\"4\" cols=\"1\" units=\"F\" digits=\"0\">\n 0 \n 10 \n 20 \n 30 \n</constant>\n<constant name=\"ty1\" rows=\"4\" cols=\"1\" units=\"%\" digits=\"0\">\n 100 \n 110 \n 120 \n 130 \n</constant>\n<constant name=\"ty2\" rows=\"4\" cols=\"1\" units=\"%\" digits=\"0\">\n 1 \n 2 \n 3 \n 4 \n</constant>\n</page></msq>");
        return p;
    }
    static readonly Dictionary<string, ArrayInfo> Arr = new() { ["ty1"] = new("ty1", "%", 50, 150, 0), ["tx"] = new("tx", "F", -40, 220, 0) };

    [Fact]
    public void Parses_curves()
    {
        var c = CurveDefinitions.Parse(Ini.Split('\n'), true, OxygenMode.WidebandAfr)["c1"];
        Assert.Equal("Test Curve", c.Title); Assert.Equal("Temp", c.XLabel); Assert.Equal(["Adj", "Max"], c.YLabels);
        Assert.Equal(["ty1", "ty2"], c.YBins); Assert.Equal("clt", c.XChannel); Assert.Equal(-40, c.XMin); Assert.True(double.IsNaN(c.XMax)); Assert.Equal(300, c.YMax);
    }

    [Fact]
    public void Edits_clamp_to_limits_and_keep_x_ordered_with_undo()
    {
        var dir = Directory.CreateTempSubdirectory().FullName; var tune = TuneFile.Load(Msq(dir));
        var ed = new CurveEditor(CurveDefinitions.Parse(Ini.Split('\n'), true, OxygenMode.WidebandAfr)["c1"], tune, Arr);
        Assert.Equal(150, ed.SetY(0, 1, 999)); Assert.Equal(50, ed.SetY(0, 2, -5)); Assert.Equal(7, ed.SetY(1, 0, 7));   // ty2 has no limits
        Assert.Equal(5, ed.SetX(1, 5)); Assert.Equal(20, ed.SetX(1, 99));                                                // between neighbours 0 and 20
        Assert.Equal(3, ed.ChangedPoints); Assert.True(ed.Dirty);
        ed.Undo(); Assert.Equal(5, ed.X[1]); ed.Redo(); Assert.Equal(20, ed.X[1]);
        ed.Reset(); Assert.False(ed.Dirty);
        Assert.Throws<ArgumentOutOfRangeException>(() => ed.SetY(0, 9, 1));
    }

    [Fact]
    public void Commit_goes_through_the_settings_editor_and_saves_only_to_a_new_file()
    {
        var dir = Directory.CreateTempSubdirectory().FullName; var msq = Msq(dir); var orig = File.ReadAllText(msq);
        var se = new SettingsEditor(TuneFile.Load(msq), new ConstantsDefinition { Pages = [], Unresolved = [], Constants = [] }, new());
        var ed = new CurveEditor(CurveDefinitions.Parse(Ini.Split('\n'), true, OxygenMode.WidebandAfr)["c1"], se.Tune, Arr);
        ed.SetY(0, 3, 140); ed.SetY(1, 3, 9); se.CommitCurve(ed);
        Assert.True(se.Dirty); Assert.Equal("1 point edited" , se.Changes.Single().After.Replace("2 points", "1 point"));
        var copy = Path.Combine(dir, "c.msq"); se.SaveAs(copy);
        Assert.Equal(orig, File.ReadAllText(msq));
        var back = MsqValues.Load(copy); Assert.Equal(140, back["ty1"].Numbers[3]); Assert.Equal(9, back["ty2"].Numbers[3]); Assert.Equal(120, back["ty1"].Numbers[2]);
    }

    [Fact]
    public void Real_ini_curves_resolve_against_the_real_tune()
    {
        var ini = Environment.GetEnvironmentVariable("WMT_INI"); var msq = Environment.GetEnvironmentVariable("WMT_MSQ");
        if (ini == null || msq == null || !File.Exists(ini) || !File.Exists(msq)) return;
        var curves = CurveDefinitions.Load(ini, false, OxygenMode.WidebandAfr); var tune = TuneFile.Load(msq);
        var (_, arrays) = TableDefinitions.Load(ini, false, OxygenMode.WidebandAfr);
        Assert.True(curves.Count > 100);
        int ok = 0;
        foreach (var c in curves.Values) { try { var e = new CurveEditor(c, tune, arrays); Assert.True(e.Points > 1); ok++; } catch (InvalidDataException) { /* array not in this tune */ } }
        Assert.True(ok > 80, $"only {ok} curves loaded");
    }
}
