using WMT.Core.Ini;
using WMT.Core.Settings;
using WMT.Core.Tuning;
using Xunit;

namespace WMT.Core.Tests;

public class SettingsTests
{
    const string Ini = """
[Menu]
  menu = "&Ignition Settings"
    subMenu = a, "&Always"
    subMenu = std_separator
    subMenu = k, "Knock", 0, { knk_option }
    subMenu = s, "Needs live", 0, { rpm > 0 }
    subMenu = std_separator
    subMenu = x, "Hidden by mode", 0, { mode == 2 }
[UserDefined]
  dialog = a, "Always"
    field = "!Careful"
    field = "Enable knock", knk_option
    field = "Mode", mode
    field = "Retard", retard, { knk_option }
    field = "Bare cond", retard, knk_option
    slider = "Sens", retard, horizontal, { mode == 1 }
    panel = inner, East, { knk_option }
    commandButton = "Stop engine", cmdstop
  dialog = inner, ""
    field = "Inner", retard
""";

    static SettingsView View(string knock, string mode)
    {
        var def = SettingsDefinition.Parse(Ini.Split('\n'), true, OxygenMode.WidebandAfr);
        var consts = new ConstantsDefinition { Pages = [], Constants = [
            new("knk_option", ConstKind.Bits, 1, "U08", 0, 1, 0, 0, 0, ["Off", "On"], 1, 1, "", 0),
            new("mode", ConstKind.Bits, 1, "U08", 1, 1, 0, 0, 1, ["A", "B", "C"], 1, 1, "", 0)], Unresolved = [] };
        var vals = new Dictionary<string, TuneValue> {
            ["knk_option"] = new("knk_option", ConstKind.Bits, 1, knock, [], 1, 1, 0, ""),
            ["mode"] = new("mode", ConstKind.Bits, 1, mode, [], 1, 1, 0, ""),
            ["retard"] = new("retard", ConstKind.Scalar, 1, "", [3.5], 1, 1, 1, "deg") };
        return new(def, consts, vals);
    }

    [Fact]
    public void Parses_menus_and_dialogs()
    {
        var v = View("On", "A");
        Assert.Single(v.Definition.Menus); Assert.Equal("Ignition Settings", v.Definition.Menus[0].Title);
        Assert.Equal(6, v.Definition.Menus[0].Items.Count(i => !i.IsSeparator) + 2);
        Assert.Equal("Always", v.Definition.Menus[0].Items[0].Label);
        Assert.Equal("knk_option", v.Definition.Menus[0].Items[2].Condition);
        Assert.Equal(2, v.Definition.Dialogs.Count);
    }

    [Fact]
    public void Menu_items_follow_the_tune_and_unknowns_are_kept()
    {
        var on = View("On", "A").VisibleItems(View("On", "A").Definition.Menus[0]).Where(i => !i.IsSeparator).Select(i => i.Label).ToList();
        Assert.Equal(["Always", "Knock", "Needs live"], on);                 // live-data item kept, mode==2 item hidden
        var vOff = View("Off", "C"); var off = vOff.VisibleItems(vOff.Definition.Menus[0]).Where(i => !i.IsSeparator).Select(i => i.Label).ToList();
        Assert.Equal(["Always", "Needs live", "Hidden by mode"], off);
        Assert.Equal(Availability.Unknown, vOff.Check("rpm > 0"));
    }

    [Fact]
    public void Dialog_rows_hide_conditional_settings_and_show_values()
    {
        var on = View("On", "B").Rows("a");
        Assert.Contains(on, r => r.Entry.Kind == EntryKind.Warning && r.Entry.Label == "Careful");
        Assert.Contains(on, r => r.Entry.Label == "Retard" && r.Value == "3.5" && r.Units == "deg");
        Assert.Contains(on, r => r.Entry.Label == "Mode" && r.Value == "B" && r.Options!.Length == 3);
        Assert.Contains(on, r => r.Entry.Label == "Sens");                    // mode == 1 -> "B"
        Assert.Contains(on, r => r.Entry.Label == "Inner");                   // nested panel flattened
        Assert.Contains(on, r => r.Entry.Label == "Stop engine" && r.Entry.Kind == EntryKind.Button);
        var off = View("Off", "A").Rows("a");
        Assert.DoesNotContain(off, r => r.Entry.Label is "Retard" or "Bare cond" or "Sens" or "Inner");
    }

    [Fact]
    public void Real_ini_builds_the_menus_and_dialogs_for_the_real_tune()
    {
        var ini = Environment.GetEnvironmentVariable("WMT_INI"); var msq = Environment.GetEnvironmentVariable("WMT_MSQ");
        if (ini == null || msq == null || !File.Exists(ini) || !File.Exists(msq)) return;
        var def = SettingsDefinition.Load(ini, false, OxygenMode.WidebandAfr);
        var consts = ConstantsDefinition.Load(ini, false, OxygenMode.WidebandAfr);
        var view = new SettingsView(def, consts, MsqValues.Load(msq));
        var ign = def.Menus.First(m => m.Title.StartsWith("Ignition"));
        var items = view.VisibleItems(ign).Where(i => !i.IsSeparator).ToList();
        Assert.Contains(items, i => i.Label == "Ignition Table 1");
        Assert.True(def.Menus.Count >= 10); Assert.True(def.Dialogs.Count > 150);
        // every visible dialog target resolves to a dialog, a table or a curve, and its rows resolve without throwing
        int rows = 0;
        foreach (var m in def.Menus) foreach (var it in view.VisibleItems(m).Where(i => !i.IsSeparator))
            if (def.Dialogs.ContainsKey(it.Target!)) rows += view.Rows(it.Target!).Count;
        Assert.True(rows > 100);
    }
}

public class SettingsMenuStateTests
{
    [Fact]
    public void Items_keeps_everything_with_its_state()
    {
        var def = SettingsDefinition.Parse("[Menu]\n menu = \"M\"\n subMenu = a, \"A\"\n subMenu = b, \"B\", 0, { zz == 1 }\n[UserDefined]\n dialog = a, \"A\"\n field = \"#Head\"".Split('\n'), true, OxygenMode.WidebandAfr);
        var v = new SettingsView(def, new ConstantsDefinition { Pages = [], Constants = [], Unresolved = [] }, new Dictionary<string, TuneValue>());
        var items = v.Items(def.Menus[0]);
        Assert.Equal(2, items.Count); Assert.Equal(Availability.Enabled, items[0].State); Assert.Equal(Availability.Unknown, items[1].State);
        Assert.Equal("Head", def.Dialogs["a"].Entries[0].Label);
    }
}
