using System.Globalization;
using WMT.Core.Tuning;

namespace WMT.Core.Settings;

public sealed record SettingEdit(string Name, string Before, string After);
public sealed record EditResult(bool Ok, string? Error);

/// <summary>
/// Edits single settings (numbers and option lists) in a working copy of the tune. Values are checked against the INI's limits and option
/// lists first; the original file is never changed (saving goes to a new file) and nothing is sent to an ECU.
/// </summary>
public sealed class SettingsEditor
{
    readonly TuneFile _tune; readonly Dictionary<string, TuneValue> _vals; readonly IReadOnlyDictionary<string, ConstantDef> _consts;
    readonly List<SettingEdit> _log = [], _redo = [];
    readonly Dictionary<SettingEdit, (double[] Before, double[] After)> _arr = new(ReferenceEqualityComparer.Instance);   // array edits, by the log entry that made them

    public SettingsEditor(TuneFile tune, ConstantsDefinition consts, Dictionary<string, TuneValue> values)
    {
        _tune = tune; _vals = values; _consts = consts.Constants.GroupBy(c => c.Name).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
    }

    /// <summary>Net changes versus the tune as loaded, one per setting.</summary>
    public IReadOnlyList<SettingEdit> Changes => _log.GroupBy(e => e.Name).Select(g => new SettingEdit(g.Key, g.First().Before, g.Last().After)).Where(e => e.Before != e.After)
        .Concat(_curves.Select(kv => new SettingEdit(kv.Key, "curve", $"{kv.Value} point{(kv.Value == 1 ? "" : "s")} edited"))).ToList();
    readonly Dictionary<string, int> _curves = new(StringComparer.Ordinal);
    /// <summary>The working copy, so curve and table editors can read the current values (including earlier edits).</summary>
    public TuneFile Tune => _tune;

    /// <summary>Apply a curve editor's changes to the working copy and list them with the other unsaved changes. Further curve edits start from this state.</summary>
    public void CommitCurve(CurveEditor c)
    {
        int n = c.ChangedPoints; if (n == 0) return;
        c.CommitTo(_tune);
        foreach (var an in c.Def.YBins.Append(c.Def.XBins)) if (_vals.TryGetValue(an, out var av) && av.Kind == ConstKind.Array) _vals[an] = av with { Numbers = _tune.Get(an) };   // keep shown values in step
        _curves[c.Def.Title] = _curves.GetValueOrDefault(c.Def.Title) + n;
    }
    public bool Dirty => Changes.Count > 0;
    public bool CanUndo => _log.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    public EditResult Set(string name, string text)
    {
        var r = Apply(name, text, out var before, out var after); if (!r.Ok) return r;
        _log.Add(new(name, before, after)); _redo.Clear(); return r;
    }

    /// <summary>Replace a whole list setting (same length) in one step, checked against the INI's limits. Undo restores the old list.</summary>
    public EditResult SetArray(string name, double[] values)
    {
        if (!_vals.TryGetValue(name, out var v) || v.Kind != ConstKind.Array || !_tune.Has(name)) return new(false, "This tune has no such list.");
        if (values.Length != v.Numbers.Length) return new(false, "The list length cannot change.");
        if (values.Any(d => !double.IsFinite(d))) return new(false, "Not a number.");
        var rounded = values.Select(d => Math.Round(d, Math.Clamp(v.Digits, 0, 6))).ToArray();
        if (_consts.TryGetValue(name, out var c))
            foreach (var d in rounded)
            {
                if (!double.IsNaN(c.Min) && d < c.Min) return new(false, $"{d.ToString(CultureInfo.InvariantCulture)} is below the minimum {c.Min.ToString(CultureInfo.InvariantCulture)}.");
                if (!double.IsNaN(c.Max) && d > c.Max) return new(false, $"{d.ToString(CultureInfo.InvariantCulture)} is above the maximum {c.Max.ToString(CultureInfo.InvariantCulture)}.");
            }
        var before = (double[])v.Numbers.Clone(); if (before.SequenceEqual(rounded)) return new(true, null);
        var e = new SettingEdit(name, FmtList(before, v.Digits), FmtList(rounded, v.Digits));
        PutArray(name, rounded); _log.Add(e); _arr[e] = (before, rounded); _redo.Clear(); return new(true, null);
    }
    void PutArray(string name, double[] a) { _tune.Set(name, a); _vals[name] = _vals[name] with { Numbers = (double[])a.Clone() }; }
    static string FmtList(double[] a, int digits) => string.Join(", ", a.Select(d => Fmt(d, digits)));
    public string Units(string name) => _vals.TryGetValue(name, out var v) ? v.Units : "";
    public double? MaxOf(string name) => _consts.TryGetValue(name, out var c) && !double.IsNaN(c.Max) ? c.Max : null;
    public double[]? GetArray(string name) => _vals.TryGetValue(name, out var v) && v.Kind == ConstKind.Array ? (double[])v.Numbers.Clone() : null;

