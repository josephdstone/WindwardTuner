using WMT.Core;
using WMT.Core.Protocol;
using WMT.Core.Tuning;
using WMT.Core.Ui;
using WMT.Core.Vehicles;
using WMT.Ui;

namespace WMT.App;

public enum ThemeMode { Auto, Night, Daylight }

/// <summary>
/// Glue between the tested core and the screens: owns the controller and the vehicle store, builds <see cref="DashboardState"/> at most
/// ~10 times a second (logging still sees every sample), and exposes settings. Per-car settings live in <see cref="VehicleProfile"/>.
/// </summary>
public sealed class AppModel
{
    readonly VehicleStore _store = new(Path.Combine(FileSystem.AppDataDirectory, "vehicles"));
    readonly TuneLibrary _lib;
    readonly EcuController _controller = new(new PlatformTransportFactory());
    readonly SampleHistory _history = new(90);
    readonly SampleThrottle _throttle = new(TimeSpan.FromMilliseconds(100));
    CancellationTokenSource? _cts;
    Task? _runTask;
    bool _demo;
    LinkBadge _badge = new(LinkKind.Offline, "OFFLINE");

    public DashboardScene Scene { get; } = new();
    public bool Running => _cts != null;
    public string? LastMessage { get; private set; }
    public event Action? Changed;
    /// <summary>Raised when the active vehicle or its files change, so pages holding loaded tune data reload.</summary>
    public event Action? VehicleChanged;

    public IReadOnlyList<VehicleProfile> Vehicles => _store.All;
    public VehicleProfile Vehicle => _store.Active;
    public string IniPath => _store.IniPath(Vehicle);
    public string MsqPath => _store.MsqPath(Vehicle);
    public string LogDir => _store.LogDir(Vehicle);
    public string TuneOutDir => _store.TuneOutDir(Vehicle);
    public bool HasIni => _store.HasIni(Vehicle);
    public bool HasMsq => _store.HasMsq(Vehicle);
    public bool Celsius => Vehicle.Celsius;
    public WMT.Core.Ini.OxygenMode Oxygen => Vehicle.Oxygen;
    public ThemeMode Mode { get => (ThemeMode)Preferences.Get("theme", 0); set { Preferences.Set("theme", (int)value); ApplyTheme(); Changed?.Invoke(); } }

    public AppModel()
    {
        _lib = new TuneLibrary(_store);
        MigrateSingleVehicleSettings();
        _controller.StateChanged += (s, m) => MainThread.BeginInvokeOnMainThread(() =>
        {
            LastMessage = m; _badge = LinkBadge.For(s, _demo, m);
            if (s is not LinkState.Streaming) Scene.State = Blank();
            Changed?.Invoke();
        });
        ApplyTheme(); ShowVehicle();
    }

    /// <summary>Earlier builds kept one set of settings. Move them into the first vehicle once.</summary>
    void MigrateSingleVehicleSettings()
    {
        var old = Preferences.Get("target", "");
        var legacyIni = Path.Combine(FileSystem.AppDataDirectory, "ms3.ini"); var legacyMsq = Path.Combine(FileSystem.AppDataDirectory, "tune.msq");
        if (_store.All.Count != 1 || _store.Active.Target.Length > 0 || (old.Length == 0 && !File.Exists(legacyIni))) return;
        var v = _store.Update(_store.Active with { Target = old, Celsius = Preferences.Get("celsius", true) });
        Directory.CreateDirectory(Path.GetDirectoryName(_store.IniPath(v))!);
        if (File.Exists(legacyIni)) File.Move(legacyIni, _store.IniPath(v), true);
        if (File.Exists(legacyMsq)) File.Move(legacyMsq, _store.MsqPath(v), true);
        Preferences.Remove("target");
    }

    DashboardState Blank() => DashboardState.From(_ => null, Vehicle.Dashboard, _badge);

    void ShowVehicle() { Scene.Subtitle = Vehicle.Name; Scene.State = Blank(); }

    public Theme CurrentTheme => Mode switch
    {
        ThemeMode.Daylight => Theme.Daylight,
        ThemeMode.Night => Theme.Dark,
        _ => Application.Current?.RequestedTheme == AppTheme.Light ? Theme.Daylight : Theme.Dark
    };
    void ApplyTheme() => Scene.Theme = CurrentTheme;

    // ---- vehicles (all refuse to change while connected: a car switch mid-stream would mix logs and limits) ----
    void RequireIdle() { if (Running) throw new InvalidOperationException("Stop the connection before changing vehicles."); }
    void Touched() { _history.Clear(); ShowVehicle(); Changed?.Invoke(); VehicleChanged?.Invoke(); }

