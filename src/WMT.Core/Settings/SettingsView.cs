using System.Globalization;
using WMT.Core.Ini;
using WMT.Core.Tuning;

namespace WMT.Core.Settings;

public enum Availability { Enabled, Hidden, Unknown }

/// <summary>A resolved row ready to draw: label, formatted current value and units, and whether the tune's other settings hide it.</summary>
public sealed record SettingRow(DialogEntry Entry, string Value, string Units, string[]? Options, Availability Availability);

/// <summary>
/// Evaluates the INI's menu and dialog conditions against a tune's values, so only the settings that apply to this tune are shown
/// (for example, knock options appear only when knock is enabled). Conditions that need live ECU data (rpm, status bits) are
/// reported as Unknown instead of guessed. Read-only: values come from a loaded tune and nothing is written.
/// </summary>
public sealed class SettingsView
{
    readonly SettingsDefinition _def; readonly IReadOnlyDictionary<string, TuneValue> _vals; readonly IReadOnlyDictionary<string, ConstantDef> _consts;
    readonly Dictionary<string, Expression?> _cache = new(StringComparer.Ordinal);

    public SettingsView(SettingsDefinition def, ConstantsDefinition consts, IReadOnlyDictionary<string, TuneValue> values)
    {
        _def = def; _vals = values; _consts = consts.Constants.GroupBy(c => c.Name).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
    }

    public SettingsDefinition Definition => _def;
    public bool HasValue(string name) => _vals.ContainsKey(name);

    double Resolve(string name)
    {
        if (!_vals.TryGetValue(name, out var v)) throw new UnresolvedSymbolException(name);
        switch (v.Kind)
        {
            case ConstKind.Scalar: return v.Numbers[0];
            case ConstKind.Bits:
                if (_consts.TryGetValue(name, out var c)) { int i = Array.IndexOf(c.Options, v.Text); if (i >= 0) return i; }
                throw new UnresolvedSymbolException(name);
            default: throw new UnresolvedSymbolException(name);
        }
    }

    public Availability Check(string? condition)
    {
        if (string.IsNullOrWhiteSpace(condition)) return Availability.Enabled;
        try
        {
            if (!_cache.TryGetValue(condition, out var e)) _cache[condition] = e = Expression.Parse(condition);
            return e!.Evaluate(Resolve) != 0 ? Availability.Enabled : Availability.Hidden;
        }
        catch (Exception) { return Availability.Unknown; }
    }

    /// <summary>Menu items that apply to this tune. Unknown (needs live data) items are kept, Hidden ones dropped, and separators tidied.</summary>
    public IReadOnlyList<MenuItem> VisibleItems(MenuGroup g)
    {
        var res = new List<MenuItem>();
        foreach (var it in g.Items)
        {
            if (it.IsSeparator) { if (res.Count > 0 && !res[^1].IsSeparator) res.Add(it); continue; }
            if (Check(it.Condition) != Availability.Hidden) res.Add(it);
        }
        while (res.Count > 0 && res[^1].IsSeparator) res.RemoveAt(res.Count - 1);
        return res;
    }

    /// <summary>All items with their state, so a menu can grey out the ones that don't apply (as TunerStudio does) instead of dropping them.</summary>
    public IReadOnlyList<(MenuItem Item, Availability State)> Items(MenuGroup g)
        => g.Items.Select(i => (i, i.IsSeparator ? Availability.Enabled : Check(i.Condition))).ToList();

    public string FormatValue(string name, out string units, out string[]? options)
    {
        units = ""; options = null;
        if (!_vals.TryGetValue(name, out var v)) return "not in this tune";
        switch (v.Kind)
        {
            case ConstKind.Bits: if (_consts.TryGetValue(name, out var c)) options = c.Options; return v.Text;
            case ConstKind.Scalar: units = v.Units; return v.Numbers[0].ToString("F" + Math.Clamp(v.Digits, 0, 6), CultureInfo.InvariantCulture);
            default: return $"table {v.Rows}×{v.Cols}";
        }
    }

    /// <summary>Rows of a dialog with hidden ones removed. Nested panels are flattened in place; depth and cycles are bounded.</summary>
    public IReadOnlyList<SettingRow> Rows(string dialogId) { var res = new List<SettingRow>(); Expand(dialogId, res, 0, []); return res; }

    void Expand(string id, List<SettingRow> res, int depth, HashSet<string> seen)
    {
        if (depth > 6 || !_def.Dialogs.TryGetValue(id, out var d) || !seen.Add(id)) return;
        foreach (var e in d.Entries)
        {
            var av = Check(e.Condition); if (av == Availability.Hidden) continue;
            if (e.Kind == EntryKind.Panel) { if (e.Var != null) Expand(e.Var, res, depth + 1, seen); continue; }
            if (e.Kind == EntryKind.Field) { var s = FormatValue(e.Var!, out var u, out var o); res.Add(new(e, s, u, o, av)); }
            else res.Add(new(e, "", "", null, av));
        }
        seen.Remove(id);
    }
}