    public EditResult Undo()
    {
        if (_log.Count == 0) return new(false, "Nothing to undo."); var e = _log[^1]; EditResult r;
        if (_arr.TryGetValue(e, out var a)) { PutArray(e.Name, a.Before); r = new(true, null); } else r = Apply(e.Name, e.Before, out _, out _, true);
        if (r.Ok) { _log.RemoveAt(_log.Count - 1); _redo.Add(e); } return r;
    }
    public EditResult Redo()
    {
        if (_redo.Count == 0) return new(false, "Nothing to redo."); var e = _redo[^1]; EditResult r;
        if (_arr.TryGetValue(e, out var a)) { PutArray(e.Name, a.After); r = new(true, null); } else r = Apply(e.Name, e.After, out _, out _, true);
        if (r.Ok) { _redo.RemoveAt(_redo.Count - 1); _log.Add(e); } return r;
    }

    EditResult Apply(string name, string text, out string before, out string after, bool restore = false)
    {
        before = after = "";
        if (!_vals.TryGetValue(name, out var v)) return new(false, "This tune has no such setting.");
        _consts.TryGetValue(name, out var c);
        switch (v.Kind)
        {
            case ConstKind.Scalar:
                if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) || double.IsNaN(d) || double.IsInfinity(d)) return new(false, "Enter a number.");
                if (c != null && !restore)
                {
                    if (!double.IsNaN(c.Min) && d < c.Min) return new(false, $"Must be at least {c.Min.ToString(CultureInfo.InvariantCulture)}.");
                    if (!double.IsNaN(c.Max) && d > c.Max) return new(false, $"Must be at most {c.Max.ToString(CultureInfo.InvariantCulture)}.");
                }
                d = Math.Round(d, Math.Clamp(v.Digits, 0, 6));
                before = Fmt(v.Numbers[0], v.Digits); after = Fmt(d, v.Digits);
                _tune.SetScalar(name, d); _vals[name] = v with { Numbers = [d] }; return new(true, null);
            case ConstKind.Bits:
                if (c == null) return new(false, "This option can't be edited.");
                int i = Array.IndexOf(c.Options, text);
                if (i < 0 || text == "INVALID") return new(false, "Choose one of the listed options.");
                before = v.Text; after = text;
                _tune.SetOption(name, text); _vals[name] = v with { Text = text }; return new(true, null);
            default: return new(false, "Tables are edited in the Tune tab.");
        }
    }

    public bool Has(string name) => _vals.ContainsKey(name);
    /// <summary>Current value as shown to the user (number or option text), or null if the tune lacks it.</summary>
    public string? Get(string name) => !_vals.TryGetValue(name, out var v) ? null : v.Kind == ConstKind.Scalar ? Fmt(v.Numbers[0], v.Digits) : v.Kind == ConstKind.Bits ? v.Text : null;
    public IReadOnlyList<string>? OptionsOf(string name) => _consts.TryGetValue(name, out var c) && c.Kind == ConstKind.Bits ? c.Options : null;

    static string Fmt(double d, int digits) => d.ToString("F" + Math.Clamp(digits, 0, 6), CultureInfo.InvariantCulture);

    /// <summary>Limits to show next to a number field, or null if the INI gives none.</summary>
    public (double Min, double Max)? Limits(string name) => _consts.TryGetValue(name, out var c) && c.Kind == ConstKind.Scalar && (!double.IsNaN(c.Min) || !double.IsNaN(c.Max)) ? (c.Min, c.Max) : null;

    public void SaveAs(string path) => _tune.SaveAs(path);
}
