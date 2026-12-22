using SkiaSharp;
using WMT.ClusterUi;
using WMT.Core;
using WMT.Core.Demo;
using WMT.Core.Diagnostics;
using WMT.Core.Ini;
using WMT.Core.Logging;
using WMT.Core.Protocol;
using WMT.Core.Settings;
using WMT.Core.Tuning;
using WMT.Core.Ui;
using WMT.Core.Vehicles;
using WMT.Core.Wizards;

namespace WMT.Cluster;

public enum AppPage { Drive, Pit, Tuner, Logger, Settings, Setup }

/// <summary>In-process glue: Core controller, vehicle store, cluster state. No IPC.</summary>
public sealed class ClusterRuntime
{
    readonly VehicleStore _store;
    readonly TuneLibrary _lib;
    readonly GrokSettingsStore _grokStore = new();
    readonly EcuController _controller = new(new DesktopTransportFactory());
    readonly IGrokTuneEvaluator _grok = new GrokTuneEvaluator(new XaiChatClient());
    readonly SampleHistory _history = new(180);
    readonly ClusterTrace _trace = new();
    readonly SampleThrottle _ui = new(TimeSpan.FromMilliseconds(16)); // ~60 Hz redraw budget; traces still take every sample
    readonly object _gate = new();
    CancellationTokenSource? _cts;
    Task? _run;
    bool _demo;
    LinkBadge _badge = new(LinkKind.Offline, "OFFLINE");
    double _t0 = Environment.TickCount64 / 1000.0;
    public object Sync => _gate;

    public ClusterPainter Cluster { get; } = new();
    public TablePainter Table { get; } = new();
    public TriggerLogPainter Logger { get; } = new();
    public AppPage Page { get; set; } = AppPage.Drive;
    public string? LastMessage { get; private set; }
    public bool Running => _cts != null;
    public event Action? Changed;

    public ClusterRuntime()
    {
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WindwardTuner", "vehicles");
        _store = new VehicleStore(root);
        _lib = new TuneLibrary(_store);
        _controller.StateChanged += (s, m) =>
        {
            try
            {
                lock (_gate)
                {
                    LastMessage = m;
                    _badge = LinkBadge.For(s, _demo, m);
                    if (s is not LinkState.Streaming) ApplyBlank();
                }
                RaiseChanged();
            }
            catch (Exception ex) { Report(ex, "Connection state update failed."); }
        };
        ApplyBlank();
        ApplyTheme();
    }

    public VehicleProfile Vehicle => _store.Active;
    public IReadOnlyList<VehicleProfile> Vehicles => _store.All;
    public string IniPath => _store.IniPath(Vehicle);
    public string MsqPath => _store.MsqPath(Vehicle);
    public string LogDir => _store.LogDir(Vehicle);
    public bool HasIni => _store.HasIni(Vehicle);
    public bool HasMsq => _store.HasMsq(Vehicle);
    public IReadOnlyList<TuneEntry> TuneVersions => _lib.List(Vehicle);

    public ClusterTheme CurrentTheme => Vehicle.Theme switch
    {
        "Daylight" => ClusterTheme.Daylight,
        "Auto" => ClusterTheme.Night,
        _ => ClusterTheme.Night
    };

    void ApplyTheme()
    {
        Cluster.Theme = CurrentTheme;
        Table.Theme = CurrentTheme;
        Logger.Theme = CurrentTheme;
        Cluster.VehicleName = Vehicle.Name;
        Cluster.ShowLambda = Vehicle.ShowLambda;
    }

    void ApplyBlank()
    {
        Cluster.State = ClusterState.From(_ => null, Vehicle.Dashboard, _badge);
        Cluster.Mode = Page == AppPage.Pit ? ClusterMode.Pit : ClusterMode.Drive;
        Cluster.PitTable = Table;
    }

    public void SetPage(AppPage page)
    {
        lock (_gate)
        {
            Page = page;
            Cluster.Mode = page == AppPage.Pit ? ClusterMode.Pit : ClusterMode.Drive;
            Cluster.PitTable = Table;
        }
        RaiseChanged();
    }

