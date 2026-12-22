using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using WMT.ClusterUi;
using WMT.Core.Tuning;
using WMT.Core.Wizards;

namespace WMT.Cluster;

public partial class MainView : UserControl
{
    readonly ClusterRuntime _rt;
    readonly SkiaCanvas _cluster = new();
    readonly SkiaCanvas _table = new();
    readonly DispatcherTimer _tick;
    readonly TextBlock _status = new() { Foreground = Brushes.LightGray, Margin = new(8), TextWrapping = TextWrapping.Wrap };
    readonly StackPanel _tunerSide = new() { Spacing = 8, Margin = new(8) };
    readonly StackPanel _settingsBody = new() { Spacing = 8, Margin = new(12) };
    readonly StackPanel _setupBody = new() { Spacing = 8, Margin = new(12) };
    bool _driveChromeHidden;
    CellRange? _dragStart;
    bool _panning;
    Avalonia.Point _panFrom;
    float _panX0, _panY0;

    public MainView() : this(new ClusterRuntime()) { }

    public MainView(ClusterRuntime rt)
    {
        InitializeComponent();
        _rt = rt;
        _cluster.Paint = (c, w, h) => { _rt.Cluster.Draw(c, w, h); };
        _table.Paint = (c, w, h) => { _rt.Table.Draw(c, w, h); };
        _table.PointerPressed += OnTableDown;
        _table.PointerMoved += OnTableMove;
        _table.PointerReleased += (_, _) => { _panning = false; _dragStart = null; };
        _table.PointerWheelChanged += OnWheel;
        _rt.Changed += () => Dispatcher.UIThread.Post(Refresh);
        _tick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        _tick.Tick += (_, _) => { _cluster.InvalidateVisual(); _table.InvalidateVisual(); };
        _tick.Start();
        BuildTuner(); BuildSettings(); BuildSetup();
        Show(AppPage.Drive);
        _rt.ReloadTable();
    }

    void Refresh()
    {
        bool hideChrome = _rt.Page == AppPage.Drive && _rt.Running && _driveChromeHidden;
        NavBar.IsVisible = true;
        BtnDrive.IsVisible = BtnPit.IsVisible = BtnTuner.IsVisible = BtnSettings.IsVisible = BtnSetup.IsVisible = !hideChrome;
        BtnDemo.IsVisible = BtnConnect.IsVisible = !hideChrome;
        BtnMenu.IsVisible = hideChrome;
        _cluster.InvalidateVisual(); _table.InvalidateVisual();
        _status.Text = _rt.LastMessage ?? "";
        BtnConnect.Content = _rt.Running ? "Stop" : "Connect";
    }

    void Show(AppPage page)
    {
        _rt.SetPage(page);
        Body.Children.Clear();
        _driveChromeHidden = page == AppPage.Drive;
        switch (page)
        {
            case AppPage.Drive:
            case AppPage.Pit:
                Body.Children.Add(_cluster);
                break;
            case AppPage.Tuner:
                var split = new Grid { ColumnDefinitions = new ColumnDefinitions("*,320") };
                split.Children.Add(_table);
                var scroll = new ScrollViewer { Content = _tunerSide };
                Grid.SetColumn(scroll, 1); split.Children.Add(scroll);
                Body.Children.Add(split);
                RefreshTunerSide();
                break;
            case AppPage.Settings:
                Body.Children.Add(new ScrollViewer { Content = _settingsBody });
                RefreshSettings();
                break;
            case AppPage.Setup:
                Body.Children.Add(new ScrollViewer { Content = _setupBody });
                RefreshSetup();
                break;
        }
        Refresh();
    }

    void OnNav(object? s, RoutedEventArgs e)
    {
        if (s is Button { Tag: string tag } && Enum.TryParse<AppPage>(tag, out var p)) Show(p);
    }

    void OnFullDrive(object? s, RoutedEventArgs e) { _driveChromeHidden = true; Show(AppPage.Drive); }
    void OnShowMenu(object? s, RoutedEventArgs e) { _driveChromeHidden = false; Refresh(); }

    async void OnDemo(object? s, RoutedEventArgs e)
    {
        if (_rt.Running) return;
        Show(AppPage.Drive);
        await _rt.StartAsync("demo");
    }

    async void OnConnect(object? s, RoutedEventArgs e)
    {
        if (_rt.Running) { _rt.Stop(); return; }
        var target = string.IsNullOrWhiteSpace(_rt.Vehicle.Target) ? "demo" : _rt.Vehicle.Target;
        await _rt.StartAsync(target);
    }

