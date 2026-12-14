using System.Text.Json;
using System.Text.Json.Serialization;
using WMT.Core.Tuning;

namespace WMT.Core.Vehicles;

public enum TuneSource { Imported, ReadFromEcu, Edited, Starter }
public sealed record TuneEntry(string Id, string File, string Label, TuneSource Source, DateTime Created, string Signature);
public sealed record TuneIndex(List<TuneEntry> Entries);

[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true)]
[JsonSerializable(typeof(TuneIndex))]
internal partial class TuneJson : JsonSerializerContext;

public sealed record TuneChange(string Name, string Summary);

/// <summary>
/// Every tune a vehicle has had: imported, downloaded from the ECU, or edited in the app, kept side by side so nothing is overwritten
/// and any two can be compared. "Current" is the one the dashboard, logging and editor use (the vehicle's tune.msq).
/// </summary>
public sealed class TuneLibrary(VehicleStore store)
{
    string Dir(VehicleProfile v) => store.TuneOutDir(v);
    string IndexPath(VehicleProfile v) => Path.Combine(Dir(v), "index.json");

    TuneIndex Read(VehicleProfile v)
    {
        try { return File.Exists(IndexPath(v)) ? JsonSerializer.Deserialize(File.ReadAllText(IndexPath(v)), TuneJson.Default.TuneIndex) ?? new([]) : new([]); }
        catch (JsonException) { return new([]); }
    }

    void Write(VehicleProfile v, TuneIndex i)
    {
        Directory.CreateDirectory(Dir(v)); var tmp = IndexPath(v) + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(i, TuneJson.Default.TuneIndex)); File.Move(tmp, IndexPath(v), true);
    }

    public IReadOnlyList<TuneEntry> List(VehicleProfile v) => Read(v).Entries.Where(e => File.Exists(PathOf(v, e))).OrderByDescending(e => e.Created).ToList();
    public string PathOf(VehicleProfile v, TuneEntry e) => Path.Combine(Dir(v), e.File);

    /// <summary>Copy a .msq into the library (it is validated as a tune first). Returns the new entry; does not change the current tune.</summary>
    public TuneEntry Add(VehicleProfile v, string msqPath, string label, TuneSource source)
    {
        var info = Tune.MsqInfo.Load(msqPath);                                  // throws on a file that is not a tune
        if (info.Signature.Length == 0) throw new InvalidDataException("That file is not a TunerStudio tune (.msq).");
        Directory.CreateDirectory(Dir(v));
        var id = Guid.NewGuid().ToString("N")[..8];
        var file = $"{DateTime.Now:yyyyMMdd-HHmmss}-{id}.msq";
        File.Copy(msqPath, Path.Combine(Dir(v), file));
        var e = new TuneEntry(id, file, string.IsNullOrWhiteSpace(label) ? source.ToString() : label.Trim(), source, DateTime.Now, info.Signature);
        var idx = Read(v); idx.Entries.Add(e); Write(v, idx); return e;
    }

    /// <summary>Make an entry the vehicle's current tune. Refused when it is for different firmware than the vehicle's INI.</summary>
    public VehicleProfile MakeCurrent(VehicleProfile v, TuneEntry e)
    {
        using var s = File.OpenRead(PathOf(v, e));
        return store.ImportMsq(v, s);                                            // same signature rule as a manual import
    }

    public void Delete(VehicleProfile v, TuneEntry e)
    {
        var idx = Read(v); idx.Entries.RemoveAll(x => x.Id == e.Id); Write(v, idx);
        var p = PathOf(v, e); if (File.Exists(p)) File.Delete(p);
    }

    /// <summary>What differs between two tunes, setting by setting (bit-fields by option, scalars by value, tables by cell count and largest change).</summary>
    public static IReadOnlyList<TuneChange> Compare(string pathA, string pathB)
    {
        var a = MsqValues.Load(pathA); var b = MsqValues.Load(pathB); var res = new List<TuneChange>();
        foreach (var (name, x) in a.OrderBy(k => k.Key, StringComparer.Ordinal))
        {
            if (!b.TryGetValue(name, out var y)) { res.Add(new(name, "only in the first tune")); continue; }
            if (x.Kind != y.Kind) { res.Add(new(name, "type differs")); continue; }
            switch (x.Kind)
            {
                case ConstKind.Bits: if (x.Text != y.Text) res.Add(new(name, $"{x.Text} → {y.Text}")); break;
                case ConstKind.Scalar: if (Math.Abs(x.Numbers[0] - y.Numbers[0]) > 1e-9) res.Add(new(name, $"{x.Numbers[0]:0.######} → {y.Numbers[0]:0.######}")); break;
                default:
                    if (x.Numbers.Length != y.Numbers.Length) { res.Add(new(name, "size differs")); break; }
                    int n = 0; double max = 0;
                    for (int i = 0; i < x.Numbers.Length; i++) { double d = Math.Abs(x.Numbers[i] - y.Numbers[i]); if (d > 1e-9) { n++; max = Math.Max(max, d); } }
                    if (n > 0) res.Add(new(name, $"{n} of {x.Numbers.Length} cells changed (largest change {max:0.##})"));
                    break;
            }
        }
        foreach (var name in b.Keys.Where(k => !a.ContainsKey(k)).OrderBy(k => k, StringComparer.Ordinal)) res.Add(new(name, "only in the second tune"));
        return res;
    }
}