    public void SaveVehicle(VehicleProfile v) { _store.Update(v); lock (_gate) { ApplyTheme(); ApplyBlank(); } RaiseChanged(); }
    public void SwitchVehicle(string id) { if (Running) throw new InvalidOperationException("Stop the connection first."); _store.SetActive(id); _history.Clear(); _trace.Clear(); lock (_gate) { ApplyTheme(); ApplyBlank(); } RaiseChanged(); }

    public void ImportIni(Stream s) { _store.ImportIni(Vehicle, s, Vehicle.Celsius); RaiseChanged(); }
    public void ImportMsq(Stream s) { _store.ImportMsq(Vehicle, s); _lib.Add(Vehicle, MsqPath, "Imported", TuneSource.Imported); ReloadTable(); RaiseChanged(); }

    public async Task StartAsync(string target)
    {
        if (_cts != null) return;
        try
        {
            var v = Vehicle;
            _demo = TransportTarget.Parse(string.IsNullOrWhiteSpace(target) ? "demo" : target).Kind == TransportKind.Demo;
            _cts = new CancellationTokenSource();
            _history.Clear(); _trace.Clear();
            _t0 = Environment.TickCount64 / 1000.0;
            RaiseChanged();
            var opts = new ControllerOptions(IniPath, HasMsq ? MsqPath : null, v.Celsius, string.IsNullOrWhiteSpace(target) ? "demo" : target, LogDir)
            {
                Oxygen = v.Oxygen,
                LogFormat = WMT.Core.Logging.LogFormat.Msl,
                LogChannels = WMT.Core.Logging.LogProfiles.Essential
            };
            Directory.CreateDirectory(LogDir);
            var run = _controller.RunAsync(opts, OnSample, _cts.Token);
            _run = run;
            var sum = await run;
            LastMessage = sum.FinalState == LinkState.Failed ? sum.Error : $"Stopped. {sum.Rows} rows.";
        }
        catch (Exception ex)
        {
            Report(ex, "Could not start the session.");
        }
        finally
        {
            _cts = null; _run = null;
            RaiseChanged();
        }
    }

    public void Stop()
    {
        try { _cts?.Cancel(); }
        catch (Exception ex) { Report(ex, "Stop failed."); }
    }

    void OnSample(LiveSample s)
    {
        try
        {
            double t = Environment.TickCount64 / 1000.0 - _t0;
            // Every sample feeds the timestamped trace. UI invalidate is capped near 60 Hz.
            ClusterState st;
            lock (_gate)
            {
                st = ClusterState.From(s.Frame.TryGet, Vehicle.Dashboard, _badge, s.Issues, _history, _trace, t);
                Table.View.Live = st.LiveRpm is { } rpm && st.LiveLoad is { } ld ? (rpm, ld) : null;
                Cluster.State = st;
            }
            if (!_ui.ShouldUpdate()) return;
            RaiseChanged();
        }
        catch (Exception ex) { Report(ex, "Live sample update failed."); }
    }

    public string? LastLogPath
    {
        get
        {
            try
            {
                if (!Directory.Exists(LogDir)) return null;
                return Directory.GetFiles(LogDir, "*.msl").Concat(Directory.GetFiles(LogDir, "*.csv")).OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                CrashLog.Write("ClusterRuntime.LastLogPath", ex);
                return null;
            }
        }
    }

    public TuneFile? Tune { get; private set; }
    public TableEditor? Editor { get; private set; }
    public IReadOnlyList<TableDefinition> Tables { get; private set; } = [];
    public IReadOnlyDictionary<string, ArrayInfo> Arrays { get; private set; } = new Dictionary<string, ArrayInfo>();
    public EcuDefinition? Ecu { get; private set; }
    public VeTuneResult? Analysis { get; private set; }
    public HashSet<(int R, int C)> Accepted { get; } = [];
    public GrokTuneEvaluation? GrokEval { get; private set; }
    public HashSet<(int R, int C)> GrokAccepted { get; } = [];
    public GrokSettings GrokSettings => _grokStore.Load();
    public ToothLogCapture? ToothCapture { get; private set; }
    public TriggerLogCapture? TriggerCapture { get; private set; }
    public CompositeLogCapture? CompositeCapture { get; private set; }
    public SettingsEditor? Settings { get; private set; }
    public SettingsView? SettingsView { get; private set; }
    public IReadOnlyDictionary<string, CurveDefinition> Curves { get; private set; } = new Dictionary<string, CurveDefinition>();

