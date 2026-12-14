using Microsoft.Maui.Graphics;
using Microsoft.Maui.Graphics.Skia;
using WMT.Core;
using WMT.Core.Demo;
using WMT.Core.Ini;
using WMT.Core.Ui;
using WMT.Ui;

var outDir = args.Length > 0 ? args[0] : "preview";
Directory.CreateDirectory(outDir);
var def = DemoDefinition.Load(celsius: true);
var scn = new DemoScenario();

// Build a state exactly as the app does: encode -> decode through the INI -> DashboardState.
DashboardState StateAt(double t, LinkBadge link, Func<DemoState, DemoState>? tweak = null, bool celsius = true)
{
    var hist = new SampleHistory(90);
    DashboardState? last = null;
    for (double u = t - 8.9; u <= t + 1e-6; u += 0.1)
    {
        var s = scn.At(Math.Max(0, u)); if (tweak != null && Math.Abs(u - t) < 0.05) s = tweak(s);
        var block = new byte[512];
        void S(string n, double v) => ChannelEncoder.Set(def, block, n, v);
        S("seconds", s.Seconds); S("rpm", s.Rpm); S("map", s.MapKpa); S("barometer", s.BaroKpa); S("tps", s.TpsPct); S("coolant", s.CltC); S("mat", s.MatC);
        S("batteryVoltage", s.BattV); S("afr1", s.Afr); S("afrtgt1", s.AfrTarget); S("advance", s.AdvanceDeg); S("pulseWidth1", s.PulseWidthMs);
        var f = new ChannelFrame(def, block);
        last = DashboardState.From(f.TryGet, new DashboardOptions { Celsius = celsius }, link, hist);
    }
    return last!;
}

void Render(string name, int w, int h, DashboardState st, Theme th, float density = 2)
{
    var ctx = new SkiaBitmapExportContext(w, h, density);
    new DashboardScene { State = st, Theme = th, Subtitle = name.StartsWith("vehicle") ? "NB Miata" : null }.Draw(ctx.Canvas, new RectF(0, 0, w, h));
    ctx.WriteToFile(Path.Combine(outDir, name + ".png"));
    Console.WriteLine($"{name}.png  {w}x{h}@{density}x");
}

var demo = new LinkBadge(LinkKind.Demo, "DEMO · SIMULATED"); var live = new LinkBadge(LinkKind.Live, "LIVE");
Render("phone-portrait-pull", 390, 844, StateAt(12.5, demo), Theme.Dark);
Render("phone-portrait-cruise", 390, 844, StateAt(40, live), Theme.Dark);
Render("phone-landscape", 844, 390, StateAt(12.5, demo), Theme.Dark);
Render("tablet-landscape", 1194, 834, StateAt(19, live), Theme.Dark);
Render("phone-portrait-daylight", 390, 844, StateAt(12.5, live), Theme.Daylight);
Render("warnings-portrait", 390, 844, StateAt(20, live, s => s with { Rpm = 7350, CltC = 104, BattV = 11.8, Afr = 15.9, AfrTarget = 12.6, TpsPct = 90, MapKpa = 235 }), Theme.Dark);
Render("small-phone", 320, 568, StateAt(12.5, live), Theme.Dark);
Render("desktop", 1440, 900, StateAt(19, live), Theme.Dark, 1);
Render("ultrawide", 2560, 1440, StateAt(19, live), Theme.Dark, 1);
Render("tablet-portrait", 834, 1194, StateAt(12.5, live), Theme.Dark);
Render("vehicle-header", 390, 844, StateAt(12.5, live), Theme.Dark);
Render("no-data", 390, 844, DashboardState.From(_ => null, new DashboardOptions(), new LinkBadge(LinkKind.Reconnecting, "RECONNECTING")), Theme.Dark);

