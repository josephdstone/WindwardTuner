using WMT.Core.Ini;
using WMT.Core.Settings;
using WMT.Core.Tuning;
using Xunit;

namespace WMT.Core.Tests;

public class SettingsEditTests
{
    static (SettingsEditor Ed, string Msq) Make(string dir)
    {
        var msq = Path.Combine(dir, "t.msq");
        File.WriteAllText(msq, "<?xml version=\"1.0\" encoding=\"ISO-8859-1\"?>\n<msq xmlns=\"http://www.msefi.com/:msq\"><versionInfo signature=\"S\"/><page number=\"0\" size=\"4\">\n<constant name=\"reqFuel\" units=\"ms\" digits=\"1\">10.0</constant>\n<constant name=\"mode\">\"A\"</constant>\n</page></msq>");
        var consts = new ConstantsDefinition { Pages = [], Unresolved = [], Constants = [
            new("reqFuel", ConstKind.Scalar, 1, "U08", 0, 0.1, 0, 0, 0, [], 1, 1, "ms", 1, 1.0, 25.5),
            new("mode", ConstKind.Bits, 1, "U08", 1, 1, 0, 0, 1, ["A", "B", "INVALID"], 1, 1, "", 0)] };
        var vals = new Dictionary<string, TuneValue> {
            ["reqFuel"] = new("reqFuel", ConstKind.Scalar, 1, "", [10.0], 1, 1, 1, "ms"), ["mode"] = new("mode", ConstKind.Bits, 1, "A", [], 1, 1, 0, "") };
        return (new(TuneFile.Load(msq), consts, vals), msq);
    }

    [Fact]
    public void Validates_edits_against_limits_and_options()
    {
        var dir = Directory.CreateTempSubdirectory().FullName; var (ed, _) = Make(dir);
        Assert.False(ed.Set("reqFuel", "abc").Ok); Assert.False(ed.Set("reqFuel", "0.5").Ok); Assert.False(ed.Set("reqFuel", "30").Ok);
        Assert.False(ed.Set("mode", "Z").Ok); Assert.False(ed.Set("mode", "INVALID").Ok); Assert.False(ed.Set("nope", "1").Ok);
        Assert.False(ed.Dirty);
        Assert.True(ed.Set("reqFuel", "11.26").Ok); Assert.True(ed.Set("mode", "B").Ok);
        Assert.Equal(("11.3", "reqFuel"), (ed.Changes.First(c => c.Name == "reqFuel").After, "reqFuel"));
        Assert.Equal((1.0, 25.5), ed.Limits("reqFuel"));
    }

    [Fact]
    public void Undo_redo_and_net_changes()
    {
        var dir = Directory.CreateTempSubdirectory().FullName; var (ed, _) = Make(dir);
        ed.Set("reqFuel", "12"); ed.Set("reqFuel", "13");
        Assert.Single(ed.Changes); Assert.Equal("10.0", ed.Changes[0].Before); Assert.Equal("13.0", ed.Changes[0].After);
        ed.Undo(); Assert.Equal("12.0", ed.Changes[0].After);
        ed.Undo(); Assert.False(ed.Dirty); Assert.False(ed.Undo().Ok);
        ed.Redo(); Assert.Equal("12.0", ed.Changes[0].After);
    }

    [Fact]
    public void Saves_to_a_new_file_and_never_overwrites_the_original()
    {
        var dir = Directory.CreateTempSubdirectory().FullName; var (ed, msq) = Make(dir); var orig = File.ReadAllText(msq);
        ed.Set("reqFuel", "12.5"); ed.Set("mode", "B");
        Assert.Throws<IOException>(() => ed.SaveAs(msq));
        var copy = Path.Combine(dir, "copy.msq"); ed.SaveAs(copy);
        Assert.Equal(orig, File.ReadAllText(msq));
        var back = MsqValues.Load(copy); Assert.Equal(12.5, back["reqFuel"].Numbers[0]); Assert.Equal("B", back["mode"].Text);
    }

    [Fact]
    public void Edited_values_change_which_settings_are_shown()
    {
        var dir = Directory.CreateTempSubdirectory().FullName; var (ed, _) = Make(dir);
        var def = SettingsDefinition.Parse("[UserDefined]\n dialog = d, \"D\"\n field = \"R\", reqFuel, { mode == 1 }".Split('\n'), true, OxygenMode.WidebandAfr);
        var consts = new ConstantsDefinition { Pages = [], Unresolved = [], Constants = [new("mode", ConstKind.Bits, 1, "U08", 1, 1, 0, 0, 1, ["A", "B"], 1, 1, "", 0)] };
        var vals = new Dictionary<string, TuneValue> { ["reqFuel"] = new("reqFuel", ConstKind.Scalar, 1, "", [10.0], 1, 1, 1, "ms"), ["mode"] = new("mode", ConstKind.Bits, 1, "A", [], 1, 1, 0, "") };
        var ed2 = new SettingsEditor(TuneFile.Load(Path.Combine(dir, "t.msq")), consts, vals); var view = new SettingsView(def, consts, vals);
        Assert.Empty(view.Rows("d")); ed2.Set("mode", "B"); Assert.Single(view.Rows("d"));
    }

    [Fact]
    public void Real_tune_edit_round_trips_and_leaves_the_original_alone()
    {
        var ini = Environment.GetEnvironmentVariable("WMT_INI"); var msq = Environment.GetEnvironmentVariable("WMT_MSQ");
        if (ini == null || msq == null || !File.Exists(ini) || !File.Exists(msq)) return;
        var consts = ConstantsDefinition.Load(ini, false, OxygenMode.WidebandAfr); var vals = MsqValues.Load(msq);
        var before = File.ReadAllBytes(msq); var ed = new SettingsEditor(TuneFile.Load(msq), consts, vals);
        var rf = consts.Constants.First(c => c.Name == "reqFuel");
        Assert.False(ed.Set("reqFuel", (rf.Max + 1000).ToString(System.Globalization.CultureInfo.InvariantCulture)).Ok);
        Assert.True(ed.Set("reqFuel", "9.9").Ok);
        var opt = consts.Constants.First(c => c.Kind == ConstKind.Bits && c.Options.Length > 1 && c.Options[0] != "INVALID" && vals[c.Name].Text != c.Options[1]);
        Assert.True(ed.Set(opt.Name, opt.Options[1]).Ok);
        var copy = Path.Combine(Directory.CreateTempSubdirectory().FullName, "edited.msq"); ed.SaveAs(copy);
        Assert.Equal(before, File.ReadAllBytes(msq));
        var back = MsqValues.Load(copy); Assert.Equal(9.9, back["reqFuel"].Numbers[0], 3); Assert.Equal(opt.Options[1], back[opt.Name].Text);
        var diff = vals.Keys.Count(k => k != "reqFuel" && k != opt.Name && vals[k].Kind != ConstKind.Array && !back[k].Equals(vals[k]) && (back[k].Text != vals[k].Text || !back[k].Numbers.SequenceEqual(vals[k].Numbers)));
        Assert.Equal(0, diff);                                                  // nothing else moved
    }
}