    public void ReloadTable()
    {
        Tune = null; Editor = null; Analysis = null; Accepted.Clear();
        try
        {
            if (!HasIni || !HasMsq) { LoadDemoTable(); return; }
            var v = Vehicle;
            (Tables, Arrays) = TableDefinitions.Load(IniPath, v.Celsius, v.Oxygen);
            Ecu = EcuDefinition.Load(IniPath, v.Celsius, v.Oxygen);
            Tune = TuneFile.Load(MsqPath);
            var ve = Tables.FirstOrDefault(d => d.Id == "veTable1Tbl") ?? Tables.FirstOrDefault(d => Tune.Has(d.ZBins));
            if (ve != null) OpenTable(ve);
            else LoadDemoTable();
            Curves = CurveDefinitions.Load(IniPath, v.Celsius, v.Oxygen);
            var consts = ConstantsDefinition.Load(IniPath, v.Celsius, v.Oxygen);
            var vals = MsqValues.Load(MsqPath);
            Settings = new SettingsEditor(TuneFile.Load(MsqPath), consts, vals);
            SettingsView = new SettingsView(SettingsDefinition.Load(IniPath, v.Celsius, v.Oxygen), consts, vals);
        }
        catch (Exception ex)
        {
            Report(ex, "Could not load the tune table.");
            LoadDemoTable();
        }
    }

    void LoadDemoTable()
    {
        var rpmBins = new double[] { 700, 900, 1200, 1400, 1700, 2000, 2400, 2800, 3200, 3600, 4000, 4500, 5000, 5600, 6200, 7000 };
        var loadBins = new double[] { 25, 30, 35, 40, 50, 60, 70, 80, 90, 100, 110, 120, 140, 160, 190, 220 };
        var z = new double[256];
        for (int r = 0; r < 16; r++) for (int c = 0; c < 16; c++) z[r * 16 + c] = Math.Round(28 + r * 2.9 + 22 * Math.Exp(-Math.Pow((c - 9) / 4.5, 2)), 1);
        var tbl = new TuneTable { Def = new("veTable1Tbl", "Fuel VE Table 1 (demo)", "frpm_table1", "rpm", "fmap_table1", "fuelload", "veTable1", null, null), XBins = rpmBins, YBins = loadBins, Z = z, Digits = 1, Min = 0, Max = 400, Units = "%" };
        Editor = new TableEditor(tbl);
        Table.View.Table = Editor.Table;
        Table.View.Selection = CellRange.One(5, 5);
    }

    public void OpenTable(TableDefinition def)
    {
        if (Tune == null) return;
        if (Editor is { Dirty: true }) Editor.CommitTo(Tune);
        var t = TuneTable.From(def, Tune, Arrays);
        Editor = new TableEditor(t);
        Table.View.Table = Editor.Table;
        Table.View.Selection = CellRange.One(0, 0);
        Table.View.Evidence = null;
        Analysis = null; Accepted.Clear();
        GrokEval = null; GrokAccepted.Clear();
    }

    public void AnalyseLogs(IEnumerable<string> paths, VeTuneOptions? opt = null)
    {
        if (Editor == null) throw new InvalidOperationException("Load a VE table first.");
        Ecu ??= DemoDefinition.Load(Vehicle.Celsius);
        var logs = paths.Select(p => (LogData.Load(p), Ecu, Vehicle.Celsius));
        Analysis = VeTuneEngine.AnalyzeLogs(Editor.Table, logs, opt);
        Table.View.Evidence = Analysis.Cells;
        Table.View.ShowCoverage = true;
        Accepted.Clear();
        foreach (var c in Analysis.Cells.Where(c => c.Confidence >= Confidence.Medium)) Accepted.Add((c.Row, c.Col));
        Table.View.Accepted.Clear();
        foreach (var a in Accepted) Table.View.Accepted.Add(a);
        GrokEval = null; GrokAccepted.Clear();
    }

    public void ApplyAccepted()
    {
        if (Editor == null || Analysis == null) return;
        VeTuneEngine.ApplyAccepted(Editor, Analysis.Cells.Where(c => Accepted.Contains((c.Row, c.Col))));
        Table.View.Table = Editor.Table;
        Table.View.ShowCoverage = false;
        Table.View.Evidence = null;
        GrokEval = null; GrokAccepted.Clear();
    }

