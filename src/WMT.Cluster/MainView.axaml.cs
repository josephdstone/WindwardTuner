using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using WMT.ClusterUi;
using WMT.Core.Diagnostics;
using WMT.Core.Settings;
using WMT.Core.Tuning;
using WMT.Core.Wizards;

namespace WMT.Cluster;

public partial class MainView : UserControl
{
    readonly ClusterRuntime _rt;
    readonly SkiaCanvas _cluster = new();
    readonly SkiaCanvas _table = new();
    readonly SkiaCanvas _logger = new();
    readonly SkiaCanvas _grok = new();
    readonly DispatcherTimer _tick;
    readonly TextBlock _status = new() { Foreground = Brushes.LightGray, Margin = new(8), TextWrapping = TextWrapping.Wrap };
    readonly TextBlock _loggerStatus = new() { Foreground = Brushes.LightGray, Margin = new(8), TextWrapping = TextWrapping.Wrap };
    readonly StackPanel _tunerSide = new() { Spacing = 8, Margin = new(8) };
    readonly StackPanel _settingsBody = new() { Spacing = 8, Margin = new(12) };
    readonly StackPanel _setupBody = new() { Spacing = 8, Margin = new(12) };
    readonly StackPanel _loggerSide = new() { Spacing = 8, Margin = new(8) };
    readonly GrokEvalPainter _grokPainter = new();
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
        _cluster.Paint = (c, w, h) => { lock (_rt.Sync) _rt.Cluster.Draw(c, w, h); };
        _table.Paint = (c, w, h) => { lock (_rt.Sync) _rt.Table.Draw(c, w, h); };
        _logger.Paint = (c, w, h) => { lock (_rt.Sync) _rt.Logger.Draw(c, w, h); };
        _grok.Paint = (c, w, h) => { lock (_rt.Sync) { SyncGrokPainter(); _grokPainter.Draw(c, w, h); } };
        _table.PointerPressed += OnTableDown;
        _grok.PointerPressed += OnGrokDown;
        _table.PointerMoved += OnTableMove;
        _table.PointerReleased += (_, _) => { _panning = false; _dragStart = null; };
        _table.PointerWheelChanged += OnWheel;
        _rt.Changed += () => Dispatcher.UIThread.Post(() => Safe(Refresh));
        _tick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        _tick.Tick += (_, _) => Safe(() =>
        {
            _cluster.InvalidateVisual(); _table.InvalidateVisual(); _logger.InvalidateVisual(); _grok.InvalidateVisual();
        });
        _tick.Start();
        BuildTuner(); BuildLogger(); BuildSettings(); BuildSetup();
        Show(AppPage.Drive);
        Safe(() => _rt.ReloadTable());
    }

    void Refresh()
    {
        bool hideChrome = _rt.Page == AppPage.Drive && _rt.Running && _driveChromeHidden;
        NavBar.IsVisible = true;
        BtnDrive.IsVisible = BtnPit.IsVisible = BtnTuner.IsVisible = BtnLogger.IsVisible = BtnSettings.IsVisible = BtnSetup.IsVisible = !hideChrome;
        BtnDemo.IsVisible = BtnConnect.IsVisible = !hideChrome;
        BtnMenu.IsVisible = hideChrome;
        _cluster.InvalidateVisual(); _table.InvalidateVisual(); _logger.InvalidateVisual(); _grok.InvalidateVisual();
        if (_rt.Page == AppPage.Tuner) RefreshTunerSide();
        else _status.Text = _rt.LastMessage ?? "";
        if (_rt.Page == AppPage.Setup) PaintGrokStatus();
        BtnConnect.Content = _rt.Running ? "Stop" : "Connect";
        BtnDemo.Content = _rt.DemoRunning ? "Stop demo" : "Demo";
        if (_setupDemoBtn != null) _setupDemoBtn.Content = _rt.DemoRunning ? "Stop demo" : "Start demo";
        if (_grokBtn != null)
        {
            _grokBtn.IsEnabled = !_rt.GrokBusy;
            _grokBtn.Content = _rt.GrokBusy ? "Evaluating with Grok…" : "Evaluate with Grok";
        }
        if (_testGrokBtn != null)
        {
            _testGrokBtn.IsEnabled = !_rt.GrokBusy;
            _testGrokBtn.Content = _rt.GrokBusy ? "Testing Grok…" : "Test Grok settings";
        }
        if (!string.IsNullOrWhiteSpace(_rt.LastMessage) && LooksLikeError(_rt.LastMessage))
            ShowBanner(_rt.LastMessage);
    }

    static bool LooksLikeError(string message) =>
        message.Contains("fail", StringComparison.OrdinalIgnoreCase)
        || message.Contains("error", StringComparison.OrdinalIgnoreCase)
        || message.Contains("cannot", StringComparison.OrdinalIgnoreCase)
        || message.Contains("could not", StringComparison.OrdinalIgnoreCase)
        || message.Contains("Nothing to save", StringComparison.OrdinalIgnoreCase)
        || message.Contains("No drive log", StringComparison.OrdinalIgnoreCase)
        || message.Contains("No tooth capture", StringComparison.OrdinalIgnoreCase)
        || message.Contains("No composite capture", StringComparison.OrdinalIgnoreCase)
        || message.Contains("Analyse a drive log", StringComparison.OrdinalIgnoreCase)
        || message.Contains("GROK UNAVAILABLE", StringComparison.OrdinalIgnoreCase);

    void ShowBanner(string message)
    {
        BannerText.Text = message;
        Banner.IsVisible = true;
    }

    void HideBanner() => Banner.IsVisible = false;

    void Show(AppPage page)
    {
        DetachReusable();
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
                var split = new Grid { ColumnDefinitions = new ColumnDefinitions("*,340") };
                split.Children.Add(_rt.GrokEval != null ? _grok : _table);
                var scroll = new ScrollViewer { Content = _tunerSide };
                Grid.SetColumn(scroll, 1); split.Children.Add(scroll);
                Body.Children.Add(split);
                RefreshTunerSide();
                break;
            case AppPage.Logger:
                var logSplit = new Grid { ColumnDefinitions = new ColumnDefinitions("*,280") };
                logSplit.Children.Add(_logger);
                var logScroll = new ScrollViewer { Content = _loggerSide };
                Grid.SetColumn(logScroll, 1); logSplit.Children.Add(logScroll);
                Body.Children.Add(logSplit);
                RefreshLoggerSide();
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

    /// <summary>
    /// Reused canvases and side panels keep their visual parent after Body.Children.Clear()
    /// because a discarded ScrollViewer/Grid still owns them. Re-adding then throws
    /// "already has a visual parent". Evaluate with Grok calls Show(Tuner) while already
    /// on that page, which previously blanked the workshop.
    /// </summary>
    void DetachReusable()
    {
        foreach (var c in new Control[] { _cluster, _table, _logger, _grok, _tunerSide, _loggerSide, _settingsBody, _setupBody })
            Detach(c);
        Body.Children.Clear();
    }

    static void Detach(Control c)
    {
        switch (c.Parent)
        {
            case Panel panel:
                panel.Children.Remove(c);
                break;
            case ContentControl content:
                if (ReferenceEquals(content.Content, c)) content.Content = null;
                break;
            case Decorator decorator:
                if (ReferenceEquals(decorator.Child, c)) decorator.Child = null;
                break;
            case Avalonia.Controls.Presenters.ContentPresenter presenter:
                if (ReferenceEquals(presenter.Content, c)) presenter.Content = null;
                break;
        }
    }

    void OnNav(object? s, RoutedEventArgs e) => Safe(() =>
    {
        HideBanner();
        if (s is Button { Tag: string tag } && Enum.TryParse<AppPage>(tag, out var p)) Show(p);
    });

    void OnFullDrive(object? s, RoutedEventArgs e) => Safe(() => { _driveChromeHidden = true; Show(AppPage.Drive); });
    void OnShowMenu(object? s, RoutedEventArgs e) => Safe(() => { _driveChromeHidden = false; Refresh(); });

    async void OnDemo(object? s, RoutedEventArgs e)
    {
        await SafeAsync(async () =>
        {
            if (_rt.DemoRunning)
            {
                await _rt.StopAsync();
                return;
            }
            if (_rt.Running) return;
            Show(AppPage.Drive);
            await _rt.StartAsync("demo");
        });
    }

    async void OnConnect(object? s, RoutedEventArgs e)
    {
        await SafeAsync(async () =>
        {
            if (_rt.Running) { _rt.Stop(); return; }
            var target = string.IsNullOrWhiteSpace(_rt.Vehicle.Target) ? "demo" : _rt.Vehicle.Target;
            await _rt.StartAsync(target);
        });
    }

    void BuildTuner()
    {
        _tunerSide.Children.Add(new TextBlock { Text = "Guided VE workshop", FontSize = 18, FontWeight = FontWeight.Bold, Foreground = Brushes.White });
        _tunerSide.Children.Add(_status);
        void B(string label, Action a)
        {
            var b = new Button { Content = label, MinHeight = 48, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch };
            b.Click += (_, _) => Safe(() =>
            {
                a();
                RefreshTunerSide();
                _table.InvalidateVisual();
                _grok.InvalidateVisual();
                HideBanner();
            });
            _tunerSide.Children.Add(b);
        }
        B("−1%", () => { if (_rt.Editor != null && _rt.Table.View.Selection is { } sel) _rt.Editor.ScalePercent(sel, -1); SyncTable(); });
        B("+1%", () => { if (_rt.Editor != null && _rt.Table.View.Selection is { } sel) _rt.Editor.ScalePercent(sel, 1); SyncTable(); });
        B("Smooth selection", () => { if (_rt.Editor != null && _rt.Table.View.Selection is { } sel) _rt.Editor.Smooth(sel); SyncTable(); });
        B("Interpolate selection", () => { if (_rt.Editor != null && _rt.Table.View.Selection is { } sel) _rt.Editor.Interpolate(sel); SyncTable(); });
        B("Undo", () => { _rt.Editor?.Undo(); SyncTable(); });
        B("Redo", () => { _rt.Editor?.Redo(); SyncTable(); });
        var analyseBtn = new Button { Content = "Analyse last drive log", MinHeight = 48, HorizontalAlignment = HorizontalAlignment.Stretch };
        analyseBtn.Click += (_, _) => Safe(() =>
        {
            var p = _rt.LastLogPath ?? throw new InvalidOperationException("No drive log yet. Connect or run demo first.");
            _rt.AnalyseLogs([p]);
            Show(AppPage.Tuner);
        });
        _tunerSide.Children.Add(analyseBtn);
        _grokBtn = new Button { Content = "Evaluate with Grok", MinHeight = 48, HorizontalAlignment = HorizontalAlignment.Stretch };
        _grokBtn.Click += async (_, _) =>
        {
            await SafeAsync(async () =>
            {
                _status.Text = "Evaluating with Grok…";
                _status.Foreground = Brush("#FFB547");
                await _rt.EvaluateWithGrokAsync();
                Show(AppPage.Tuner);
            });
        };
        _tunerSide.Children.Add(_grokBtn);
        B("Apply accepted Grok cells", () => _rt.ApplyGrokAccepted());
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
            _status.Foreground = Brush("#98A4BA");
            _status.Text = $"{a.Used}/{a.Total} samples used. Rejects: " +
                string.Join(", ", a.Rejected.Select(kv => kv.Key + " " + kv.Value));
            if (_rt.Table.View.Selection is { } sel && a.Cells.FirstOrDefault(c => c.Row == sel.Row0 && c.Col == sel.Col0) is { } cell)
                _status.Text += $"\nCell {cell.Current:0.0} → {cell.Proposed:0.0} ({(cell.Proposed - cell.Current) / Math.Max(0.1, cell.Current) * 100:0.0}%), {cell.Confidence}, hits {cell.Hits}, dwell {cell.OccupancySeconds:0.00}s";
        }
        else if (!string.IsNullOrWhiteSpace(_rt.LastMessage) && _rt.GrokEval == null)
        {
            _status.Foreground = Brush("#FFB547");
            _status.Text = _rt.LastMessage;
        }
        else if (_rt.Editor != null && _rt.Table.View.Selection is { } s)
            _status.Text = $"Selected {_rt.Editor.Table[s.Row0, s.Col0]:0.0}  ·  {_rt.Editor.Diff().Count} cells changed";
        if (_rt.GrokBusy)
        {
            _status.Foreground = Brush("#FFB547");
            _status.Text = string.IsNullOrWhiteSpace(_rt.GrokStatus) ? "Evaluating with Grok…" : _rt.GrokStatus;
            return;
        }
        if (_rt.GrokEval is { } g)
        {
            _status.Foreground = g.Ok ? Brush("#3DDC97") : Brush("#FF5470");
            _status.Text += "\n" + (string.IsNullOrWhiteSpace(g.Status) ? "Grok evaluation finished with no details." : g.Status);
            if (!string.IsNullOrWhiteSpace(g.Summary)) _status.Text += "\n" + g.Summary;
            foreach (var w in g.Warnings.Take(4)) _status.Text += "\n• " + w;
            if (_rt.Table.View.Selection is { } sel && g.Adjustments.FirstOrDefault(c => c.Row == sel.Row0 && c.Col == sel.Col0) is { } ga)
                _status.Text += $"\nGrok {ga.Current:0.0} → {ga.AutoTune:0.0} → {ga.FinalValue:0.0} ({ga.Action}): {ga.Reason}";
        }
        else _status.Foreground = Brush("#98A4BA");
    }

    void SyncGrokPainter()
    {
        _grokPainter.Theme = _rt.CurrentTheme;
        _grokPainter.View.Table = _rt.Editor?.Table;
        _grokPainter.View.Analysis = _rt.Analysis;
        _grokPainter.View.Evaluation = _rt.GrokEval;
        _grokPainter.View.Busy = _rt.GrokBusy;
        _grokPainter.View.BusyText = _rt.GrokStatus;
        _grokPainter.View.Accepted.Clear();
        foreach (var a in _rt.GrokAccepted) _grokPainter.View.Accepted.Add(a);
        _grokPainter.Table.View.Live = _rt.Table.View.Live;
        _grokPainter.Table.View.Selection = _rt.Table.View.Selection;
    }

    void OnGrokDown(object? s, PointerPressedEventArgs e) => Safe(() =>
    {
        var p = e.GetPosition(_grok);
        if (_grokPainter.Table.TryCellAt((float)p.X, (float)p.Y, out int r, out int c))
        {
            _rt.Table.View.Selection = CellRange.One(r, c);
            if (_rt.GrokEval != null) _rt.ToggleGrokCell(r, c);
            RefreshTunerSide();
        }
    });

    void OnTableDown(object? s, PointerPressedEventArgs e) => Safe(() =>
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
    });

    void OnTableMove(object? s, PointerEventArgs e) => Safe(() =>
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
    });

    void OnWheel(object? s, PointerWheelEventArgs e) => Safe(() =>
    {
        _rt.Table.View.Zoom = Math.Clamp(_rt.Table.View.Zoom * (e.Delta.Y > 0 ? 1.1f : 0.9f), 0.6f, 4f);
    });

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

    void RunWizard(IWizard w) => Safe(() =>
    {
        if (_rt.Settings == null) return;
        var answers = w.Questions(_rt.Vehicle, _rt.Settings).ToDictionary(q => q.Id, q => q.Default);
        var plan = w.Plan(_rt.Vehicle, answers, _rt.Settings);
        WizardCatalog.Apply(plan, _rt.Settings);
        _status.Text = w.Title + " applied to unsaved working copy. Save from Auto Tuner or re-open settings after saving a new version.";
    });

    TextBox? _target, _name, _rpm, _red, _shift, _map, _grokKey, _grokModel, _grokEndpoint, _grokCap;
    ComboBox? _theme;
    ToggleSwitch? _grokDemo;
    TextBlock? _grokStatus, _grokMode;
    Button? _grokBtn, _testGrokBtn, _setupDemoBtn;
    bool _syncingSetup;

    void BuildSetup()
    {
        _setupBody.Children.Add(new TextBlock { Text = "Setup / connection", FontSize = 20, FontWeight = FontWeight.Bold, Foreground = Brushes.White });
        _name = Field("Vehicle name");
        _target = Field("Adapter (serial:/dev/ttyUSB0, com:COM3, IP, or demo)");
        _rpm = Field("Gauge max RPM"); _red = Field("Redline"); _shift = Field("Shift-start RPM"); _map = Field("MAP max kPa");
        _theme = new ComboBox { ItemsSource = new[] { "Night", "Daylight", "Auto" }, MinHeight = 48 };
        _setupBody.Children.Add(_theme);
        var save = new Button { Content = "Save vehicle", MinHeight = 48 };
        save.Click += (_, _) => Safe(() =>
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
            HideBanner();
        });
        _setupBody.Children.Add(save);
        _setupDemoBtn = new Button { Content = "Start demo", MinHeight = 48 };
        _setupDemoBtn.Click += OnDemo; _setupBody.Children.Add(_setupDemoBtn);
        _setupBody.Children.Add(new TextBlock { Text = "Status appears on Auto Tuner after a run.", Foreground = Brushes.LightGray, TextWrapping = TextWrapping.Wrap });
        _setupBody.Children.Add(new TextBlock { Text = "Read-only: this app never sends write or burn commands. USB serial: /dev/ttyUSB* or /dev/ttyACM* or com:COM3@115200.", Foreground = Brushes.LightGray, TextWrapping = TextWrapping.Wrap });
        var logger = new Button { Content = "Open tooth / composite logger", MinHeight = 48 };
        logger.Click += (_, _) => Safe(() => Show(AppPage.Logger)); _setupBody.Children.Add(logger);

        _setupBody.Children.Add(new TextBlock { Text = "AI / Grok settings", FontSize = 18, FontWeight = FontWeight.Bold, Foreground = Brushes.White, Margin = new(0, 12, 0, 0) });
        _setupBody.Children.Add(new TextBlock { Text = "The API key is saved only on this computer. It is never written into source or a tune file. Grok mock is independent of ECU Demo telemetry: you can run simulated gauges and still ping live xAI.", Foreground = Brushes.LightGray, TextWrapping = TextWrapping.Wrap });
        _grokKey = Field("xAI API key"); _grokKey.PasswordChar = '•';
        _grokModel = Field("Model id (default grok-4.3)");
        _grokEndpoint = Field("Chat completions endpoint");
        _grokCap = Field("Per-pass clamp percent (default 15)");
        _grokDemo = new ToggleSwitch
        {
            OnContent = "ON",
            OffContent = "OFF",
            MinHeight = 48,
            Foreground = Brushes.White
        };
        _setupBody.Children.Add(new TextBlock { Text = "Grok mock evaluation", FontWeight = FontWeight.SemiBold, Foreground = Brushes.White, Margin = new(0, 8, 0, 0) });
        _setupBody.Children.Add(_grokDemo);
        _grokMode = new TextBlock { TextWrapping = TextWrapping.Wrap, MinHeight = 32 };
        _setupBody.Children.Add(_grokMode);
        _grokDemo.IsCheckedChanged += (_, _) => Safe(() =>
        {
            if (_syncingSetup) return;
            ApplyGrokFormFromUi();
            PaintGrokMode();
            PaintGrokStatus(GrokSettingsStore.StatusText(_rt.GrokSettings), error: false);
        });
        var saveGrok = new Button { Content = "Save Grok settings", MinHeight = 48 };
        saveGrok.Click += (_, _) => Safe(() =>
        {
            _rt.SaveGrokSettings(ReadGrokForm());
            _grokKey!.Text = "";
            RefreshSetup();
            PaintGrokStatus("Saved. Click Test Grok settings to ping xAI or confirm mock mode.", error: false);
            HideBanner();
        });
        _setupBody.Children.Add(saveGrok);
        _testGrokBtn = new Button { Content = "Test Grok settings", MinHeight = 48 };
        _testGrokBtn.Click += async (_, _) =>
        {
            await SafeAsync(async () =>
            {
                PaintGrokStatus("Testing Grok…", error: false, busy: true);
                var form = ReadGrokForm();
                var text = await _rt.TestGrokSettingsAsync(form);
                PaintGrokMode();
                PaintGrokStatus(text, error: _rt.GrokStatusIsError);
            });
        };
        _setupBody.Children.Add(_testGrokBtn);
        _grokStatus = new TextBlock { Foreground = Brush("#F3F6FB"), TextWrapping = TextWrapping.Wrap, MinHeight = 48 };
        _setupBody.Children.Add(_grokStatus);
        RefreshSetup();
    }

    GrokSettings ReadGrokForm() => _rt.GrokSettingsFromForm(_grokKey?.Text, _grokModel?.Text, _grokEndpoint?.Text, _grokCap?.Text, GrokMockOn);

    bool GrokMockOn => _grokDemo?.IsChecked == true;

    void ApplyGrokFormFromUi() => _rt.ApplyGrokForm(_grokKey?.Text, _grokModel?.Text, _grokEndpoint?.Text, _grokCap?.Text, GrokMockOn);

    void PaintGrokMode()
    {
        if (_grokMode == null) return;
        bool mock = GrokMockOn;
        _grokMode.Text = mock
            ? "GROK MOCK ON · local review, no network. ECU Demo telemetry can still run."
            : "GROK MOCK OFF · live xAI. ECU Demo does not block Test or Evaluate.";
        _grokMode.Foreground = mock ? Brush("#FFD166") : Brush("#3DDC97");
    }

    void PaintGrokStatus(string? text = null, bool? error = null, bool busy = false)
    {
        if (_grokStatus == null) return;
        var msg = text ?? (!string.IsNullOrWhiteSpace(_rt.GrokStatus) ? _rt.GrokStatus : GrokSettingsStore.StatusText(_rt.GrokSettings));
        if (string.IsNullOrWhiteSpace(msg)) msg = "Grok status unavailable. Save settings, then click Test.";
        _grokStatus.Text = msg;
        bool isError = error ?? _rt.GrokStatusIsError;
        _grokStatus.Foreground = busy ? Brush("#FFB547") : isError ? Brush("#FF5470") : Brush("#3DDC97");
    }

    static IBrush Brush(string hex) => new SolidColorBrush(Color.Parse(hex));

    void BuildLogger()
    {
        _loggerSide.Children.Add(new TextBlock { Text = "Tooth / Composite logger", FontSize = 18, FontWeight = FontWeight.Bold, Foreground = Brushes.White });
        _loggerSide.Children.Add(new TextBlock { Text = "Read-only diagnostic capture. Demo works with no car. Live reads use 'r' only; tooth/composite start sequencing still needs on-car verification.", Foreground = Brushes.LightGray, TextWrapping = TextWrapping.Wrap });
        void B(string label, Action a)
        {
            var b = new Button { Content = label, MinHeight = 48, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch };
            b.Click += (_, _) => Safe(() => { a(); RefreshLoggerSide(); _logger.InvalidateVisual(); HideBanner(); });
            _loggerSide.Children.Add(b);
        }
        B("Start demo capture", () => _rt.CaptureDemoLogs());
        var live = new Button { Content = "Start live capture", MinHeight = 48, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch };
        live.Click += async (_, _) =>
        {
            await SafeAsync(async () => { await _rt.CaptureLiveLogsAsync(); RefreshLoggerSide(); _logger.InvalidateVisual(); });
        };
        _loggerSide.Children.Add(live);
        B("Tooth logger", () => _rt.SetLoggerMode(TriggerViewMode.Tooth));
        B("Composite logger", () => _rt.SetLoggerMode(TriggerViewMode.Composite));
        B("Pan left", () => _rt.PanLogger(-20));
        B("Pan right", () => _rt.PanLogger(20));
        B("Zoom in", () => _rt.ZoomLogger(true));
        B("Zoom out", () => _rt.ZoomLogger(false));
        B("Export CSV", () => { var path = _rt.ExportLoggerCsv(); _loggerStatus.Text = "Exported " + path; });
        _loggerSide.Children.Add(_loggerStatus);
    }

    void RefreshLoggerSide()
    {
        var sync = _rt.CompositeCapture?.SyncLoss == true ? "SYNC LOSS" : "SYNC OK";
        var demo = _rt.Logger.View.Simulated ? "DEMO · SIMULATED. " : "";
        _loggerStatus.Text = demo + sync + ". " + (_rt.LastMessage ?? "Start a capture to draw tooth times or crank/cam waveforms.");
    }

    TextBox Field(string placeholder)
    {
        var t = new TextBox { Watermark = placeholder, MinHeight = 48 };
        _setupBody.Children.Add(t); return t;
    }

    void RefreshSetup()
    {
        _syncingSetup = true;
        try
        {
            var v = _rt.Vehicle;
            if (_name != null) _name.Text = v.Name;
            if (_target != null) _target.Text = v.Target;
            if (_rpm != null) _rpm.Text = v.RpmMax.ToString("0");
            if (_red != null) _red.Text = v.Redline.ToString("0");
            if (_shift != null) _shift.Text = v.ShiftStartRpm.ToString("0");
            if (_map != null) _map.Text = v.MapMaxKpa.ToString("0");
            if (_theme != null) _theme.SelectedItem = v.Theme;
            var g = _rt.GrokSettings;
            if (_grokModel != null) _grokModel.Text = g.Model;
            if (_grokEndpoint != null) _grokEndpoint.Text = g.Endpoint;
            if (_grokCap != null) _grokCap.Text = g.MaxChangePercent.ToString("0");
            if (_grokDemo != null) _grokDemo.IsChecked = g.DemoMode;
            PaintGrokMode();
            if (_grokStatus != null && string.IsNullOrWhiteSpace(_rt.GrokStatus))
                PaintGrokStatus(GrokSettingsStore.StatusText(g), error: false);
            else PaintGrokStatus();
            if (_grokKey != null) _grokKey.Watermark = string.IsNullOrWhiteSpace(g.ApiKey) ? "xAI API key (leave blank to keep / use XAI_API_KEY)" : "API key saved locally — paste to replace";
            if (_setupDemoBtn != null) _setupDemoBtn.Content = _rt.DemoRunning ? "Stop demo" : "Start demo";
        }
        finally { _syncingSetup = false; }
    }

    void Safe(Action action)
    {
        try { action(); }
        catch (Exception ex)
        {
            CrashLog.Write("MainView", ex);
            var msg = CrashLog.UserMessage(ex);
            _status.Text = msg;
            _loggerStatus.Text = msg;
            _rt.ReportError(msg);
            ShowBanner(msg);
        }
    }

    async Task SafeAsync(Func<Task> action)
    {
        try { await action(); }
        catch (Exception ex)
        {
            CrashLog.Write("MainView", ex);
            var msg = CrashLog.UserMessage(ex);
            _status.Text = msg;
            _loggerStatus.Text = msg;
            _rt.ReportError(msg);
            ShowBanner(msg);
        }
    }
}