// Table editor preview: a synthetic 16x16 VE with a live marker, an edit highlight and analyser suggestions.
{
    var rpmBins = new double[] { 700, 900, 1200, 1400, 1700, 2000, 2400, 2800, 3200, 3600, 4000, 4500, 5000, 5600, 6200, 7000 };
    var loadBins = new double[] { 25, 30, 35, 40, 50, 60, 70, 80, 90, 100, 110, 120, 140, 160, 190, 220 };
    var z = new double[256];
    for (int r = 0; r < 16; r++) for (int c = 0; c < 16; c++) z[r * 16 + c] = Math.Round(28 + r * 2.9 + 22 * Math.Exp(-Math.Pow((c - 9) / 4.5, 2)) + (r % 3) * 0.4, 1);
    var tbl = new WMT.Core.Tuning.TuneTable { Def = new("veTable1Tbl", "Fuel VE Table 1", "frpm_table1", "rpm", "fmap_table1", "fuelload", "veTable1", null, null), XBins = rpmBins, YBins = loadBins, Z = z, Digits = 1, Min = 0, Max = 400, Units = "%" };
    var sg = new List<WMT.Core.Tuning.CellSuggestion> { new(5, 6, z[5 * 16 + 6], z[5 * 16 + 6] * 1.06, 14, 1.06, 0.02, WMT.Core.Tuning.Confidence.High), new(6, 6, z[6 * 16 + 6], z[6 * 16 + 6] * 0.97, 9, 0.97, 0.03, WMT.Core.Tuning.Confidence.Medium) };
    // Curve editor preview: a 9-point fuel-temperature curve with the selected point ringed.
    {
        var ini = new[] { "[CurveEditor]", " curve = fp, \"Temperature Adjustment\"", " columnLabel = \"Temperature\", \"adj %\"", " xAxis = -40, 220, 9", " yAxis = -200, 200, 6", " xBins = fp_t, fuel_temp1", " yBins = fp_a" };
        var cd = WMT.Core.Tuning.CurveDefinitions.Parse(ini, true, WMT.Core.Ini.OxygenMode.WidebandAfr)["fp"];
        var tmp = Path.Combine(Path.GetTempPath(), "curve-preview.msq");
        string Arr(string n, double[] v, string u) => $"<constant name=\"{n}\" rows=\"{v.Length}\" cols=\"1\" units=\"{u}\" digits=\"0\">\n{string.Join("\n", v.Select(x => " " + x))}\n</constant>";
        File.WriteAllText(tmp, "<?xml version=\"1.0\"?><msq xmlns=\"http://www.msefi.com/:msq\"><versionInfo signature=\"S\"/><page number=\"0\" size=\"4\">" + Arr("fp_t", new double[] { -40, -20, 0, 20, 60, 100, 140, 180, 220 }, "F") + Arr("fp_a", new double[] { 40, 30, 20, 10, 0, -5, -10, -15, -20 }, "%") + "</page></msq>");
        var ed = new WMT.Core.Tuning.CurveEditor(cd, WMT.Core.Tuning.TuneFile.Load(tmp), new Dictionary<string, WMT.Core.Tuning.ArrayInfo>());
        Render2("curve-phone", 390, 480, new CurveScene { Curve = ed, Theme = Theme.Dark, SelPoint = 3, LiveX = 75 });
        Render2("curve-daylight", 390, 480, new CurveScene { Curve = ed, Theme = Theme.Daylight, SelPoint = 3 });
        Render2("curve-tablet", 1194, 600, new CurveScene { Curve = ed, Theme = Theme.Dark, SelPoint = 6 });
    }
    Render2("table-phone", 390, 600, new TableScene { Table = tbl, Theme = Theme.Dark, Live = (2150, 62), Selection = new(5, 5, 6, 6), Suggestions = sg, Changed = new[] { (3, 3) } });
    Render2("table-tablet", 1194, 700, new TableScene { Table = tbl, Theme = Theme.Dark, Live = (3300, 95) });
    Render2("table-daylight", 390, 600, new TableScene { Table = tbl, Theme = Theme.Daylight, Live = (2150, 62) });
    void Render2(string name, int w, int h, Microsoft.Maui.Graphics.IDrawable sc)
    {
        var ctx = new SkiaBitmapExportContext(w, h, 2);
        sc.Draw(ctx.Canvas, new RectF(0, 0, w, h)); ctx.WriteToFile(Path.Combine(outDir, name + ".png")); Console.WriteLine(name + ".png");
    }
}

// Live demo through the REAL controller (demo transport -> 'r' protocol -> INI decode -> state -> render). Run: -- <dir> live
if (args.Length > 1 && args[1] == "live")
{
    var ctl = new EcuController(new NoFactory());
    var hist = new SampleHistory(90); var thr = new SampleThrottle(TimeSpan.FromMilliseconds(100));
    var shots = new SortedSet<int> { 2, 6, 11, 16 }; int n = 0; var sw = System.Diagnostics.Stopwatch.StartNew();
    var logDir = Path.Combine(outDir, "demo-logs");
    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(18));
    var opts = new ControllerOptions("", null, true, "demo", logDir) { LogFormat = WMT.Core.Logging.LogFormat.Msl, LogChannels = WMT.Core.Logging.LogProfiles.Essential };
    ctl.StateChanged += (st, msg) => Console.WriteLine($"[{sw.Elapsed.TotalSeconds,5:F1}s] {st} {msg}");
    DashboardState? last = null; int samples = 0;
    var run = await ctl.RunAsync(opts, ls =>
    {
        samples++;
        if (!thr.ShouldUpdate()) return;
        last = DashboardState.From(ls.Frame.TryGet, new DashboardOptions { Celsius = true }, new LinkBadge(ls.IsDemo ? LinkKind.Demo : LinkKind.Live, ls.IsDemo ? "DEMO · SIMULATED" : "LIVE"), hist);
        int sec = (int)sw.Elapsed.TotalSeconds;
        if (shots.Remove(sec)) { Render($"live-demo-{sec:D2}s", 390, 844, last, Theme.Dark); Console.WriteLine("   " + last.Summary); }
    }, cts.Token);
    Console.WriteLine($"final={run.FinalState} demo={run.IsDemo} rows={run.Rows} samples={samples} log={run.LogPath} err={run.Error}");
}

sealed class NoFactory : WMT.Core.Protocol.ITransportFactory
{
    public WMT.Core.Protocol.IEcuTransport Create(WMT.Core.Protocol.TransportTarget t) => throw new NotSupportedException();
}