    void BuildTuner()
    {
        _tunerSide.Children.Add(new TextBlock { Text = "Guided VE workshop", FontSize = 18, FontWeight = FontWeight.Bold, Foreground = Brushes.White });
        _tunerSide.Children.Add(_status);
        void B(string label, Action a)
        {
            var b = new Button { Content = label, MinHeight = 48, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch };
            b.Click += (_, _) => { try { a(); RefreshTunerSide(); _table.InvalidateVisual(); } catch (Exception ex) { _status.Text = ex.Message; } };
            _tunerSide.Children.Add(b);
        }
        B("−1%", () => { if (_rt.Editor != null && _rt.Table.View.Selection is { } sel) _rt.Editor.ScalePercent(sel, -1); SyncTable(); });
        B("+1%", () => { if (_rt.Editor != null && _rt.Table.View.Selection is { } sel) _rt.Editor.ScalePercent(sel, 1); SyncTable(); });
        B("Smooth selection", () => { if (_rt.Editor != null && _rt.Table.View.Selection is { } sel) _rt.Editor.Smooth(sel); SyncTable(); });
        B("Interpolate selection", () => { if (_rt.Editor != null && _rt.Table.View.Selection is { } sel) _rt.Editor.Interpolate(sel); SyncTable(); });
        B("Undo", () => { _rt.Editor?.Undo(); SyncTable(); });
        B("Redo", () => { _rt.Editor?.Redo(); SyncTable(); });
        B("Analyse last drive log", () =>
        {
            var p = _rt.LastLogPath ?? throw new InvalidOperationException("No drive log yet. Connect or run demo first.");
            _rt.AnalyseLogs([p]);
        });
        B("Smooth proposals (optional)", () =>
        {
            if (_rt.Editor == null || _rt.Analysis == null) return;
            var sm = VeTuneEngine.SmoothProposals(_rt.Editor.Table, _rt.Analysis.Cells);
            _rt.Table.View.Evidence = sm;
        });
        B("Apply accepted cells", () => _rt.ApplyAccepted());
        B("Save as new .msq copy", () => { var path = _rt.SaveTuneCopy(); _status.Text = "Saved " + path + ". Original untouched. ECU not written."; });
        B("Toggle coverage map", () => _rt.Table.View.ShowCoverage = !_rt.Table.View.ShowCoverage);
        B("Reset zoom", () => { _rt.Table.View.Zoom = 1; _rt.Table.View.PanX = _rt.Table.View.PanY = 0; });
    }

    void SyncTable() { if (_rt.Editor != null) _rt.Table.View.Table = _rt.Editor.Table; }

    void RefreshTunerSide()
    {
        if (_rt.Analysis is { } a)
        {
            _status.Text = $"{a.Used}/{a.Total} samples used. Rejects: " +
                string.Join(", ", a.Rejected.Select(kv => kv.Key + " " + kv.Value));
            if (_rt.Table.View.Selection is { } sel && a.Cells.FirstOrDefault(c => c.Row == sel.Row0 && c.Col == sel.Col0) is { } cell)
                _status.Text += $"\nCell {cell.Current:0.0} → {cell.Proposed:0.0} ({(cell.Proposed - cell.Current) / Math.Max(0.1, cell.Current) * 100:0.0}%), {cell.Confidence}, hits {cell.Hits}, dwell {cell.OccupancySeconds:0.00}s";
        }
        else if (_rt.Editor != null && _rt.Table.View.Selection is { } s)
            _status.Text = $"Selected {_rt.Editor.Table[s.Row0, s.Col0]:0.0}  ·  {_rt.Editor.Diff().Count} cells changed";
    }

    void OnTableDown(object? s, PointerPressedEventArgs e)
    {
        var p = e.GetPosition(_table);
        var pt = e.GetCurrentPoint(_table);
        if (pt.Properties.IsRightButtonPressed || e.KeyModifiers.HasFlag(KeyModifiers.Shift))
        { _panning = true; _panFrom = p; _panX0 = _rt.Table.View.PanX; _panY0 = _rt.Table.View.PanY; return; }
        if (_rt.Table.TryCellAt((float)p.X, (float)p.Y, out int r, out int c))
        {
            _dragStart = CellRange.One(r, c);
            _rt.Table.View.Selection = _dragStart;
            if (_rt.Analysis != null)
            {
                var key = (r, c);
                if (!_rt.Accepted.Add(key)) _rt.Accepted.Remove(key);
                _rt.Table.View.Accepted.Clear();
                foreach (var a in _rt.Accepted) _rt.Table.View.Accepted.Add(a);
            }
            RefreshTunerSide();
        }
    }

    void OnTableMove(object? s, PointerEventArgs e)
    {
        var p = e.GetPosition(_table);
        if (_panning)
        {
            _rt.Table.View.PanX = _panX0 + (float)(p.X - _panFrom.X);
            _rt.Table.View.PanY = _panY0 + (float)(p.Y - _panFrom.Y);
            return;
        }
        if (_dragStart is { } start && e.GetCurrentPoint(_table).Properties.IsLeftButtonPressed &&
            _rt.Table.TryCellAt((float)p.X, (float)p.Y, out int r, out int c))
            _rt.Table.View.Selection = new CellRange(start.Row0, start.Col0, r, c);
    }

    void OnWheel(object? s, PointerWheelEventArgs e)
    {
        _rt.Table.View.Zoom = Math.Clamp(_rt.Table.View.Zoom * (e.Delta.Y > 0 ? 1.1f : 0.9f), 0.6f, 4f);
    }

