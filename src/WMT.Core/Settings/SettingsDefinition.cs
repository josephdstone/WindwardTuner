using WMT.Core.Ini;
using WMT.Core.Tuning;

namespace WMT.Core.Settings;

/// <summary>One line of a menu: a target (dialog, table or curve id), its label and optional enable condition. A separator has no target.</summary>
public sealed record MenuItem(string? Target, string Label, string? Condition)
{
    public bool IsSeparator => Target == null;
}

public sealed record MenuGroup(string Title, IReadOnlyList<MenuItem> Items);

public enum EntryKind { Field, Text, Warning, Panel, Button }

/// <summary>One row of a settings dialog. Var is the INI constant a Field edits; a Panel's Var is the nested dialog id.</summary>
public sealed record DialogEntry(EntryKind Kind, string Label, string? Var, string? Condition, bool DisplayOnly = false);

public sealed record DialogDef(string Id, string Title, bool Horizontal, IReadOnlyList<DialogEntry> Entries);

/// <summary>
/// The INI's [Menu] and [UserDefined] sections: which menus exist, which dialogs they open and which settings each dialog holds.
/// Discovered from the file, not hard-coded, so other MS3 INIs work too. Pure description; it sends and writes nothing.
/// </summary>
public sealed class SettingsDefinition
{
    public required IReadOnlyList<MenuGroup> Menus { get; init; }
    public required IReadOnlyDictionary<string, DialogDef> Dialogs { get; init; }

    public static SettingsDefinition Load(string iniPath, bool celsius, OxygenMode o2)
        => Parse(File.ReadAllLines(iniPath, System.Text.Encoding.Latin1), celsius, o2);

    public static SettingsDefinition Parse(IEnumerable<string> lines, bool celsius, OxygenMode o2)
    {
        var menus = new List<MenuGroup>(); var dialogs = new Dictionary<string, DialogDef>(StringComparer.Ordinal);
        string section = ""; string? mTitle = null; List<MenuItem>? mItems = null;
        string? dId = null, dTitle = null; bool dHoriz = false; List<DialogEntry>? dEntries = null;
        void FlushMenu() { if (mTitle != null && mItems != null) menus.Add(new(mTitle, mItems)); mTitle = null; mItems = null; }
        void FlushDialog() { if (dId != null && dEntries != null) dialogs[dId] = new(dId, string.IsNullOrWhiteSpace(dTitle) ? dId : dTitle!, dHoriz, dEntries); dId = null; dEntries = null; }

        foreach (var raw in IniPreprocessor.Process(lines, EcuDefinition.SymbolsFor(celsius, o2)))
        {
            var line = StripComment(raw).Trim();
            if (line.Length == 0) continue;
            if (line[0] == '[') { FlushMenu(); FlushDialog(); section = line; continue; }
            int eq = line.IndexOf('='); if (eq < 0) continue;
            var key = line[..eq].Trim(); var f = Split(line[(eq + 1)..].Trim());
            if (section.StartsWith("[Menu]", StringComparison.OrdinalIgnoreCase))
            {
                if (key == "menu") { FlushMenu(); mTitle = Clean(f[0]); mItems = []; }
                else if ((key == "subMenu" || key == "menuDialog") && mItems != null && f.Count > 0)
                {
                    if (f[0] == "std_separator") mItems.Add(new(null, "", null));
                    else mItems.Add(new(f[0], f.Count > 1 ? Clean(f[1]) : f[0], Cond(f, 3)));
                }
            }
            else if (section.StartsWith("[UserDefined]", StringComparison.OrdinalIgnoreCase))
            {
                if (key == "dialog") { FlushDialog(); dId = f[0]; dTitle = f.Count > 1 ? Clean(f[1]) : ""; dHoriz = f.Count > 2 && f[2] == "xAxis"; dEntries = []; }
                else if (dEntries == null) continue;
                else if (key is "field" or "displayOnlyField" or "slider")
                {
                    bool disp = key == "displayOnlyField";
                    if (f.Count == 1 && !disp) { var t = Clean(f[0]); dEntries.Add(t.StartsWith('!') ? new(EntryKind.Warning, t[1..], null, null) : new(EntryKind.Text, t.TrimStart('#'), null, null)); }
                    else if (f.Count >= 2) dEntries.Add(new(EntryKind.Field, Clean(f[0]), f[1], Cond(f, 2), disp));
                }
                else if (key == "panel" && f.Count > 0) dEntries.Add(new(EntryKind.Panel, "", f[0], Cond(f, 2)));
                else if (key == "commandButton" && f.Count > 1) dEntries.Add(new(EntryKind.Button, Clean(f[0]), f[1], Cond(f, 2)));
            }
        }
        FlushMenu(); FlushDialog();
        return new() { Menus = menus, Dialogs = dialogs };
    }

    // Conditions may be "{ expr }" or a bare variable name; anything after is a flag such as clickOnCloseIfEnabled.
    static string? Cond(List<string> f, int i)
    {
        for (int k = i; k < f.Count; k++) if (f[k].TrimStart().StartsWith('{')) return f[k].Trim().Trim('{', '}').Trim();
        var s = f.Count > i ? f[i].Trim() : "";   // a bare variable name is also a condition (field = "x", var, other_var)
        return s.Length > 0 && char.IsLetter(s[0]) && !IsRegion(s) && !s.StartsWith("click") ? s : null;
    }
    static bool IsRegion(string s) => s is "North" or "South" or "East" or "West" or "Center" or "xAxis" or "yAxis" or "clickOnCloseIfEnabled" or "horizontal" or "vertical";
    static string Clean(string s) => s.Trim().Trim('"').Replace("&", "");
    static string StripComment(string s) { bool q = false; for (int i = 0; i < s.Length; i++) { if (s[i] == '"') q = !q; else if (s[i] == ';' && !q) return s[..i]; } return s; }
    static List<string> Split(string s)
    {
        var res = new List<string>(); var sb = new System.Text.StringBuilder(); bool q = false; int br = 0;
        foreach (var c in s)
        {
            if (c == '"') q = !q;
            if (!q) { if (c == '{') br++; else if (c == '}') br--; }
            if (c == ',' && !q && br == 0) { res.Add(sb.ToString().Trim()); sb.Clear(); } else sb.Append(c);
        }
        res.Add(sb.ToString().Trim()); return res;
    }
}