    public void SwitchVehicle(string id) { RequireIdle(); _store.SetActive(id); Touched(); }
    public VehicleProfile AddVehicle(string name) { RequireIdle(); var v = _store.Create(name); Touched(); return v; }

    /// <summary>Create a project from the New Project form. Optionally start from another project's INI and tune.</summary>
    public async Task<VehicleProfile> CreateProjectAsync(VehicleProfile spec, VehicleProfile? copyFrom, Stream? baseIni, Stream? baseMsq)
    {
        await StopDemoForImportAsync();
        var v = _store.Create(spec.Name, spec);
        if (copyFrom != null) { v = _store.CopyFiles(copyFrom, v); if (_store.HasMsq(v)) _lib.Add(v, _store.MsqPath(v), "Copied from " + copyFrom.Name, TuneSource.Imported); }
        if (baseIni != null) v = _store.ImportIni(v, baseIni, v.Celsius);
        if (baseMsq != null) { v = _store.ImportMsq(v, baseMsq); _lib.Add(v, _store.MsqPath(v), "Base tune", TuneSource.Imported); }
        Touched(); return v;
    }

    /// <summary>Working copy for settings edits. Edits stay in memory until saved as a NEW tune version; the source file is never changed.</summary>
    public WMT.Core.Settings.SettingsEditor? SettingsEditor { get; private set; }
    public IReadOnlyDictionary<string, WMT.Core.Tuning.CurveDefinition> Curves { get; private set; } = new Dictionary<string, WMT.Core.Tuning.CurveDefinition>();
    IReadOnlyDictionary<string, WMT.Core.Tuning.ArrayInfo> _arrayInfo = new Dictionary<string, WMT.Core.Tuning.ArrayInfo>();

    /// <summary>A curve editor on the settings working copy (so earlier edits show). Throws InvalidDataException if the tune lacks the curve's arrays.</summary>
    public WMT.Core.Tuning.CurveEditor OpenCurve(string id)
        => new(Curves[id], (SettingsEditor ?? throw new InvalidOperationException("No settings loaded.")).Tune, _arrayInfo);

    /// <summary>Menus and dialogs from this project's INI, with values from its current tune. Null if either file is missing.</summary>
    public WMT.Core.Settings.SettingsView? LoadSettings()
    {
        SettingsEditor = null;
        if (!HasIni || !HasMsq) return null;
        var v = Vehicle;
        Curves = WMT.Core.Tuning.CurveDefinitions.Load(IniPath, v.Celsius, v.Oxygen);
        _arrayInfo = WMT.Core.Tuning.TableDefinitions.Load(IniPath, v.Celsius, v.Oxygen).Arrays; var def = WMT.Core.Settings.SettingsDefinition.Load(IniPath, v.Celsius, v.Oxygen);
        var consts = WMT.Core.Tuning.ConstantsDefinition.Load(IniPath, v.Celsius, v.Oxygen);
        var vals = WMT.Core.Tuning.MsqValues.Load(MsqPath);
        SettingsEditor = new(WMT.Core.Tuning.TuneFile.Load(MsqPath), consts, vals);
        return new(def, consts, vals);          // shares the editor's value dictionary, so shown values follow edits
    }

    /// <summary>Save the settings edits as a new "Edited" version and make it current. The previous tune stays in the list.</summary>
    public void SaveSettingsEdits()
    {
        RequireIdle();
        var ed = SettingsEditor ?? throw new InvalidOperationException("No settings loaded.");
        var tmp = Path.Combine(FileSystem.CacheDirectory, $"settings-{Guid.NewGuid():N}.msq"); ed.SaveAs(tmp);
        var e = _lib.Add(Vehicle, tmp, "Settings edit " + DateTime.Now.ToString("d MMM HH:mm"), TuneSource.Edited); File.Delete(tmp);
        _store.Update(_lib.MakeCurrent(Vehicle, e)); Touched();
    }

    /// <summary>What the car options would change in the current tune (nothing is changed yet).</summary>
    public StarterPlan PlanStarter() => StarterTune.Plan(TuneFile.Load(MsqPath), Vehicle.Car);

    /// <summary>Apply the plan as a NEW tune version and make it current. The base tune stays in the list.</summary>
    public void ApplyStarter(StarterPlan plan)
    {
        RequireIdle();
        var tune = TuneFile.Load(MsqPath); StarterTune.Apply(tune, plan);
        var tmp = Path.Combine(FileSystem.CacheDirectory, $"starter-{Guid.NewGuid():N}.msq"); tune.SaveAs(tmp);
        var e = _lib.Add(Vehicle, tmp, "Starter from car options", TuneSource.Starter); File.Delete(tmp);
        _store.Update(_lib.MakeCurrent(Vehicle, e)); Touched();
    }
    public VehicleProfile DuplicateVehicle() { RequireIdle(); var v = _store.Duplicate(Vehicle.Id); Touched(); return v; }
    public void DeleteVehicle() { RequireIdle(); _store.Delete(Vehicle.Id); Touched(); }
    public void SaveVehicle(VehicleProfile v) { RequireIdle(); _store.Update(v); Touched(); }
    /// <summary>Demo mode has no real link to protect, so importing simply ends the demo first. A live connection still blocks the import.</summary>
    async Task StopDemoForImportAsync()
    {
        if (_cts != null && _demo) { _cts.Cancel(); if (_runTask != null) await _runTask; }
        RequireIdle();
    }

