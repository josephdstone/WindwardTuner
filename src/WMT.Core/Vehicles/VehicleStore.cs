using System.Text.Json;
using System.Text.Json.Serialization;

namespace WMT.Core.Vehicles;

public sealed record StoreFile(string? ActiveId, List<VehicleProfile> Vehicles);

[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true)]
[JsonSerializable(typeof(StoreFile))]
internal partial class StoreJson : JsonSerializerContext;

/// <summary>
/// Vehicles on disk: <c>root/vehicles.json</c> plus one folder per vehicle (<c>root/&lt;id&gt;/ms3.ini, tune.msq, logs/, tunes/</c>),
/// so one car's INI, tune and logs can never be mixed up with another's. Always holds at least one vehicle.
/// </summary>
public sealed class VehicleStore
{
    readonly string _root, _file;
    StoreFile _s;

    public VehicleStore(string root)
    {
        _root = root; _file = Path.Combine(root, "vehicles.json"); Directory.CreateDirectory(root);
        _s = Load();
        if (_s.Vehicles.Count == 0) { var v = new VehicleProfile(); _s = new(v.Id, [v]); Persist(); }
        if (_s.Vehicles.All(v => v.Id != _s.ActiveId)) { _s = _s with { ActiveId = _s.Vehicles[0].Id }; Persist(); }
    }

    StoreFile Load()
    {
        try { return File.Exists(_file) ? JsonSerializer.Deserialize(File.ReadAllText(_file), StoreJson.Default.StoreFile) ?? new(null, []) : new(null, []); }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {   // keep the unreadable file for recovery instead of silently discarding someone's cars
            try { if (File.Exists(_file)) File.Move(_file, _file + $".corrupt-{DateTime.Now:yyyyMMddHHmmss}"); } catch { /* best-effort */ }
            return new(null, []);
        }
    }

    void Persist()
    {
        var tmp = _file + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(_s, StoreJson.Default.StoreFile));
        File.Move(tmp, _file, true);                                   // atomic replace: a crash never leaves half a file
    }

    public IReadOnlyList<VehicleProfile> All => _s.Vehicles;
    public VehicleProfile Active => _s.Vehicles.First(v => v.Id == _s.ActiveId);

    public void SetActive(string id) { if (_s.Vehicles.All(v => v.Id != id)) throw new ArgumentException("Unknown vehicle."); _s = _s with { ActiveId = id }; Persist(); }

    public VehicleProfile Create(string name, VehicleProfile? template = null)
    {
        var v = (template ?? new VehicleProfile()) with { Id = Guid.NewGuid().ToString("N"), Name = name.Trim(), Signature = "" };
        var errs = v.Validate(); if (errs.Count > 0) throw new ArgumentException(errs[0]);
        _s.Vehicles.Add(v); _s = _s with { ActiveId = v.Id }; Persist(); return v;
    }

    /// <summary>Copy settings AND files (INI, tune) into a new vehicle, e.g. a second map for the same car.</summary>
    public VehicleProfile Duplicate(string id)
    {
        var src = _s.Vehicles.First(v => v.Id == id);
        var copy = Create(src.Name + " copy", src with { Signature = src.Signature });
        Ensure(copy);
        foreach (var f in new[] { "ms3.ini", "tune.msq" }) if (File.Exists(Path.Combine(Dir(src.Id), f))) File.Copy(Path.Combine(Dir(src.Id), f), Path.Combine(Dir(copy.Id), f));
        return Update(copy with { Signature = src.Signature });
    }

    /// <summary>Copy another project's INI and current tune into this one (a starting point for a similar car). Nothing is shared afterwards.</summary>
    public VehicleProfile CopyFiles(VehicleProfile src, VehicleProfile dst)
    {
        Ensure(dst);
        foreach (var f in new[] { "ms3.ini", "tune.msq" })
            if (File.Exists(Path.Combine(Dir(src.Id), f))) File.Copy(Path.Combine(Dir(src.Id), f), Path.Combine(Dir(dst.Id), f), true);
        return Update(dst with { Signature = src.Signature });
    }

    public VehicleProfile Update(VehicleProfile v)
    {
        var errs = v.Validate(); if (errs.Count > 0) throw new ArgumentException(errs[0]);
        int i = _s.Vehicles.FindIndex(x => x.Id == v.Id); if (i < 0) throw new ArgumentException("Unknown vehicle.");
        _s.Vehicles[i] = v; Persist(); return v;
    }

    /// <summary>Removes the vehicle and ALL its files (INI, tunes, logs). Callers must confirm with the user first.</summary>
    public void Delete(string id)
    {
        if (_s.Vehicles.RemoveAll(v => v.Id == id) == 0) return;
        if (Directory.Exists(Dir(id))) Directory.Delete(Dir(id), true);
        if (_s.Vehicles.Count == 0) { var n = new VehicleProfile(); _s.Vehicles.Add(n); }
        if (_s.Vehicles.All(v => v.Id != _s.ActiveId)) _s = _s with { ActiveId = _s.Vehicles[0].Id };
        Persist();
    }

    string Dir(string id) => Path.Combine(_root, id);
    void Ensure(VehicleProfile v) => Directory.CreateDirectory(Dir(v.Id));
    public string IniPath(VehicleProfile v) => Path.Combine(Dir(v.Id), "ms3.ini");
    public string MsqPath(VehicleProfile v) => Path.Combine(Dir(v.Id), "tune.msq");
    public string LogDir(VehicleProfile v) => Path.Combine(Dir(v.Id), "logs");
    public string TuneOutDir(VehicleProfile v) => Path.Combine(Dir(v.Id), "tunes");
    public bool HasIni(VehicleProfile v) => File.Exists(IniPath(v));
    public bool HasMsq(VehicleProfile v) => File.Exists(MsqPath(v));

    /// <summary>
    /// Copy an imported tune into the vehicle. If the vehicle already has an INI, refuse a tune for different firmware
    /// (the same rule the controller enforces at connect time, applied early so the mistake is caught at import).
    /// </summary>
    public VehicleProfile ImportMsq(VehicleProfile v, Stream src)
    {
        Ensure(v); var tmp = MsqPath(v) + ".tmp"; using (var o = File.Create(tmp)) src.CopyTo(o);
        try
        {
            var info = Tune.MsqInfo.Load(tmp);
            if (HasIni(v) && v.Signature.Length > 0 && info.Signature.Length > 0 && info.Signature != v.Signature)
                throw new InvalidDataException($"This tune is for '{info.Signature}', but this vehicle's INI is '{v.Signature}'. Import the matching INI first, or create a new vehicle.");
            File.Move(tmp, MsqPath(v), true);
            return Update(v with { Signature = v.Signature.Length > 0 ? v.Signature : info.Signature });
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }

    public VehicleProfile ImportIni(VehicleProfile v, Stream src, bool celsius)
    {
        Ensure(v); var tmp = IniPath(v) + ".tmp"; using (var o = File.Create(tmp)) src.CopyTo(o);
        try
        {
            var def = Ini.EcuDefinition.Load(tmp, celsius, v.Oxygen);      // proves it parses before it replaces anything
            if (HasMsq(v) && Tune.MsqInfo.Load(MsqPath(v)).Signature is { Length: > 0 } ts && def.Signature.Length > 0 && ts != def.Signature)
                throw new InvalidDataException($"This INI is for '{def.Signature}', but this vehicle's tune is for '{ts}'. Import the matching tune, or create a new vehicle.");
            File.Move(tmp, IniPath(v), true);
            return Update(v with { Signature = def.Signature });
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }
}