    public async Task EvaluateWithGrokAsync()
    {
        if (Editor == null || Analysis == null) throw new InvalidOperationException("Analyse a drive log first.");
        var settings = _grokStore.Load() with { MaxChangePercent = _grokStore.Load().MaxChangePercent };
        GrokEval = await _grok.EvaluateAsync(new(Vehicle, Editor.Table, Analysis, settings.MaxChangePercent), settings);
        LastMessage = GrokEval.Status;
        GrokAccepted.Clear();
        if (GrokEval.Ok)
            foreach (var a in GrokEval.Adjustments.Where(a => a.Action != GrokCellAction.Reject))
                GrokAccepted.Add((a.Row, a.Col));
        RaiseChanged();
    }

    public void ToggleGrokCell(int row, int col)
    {
        var key = (row, col);
        if (!GrokAccepted.Add(key)) GrokAccepted.Remove(key);
        RaiseChanged();
    }

    public void ApplyGrokAccepted()
    {
        if (Editor == null || GrokEval == null || !GrokEval.Ok) return;
        GrokTuneEvaluator.ApplyAccepted(Editor, GrokEval.Adjustments.Where(a => GrokAccepted.Contains((a.Row, a.Col))));
        Table.View.Table = Editor.Table;
        Table.View.ShowCoverage = false;
        Table.View.Evidence = null;
        LastMessage = "Grok-reviewed cells applied to the working copy. Save a new .msq. ECU not written.";
        RaiseChanged();
    }

    public void SaveGrokSettings(GrokSettings settings)
    {
        _grokStore.Save(settings);
        LastMessage = GrokSettingsStore.StatusText(settings);
        RaiseChanged();
    }

    public string TestGrokSettings()
    {
        var s = _grokStore.Load();
        LastMessage = GrokSettingsStore.StatusText(s);
        RaiseChanged();
        return LastMessage;
    }

    public void CaptureDemoLogs(bool syncLoss = true)
    {
        ToothCapture = FakeTriggerLog.Tooth(syncLoss: syncLoss);
        TriggerCapture = FakeTriggerLog.Trigger();
        CompositeCapture = FakeTriggerLog.Composite(syncLoss: syncLoss);
        ShowLoggerCapture();
        LastMessage = "DEMO · SIMULATED tooth and composite capture. Not a real ECU.";
        RaiseChanged();
    }

    public async Task CaptureLiveLogsAsync()
    {
        if (Running) throw new InvalidOperationException("Stop the live session before a diagnostic logger capture.");
        var target = TransportTarget.Parse(string.IsNullOrWhiteSpace(Vehicle.Target) ? "demo" : Vehicle.Target);
        if (target.Kind == TransportKind.Demo) { CaptureDemoLogs(); return; }
        if (!HasIni) throw new InvalidOperationException("Import an INI first.");
        var def = EcuDefinition.Load(IniPath, Vehicle.Celsius, Vehicle.Oxygen);
        await using var transport = new DesktopTransportFactory().Create(target);
        var session = new Ms3Session(transport, def);
        await session.ConnectAsync();
        var log = new DiagnosticLogger(session);
        ToothCapture = await log.CaptureToothAsync();
        TriggerCapture = await log.CaptureTriggerAsync();
        CompositeCapture = await log.CaptureCompositeAsync();
        ShowLoggerCapture();
        LastMessage = "Diagnostic logger pages read with 'r' only. Tooth/composite start sequencing still needs on-car verification.";
        RaiseChanged();
    }

    public void SetLoggerMode(TriggerViewMode mode)
    {
        Logger.View.Mode = mode;
        ClampLoggerWindow();
        RaiseChanged();
    }

    public void PanLogger(int delta)
    {
        int n = LoggerFrameCount();
        int maxStart = Math.Max(0, n - 1);
        Logger.View.WindowStart = Math.Clamp(Logger.View.WindowStart + delta, 0, maxStart);
        ClampLoggerWindow();
        RaiseChanged();
    }

    public void ZoomLogger(bool inward)
    {
        Logger.View.WindowCount = Math.Clamp(Logger.View.WindowCount + (inward ? -16 : 16), 16, 240);
        ClampLoggerWindow();
        RaiseChanged();
    }