    public async Task ImportIniAsync(Stream s) { await StopDemoForImportAsync(); _store.ImportIni(Vehicle, s, Vehicle.Celsius); Touched(); }
    public async Task ImportMsqAsync(Stream s)
    {
        await StopDemoForImportAsync(); _store.ImportMsq(Vehicle, s);
        _lib.Add(Vehicle, MsqPath, "Imported " + DateTime.Now.ToString("d MMM"), TuneSource.Imported);
        Touched();
    }

    // ---- tunes: every version stays in the library; one is "current" ----
    public IReadOnlyList<TuneEntry> TuneVersions => _lib.List(Vehicle);
    public void UseTune(TuneEntry e) { RequireIdle(); _store.Update(_lib.MakeCurrent(Vehicle, e)); Touched(); }
    public void DeleteTune(TuneEntry e) { RequireIdle(); _lib.Delete(Vehicle, e); Touched(); }
    public IReadOnlyList<TuneChange> CompareWithCurrent(TuneEntry e)
        => HasMsq ? TuneLibrary.Compare(MsqPath, _lib.PathOf(Vehicle, e)) : throw new InvalidOperationException("This vehicle has no current tune to compare with.");
    public TuneEntry AddEditedTune(string msqPath) { var e = _lib.Add(Vehicle, msqPath, "Edited " + DateTime.Now.ToString("d MMM HH:mm"), TuneSource.Edited); Touched(); return e; }
    public string TuneFilePath(TuneEntry e) => _lib.PathOf(Vehicle, e);

    /// <summary>Download the tune from the ECU (read-only). Stored as a new library entry; becomes current only if the vehicle has no tune yet.</summary>
    public async Task<TuneReadOutcome> ReadTuneFromEcuAsync(IProgress<TuneReadProgress> progress)
    {
        RequireIdle();
        var v = Vehicle; _demo = false; _cts = new CancellationTokenSource(); Changed?.Invoke();
        try
        {
            var tmp = Path.Combine(FileSystem.CacheDirectory, "ecu-read.msq");
            var o = await _controller.ReadTuneAsync(new ControllerOptions(IniPath, null, v.Celsius, v.Target, LogDir) { Oxygen = v.Oxygen, ReadTimeout = TimeSpan.FromSeconds(1.5) }, tmp, progress, _cts.Token);
            if (!o.Ok) return o;
            _lib.Add(v, tmp, "Read from ECU " + DateTime.Now.ToString("d MMM HH:mm"), TuneSource.ReadFromEcu);
            File.Delete(tmp);
            if (!HasMsq) _store.Update(_lib.MakeCurrent(Vehicle, _lib.List(Vehicle)[0]));
            return o;
        }
        finally { _cts = null; Touched(); }
    }

    public async Task StartAsync(string target)
    {
        if (_cts != null) return;
        var v = Vehicle;
        _demo = TransportTarget.Parse(target).Kind == TransportKind.Demo;
        _cts = new CancellationTokenSource(); Changed?.Invoke();
        var opts = new ControllerOptions(IniPath, HasMsq ? MsqPath : null, v.Celsius, target, LogDir)
        {
            Oxygen = v.Oxygen,
            LogFormat = WMT.Core.Logging.LogFormat.Msl,                  // TunerStudio/MegaLogViewer-style logs
            LogChannels = WMT.Core.Logging.LogProfiles.Essential          // includes load, AFR target and EGO correction for VE analysis
        };
        _runTask = _controller.RunAsync(opts, OnSample, _cts.Token);
        var sum = await _runTask;
        _cts = null; _runTask = null;
        LastMessage = sum.FinalState == LinkState.Failed ? sum.Error : $"Stopped. {sum.Rows} rows, {sum.Reconnects} reconnects.";
        Changed?.Invoke();
    }

    public void Stop() => _cts?.Cancel();

    void OnSample(LiveSample s)
    {
        if (!_throttle.ShouldUpdate()) return;           // redraw at ~10 Hz; the logger already has this sample
        var st = DashboardState.From(s.Frame.TryGet, Vehicle.Dashboard, _badge, _history);
        MainThread.BeginInvokeOnMainThread(() => { Scene.State = st; Changed?.Invoke(); });
    }
}