    void BuildSettings()
    {
        _settingsBody.Children.Add(new TextBlock { Text = "Settings and wizards", FontSize = 20, FontWeight = FontWeight.Bold, Foreground = Brushes.White });
        _settingsBody.Children.Add(new TextBlock { Text = "Edits stay in a working copy and save as a new .msq. Nothing is written to the ECU.", Foreground = Brushes.LightGray, TextWrapping = TextWrapping.Wrap });
    }

    void RefreshSettings()
    {
        while (_settingsBody.Children.Count > 2) _settingsBody.Children.RemoveAt(2);
        if (!_rt.HasIni || !_rt.HasMsq) { _settingsBody.Children.Add(new TextBlock { Text = "Import INI and tune in Setup.", Foreground = Brushes.Orange }); return; }
        _rt.ReloadTable();
        foreach (var w in WizardCatalog.All)
        {
            var wiz = w;
            var b = new Button { Content = w.Title + " — " + w.Summary, MinHeight = 48, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch };
            b.Click += (_, _) => RunWizard(wiz);
            _settingsBody.Children.Add(b);
        }
        if (_rt.Curves.Count > 0)
            _settingsBody.Children.Add(new TextBlock { Text = "Curves available: " + string.Join(", ", _rt.Curves.Values.Select(c => c.Title)), Foreground = Brushes.LightGray, TextWrapping = TextWrapping.Wrap });
        if (_rt.SettingsView != null)
        {
            foreach (var menu in _rt.SettingsView.Definition.Menus.Take(12))
                _settingsBody.Children.Add(new TextBlock { Text = menu.Title, Foreground = Brushes.White, FontWeight = FontWeight.Bold, Margin = new(0, 8, 0, 0) });
        }
    }

    void RunWizard(IWizard w)
    {
        if (_rt.Settings == null) return;
        var answers = w.Questions(_rt.Vehicle, _rt.Settings).ToDictionary(q => q.Id, q => q.Default);
        try
        {
            var plan = w.Plan(_rt.Vehicle, answers, _rt.Settings);
            WizardCatalog.Apply(plan, _rt.Settings);
            _status.Text = w.Title + " applied to unsaved working copy. Save from Auto Tuner or re-open settings after saving a new version.";
        }
        catch (Exception ex) { _status.Text = ex.Message; }
    }

    TextBox? _target, _name, _rpm, _red, _shift, _map;
    ComboBox? _theme;

    void BuildSetup()
    {
        _setupBody.Children.Add(new TextBlock { Text = "Setup / connection", FontSize = 20, FontWeight = FontWeight.Bold, Foreground = Brushes.White });
        _name = Field("Vehicle name");
        _target = Field("Adapter (serial:/dev/ttyUSB0, com:COM3, IP, or demo)");
        _rpm = Field("Gauge max RPM"); _red = Field("Redline"); _shift = Field("Shift-start RPM"); _map = Field("MAP max kPa");
        _theme = new ComboBox { ItemsSource = new[] { "Night", "Daylight", "Auto" }, MinHeight = 48 };
        _setupBody.Children.Add(_theme);
        var save = new Button { Content = "Save vehicle", MinHeight = 48 };
        save.Click += (_, _) =>
        {
            try
            {
                var v = _rt.Vehicle with
                {
                    Name = _name!.Text ?? _rt.Vehicle.Name,
                    Target = _target!.Text ?? "",
                    RpmMax = double.Parse(_rpm!.Text ?? "8000"),
                    Redline = double.Parse(_red!.Text ?? "7200"),
                    ShiftStartRpm = double.Parse(_shift!.Text ?? "6400"),
                    MapMaxKpa = double.Parse(_map!.Text ?? "250"),
                    Theme = _theme!.SelectedItem as string ?? "Night"
                };
                _rt.SaveVehicle(v);
                _status.Text = "Saved.";
            }
            catch (Exception ex) { _status.Text = ex.Message; }
        };
        _setupBody.Children.Add(save);
        var demo = new Button { Content = "Start demo", MinHeight = 48 };
        demo.Click += OnDemo; _setupBody.Children.Add(demo);
        _setupBody.Children.Add(new TextBlock { Text = "Status appears on Auto Tuner after a run.", Foreground = Brushes.LightGray, TextWrapping = TextWrapping.Wrap });
        _setupBody.Children.Add(new TextBlock { Text = "Read-only: this app never sends write or burn commands. USB serial: /dev/ttyUSB* or /dev/ttyACM*.", Foreground = Brushes.LightGray, TextWrapping = TextWrapping.Wrap });
    }

    TextBox Field(string placeholder)
    {
        var t = new TextBox { Watermark = placeholder, MinHeight = 48 };
        _setupBody.Children.Add(t); return t;
    }

    void RefreshSetup()
    {
        var v = _rt.Vehicle;
        if (_name != null) _name.Text = v.Name;
        if (_target != null) _target.Text = v.Target;
        if (_rpm != null) _rpm.Text = v.RpmMax.ToString("0");
        if (_red != null) _red.Text = v.Redline.ToString("0");
        if (_shift != null) _shift.Text = v.ShiftStartRpm.ToString("0");
        if (_map != null) _map.Text = v.MapMaxKpa.ToString("0");
        if (_theme != null) _theme.SelectedItem = v.Theme;
    }
}