    int LoggerFrameCount() => Logger.View.Mode == TriggerViewMode.Tooth ? ToothCapture?.Frames.Count ?? 0 : CompositeCapture?.Frames.Count ?? 0;

    void ClampLoggerWindow()
    {
        int n = LoggerFrameCount();
        if (n <= 0) { Logger.View.WindowStart = 0; return; }
        int span = Math.Min(Math.Max(1, Logger.View.WindowCount), n);
        int maxStart = Math.Max(0, n - span);
        Logger.View.WindowStart = Math.Clamp(Logger.View.WindowStart, 0, maxStart);
    }

    public string ExportLoggerCsv()
    {
        Directory.CreateDirectory(LogDir);
        string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        bool demo = ToothCapture?.Simulated == true || CompositeCapture?.Simulated == true;
        string prefix = demo ? "demo-" : "wmt-";
        if (Logger.View.Mode == TriggerViewMode.Tooth)
        {
            if (ToothCapture == null) throw new InvalidOperationException("No tooth capture to export.");
            var path = Path.Combine(LogDir, $"{prefix}tooth-{stamp}.csv");
            TriggerLogCsv.Write(path, TriggerLogCsv.Tooth(ToothCapture));
            LastMessage = "Exported " + path;
            RaiseChanged();
            return path;
        }
        if (CompositeCapture == null) throw new InvalidOperationException("No composite capture to export.");
        var cpath = Path.Combine(LogDir, $"{prefix}composite-{stamp}.csv");
        TriggerLogCsv.Write(cpath, TriggerLogCsv.Composite(CompositeCapture));
        LastMessage = "Exported " + cpath;
        RaiseChanged();
        return cpath;
    }

    void ShowLoggerCapture()
    {
        Logger.View.Tooth = ToothCapture;
        Logger.View.Trigger = TriggerCapture;
        Logger.View.Composite = CompositeCapture;
        Logger.View.Simulated = ToothCapture?.Simulated == true || CompositeCapture?.Simulated == true;
        Logger.View.WindowStart = 0;
        ClampLoggerWindow();
    }

    public string SaveTuneCopy()
    {
        if (Editor == null) throw new InvalidOperationException("Nothing to save.");
        if (Tune == null)
            throw new InvalidOperationException("Import an INI and tune in Setup before saving a .msq copy. The demo table is a working preview only.");
        Editor.CommitTo(Tune);
        var tmp = Path.Combine(Path.GetTempPath(), $"wmt-{Guid.NewGuid():N}.msq");
        Tune.SaveAs(tmp);
        var e = _lib.Add(Vehicle, tmp, "Edited " + DateTime.Now.ToString("d MMM HH:mm"), TuneSource.Edited);
        File.Delete(tmp);
        return _lib.PathOf(Vehicle, e);
    }

    public void DrawCluster(SKCanvas canvas, int w, int h) { lock (_gate) Cluster.Draw(canvas, w, h); }
    public void DrawTable(SKCanvas canvas, int w, int h) { lock (_gate) Table.Draw(canvas, w, h); }
    public void DrawLogger(SKCanvas canvas, int w, int h) { lock (_gate) Logger.Draw(canvas, w, h); }

    void RaiseChanged()
    {
        try { Changed?.Invoke(); }
        catch (Exception ex) { CrashLog.Write("ClusterRuntime.Changed", ex); }
    }

    void Report(Exception ex, string fallback)
    {
        CrashLog.Write("ClusterRuntime", ex, fallback);
        LastMessage = string.IsNullOrWhiteSpace(ex.Message) ? fallback : ex.Message;
        RaiseChanged();
    }
}

sealed class DesktopTransportFactory : ITransportFactory
{
    public IEcuTransport Create(TransportTarget t) => t.Kind switch
    {
        TransportKind.Tcp => new TcpTransport(t.Name, t.Port),
        TransportKind.Serial => new WMT.Transports.Serial.SerialPortTransport(t.Name, t.Port == 0 ? 115200 : t.Port),
        _ => throw new FatalLinkException("Use a serial port (com:COM3 or serial:/dev/ttyUSB0), a TCP bridge, or demo.")
    };
}
