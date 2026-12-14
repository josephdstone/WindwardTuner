using WMT.Core.Ini;
using WMT.Core.Tuning;
using WMT.Ui;

namespace WMT.App;

/// <summary>
/// Offline tune editor and VE analysis. Works on the imported .msq and saves to a NEW file; it never talks to the ECU.
/// (Unverified: written without a MAUI build. The editing, analysis and rendering it calls are unit-tested.)
/// </summary>
public partial class TunePage : ContentPage
{
    readonly AppModel _m;
    readonly TableScene _scene = new();
    TuneFile? _tune; IReadOnlyList<TableDefinition> _defs = []; IReadOnlyDictionary<string, ArrayInfo> _arrays = new Dictionary<string, ArrayInfo>();
    EcuDefinition? _ecu; TableEditor? _ed; VeAnalysis? _analysis;
    int _selR, _selC;

    public TunePage(AppModel m)
    {
        InitializeComponent(); _m = m; Canvas.Drawable = _scene;
        m.VehicleChanged += () => { _tune = null; _ed = null; _scene.Table = null; _scene.Suggestions = null; TablePicker.ItemsSource = null; Status.Text = ""; Info.Text = ""; if (IsLoaded) OnAppearing(); Canvas.Invalidate(); };
        m.Changed += () => { _scene.Theme = m.CurrentTheme; BackgroundColor = Color.FromRgba(m.CurrentTheme.Bg0.ToRgbaString()); Canvas.Invalidate(); };
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        if (_tune != null) return;
        if (!File.Exists(_m.IniPath) || !File.Exists(_m.MsqPath)) { Status.Text = $"Import {_m.Vehicle.Name}'s INI and tune in Setup first."; return; }
        try
        {
            (_defs, _arrays) = TableDefinitions.Load(_m.IniPath, _m.Celsius, OxygenMode.WidebandAfr);
            _ecu = EcuDefinition.Load(_m.IniPath, _m.Celsius, OxygenMode.WidebandAfr);
            _tune = TuneFile.Load(_m.MsqPath);
            var usable = _defs.Where(d => _tune.Has(d.ZBins) && _tune.Has(d.XBins) && _tune.Has(d.YBins)).ToList();
            _defs = usable; TablePicker.ItemsSource = usable.Select(d => d.Title).ToList();
            if (usable.Count > 0) TablePicker.SelectedIndex = Math.Max(0, usable.FindIndex(d => d.Id == "veTable1Tbl"));
        }
        catch (Exception e) when (e is IOException or InvalidDataException or System.Xml.XmlException) { Status.Text = e.Message; }
    }

    void OnTable(object? s, EventArgs e)
    {
        if (_tune == null || TablePicker.SelectedIndex < 0) return;
        if (_ed is { Dirty: true }) _ed.CommitTo(_tune);                       // keep edits to the table we are leaving
        try
        {
            var t = TuneTable.From(_defs[TablePicker.SelectedIndex], _tune, _arrays);
            _ed = new TableEditor(t); _analysis = null; ApplyBtn.IsEnabled = false;
            _scene.Table = _ed.Table; _scene.Suggestions = null; _selR = _selC = 0; Select();
        }
        catch (InvalidDataException ex) { Status.Text = ex.Message; }
    }

    void OnTouch(object? s, TouchEventArgs e)
    {
        if (e.Touches.Length > 0 && _scene.TryCellAt(e.Touches[0], out int r, out int c)) { _selR = r; _selC = c; Select(); }
    }

    void Select()
    {
        if (_ed == null) return;
        _scene.Selection = CellRange.One(_selR, _selC);
        var t = _ed.Table;
        Info.Text = $"{t.Def.XChannel} {t.XBins[_selC]:F0}  ·  {t.Def.YChannel} {t.YBins[_selR]:F0}  ·  {t[_selR, _selC].ToString("F" + t.Digits)} {t.Units}";
        Status.Text = _ed.Dirty ? $"{_ed.Diff().Count} cells changed" : "No changes";
        _scene.Changed = _ed.Diff().Select(d => (d.Row, d.Col)).ToList();
        Canvas.Invalidate();
    }

    void OnPlus(object? s, EventArgs e) { _ed?.ScalePercent(CellRange.One(_selR, _selC), 1); Select(); }
    void OnMinus(object? s, EventArgs e) { _ed?.ScalePercent(CellRange.One(_selR, _selC), -1); Select(); }
    void OnSmooth(object? s, EventArgs e) { _ed?.Smooth(CellRange.One(_selR, _selC)); Select(); }
    void OnUndo(object? s, EventArgs e) { _ed?.Undo(); Select(); }

    async void OnAnalyse(object? s, EventArgs e)
    {
        if (_ed == null || _ecu == null) return;
        if (_ed.Table.Def.Id != "veTable1Tbl") { await DisplayAlert("VE only", "Analysis proposes changes for the main VE table. Pick 'Fuel VE Table 1'.", "OK"); return; }
        var pick = await FilePicker.Default.PickAsync();
        if (pick == null) return;
        try
        {
            using var ms = new MemoryStream(); using (var src = await pick.OpenReadAsync()) await src.CopyToAsync(ms);
            var tmp = Path.Combine(FileSystem.CacheDirectory, "analyse.log"); await File.WriteAllBytesAsync(tmp, ms.ToArray());
            var samples = VeAnalyzer.SamplesFrom(LogData.Load(tmp), _ecu, _m.Celsius);
            _analysis = VeAnalyzer.Analyze(_ed.Table, samples);
            _scene.Suggestions = _analysis.Suggestions.Where(x => x.Confidence >= Confidence.Medium).ToList();
            ApplyBtn.IsEnabled = _scene.Suggestions.Count > 0;
            Status.Text = $"{_analysis.Used}/{_analysis.Total} samples used, {_scene.Suggestions.Count} suggestions";
            Canvas.Invalidate();
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException) { await DisplayAlert("Cannot analyse", ex.Message, "OK"); }
    }

    void OnApply(object? s, EventArgs e)
    {
        if (_ed == null || _analysis == null) return;
        VeAnalyzer.Apply(_ed, _analysis); _scene.Suggestions = null; ApplyBtn.IsEnabled = false; Select();
    }

    async void OnSave(object? s, EventArgs e)
    {
        if (_tune == null || _ed == null) return;
        _ed.CommitTo(_tune);
        var tmp = Path.Combine(FileSystem.CacheDirectory, $"edited-{Guid.NewGuid():N}.msq");
        _tune.SaveAs(tmp);
        var entry = _m.AddEditedTune(tmp); File.Delete(tmp);                                  // kept in this vehicle's tune list
        await Share.Default.RequestAsync(new ShareFileRequest("Edited tune", new ShareFile(_m.TuneFilePath(entry))));
        Status.Text = "Saved as a new version in Setup > Tunes. The original is untouched. Load it into your ECU yourself.";
    }
}
