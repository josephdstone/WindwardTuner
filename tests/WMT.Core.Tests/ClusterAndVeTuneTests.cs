using WMT.ClusterUi;
using WMT.Core.Demo;
using WMT.Core.Ini;
using WMT.Core.Tuning;
using WMT.Core.Ui;
using WMT.Core.Vehicles;
using Xunit;

namespace WMT.Core.Tests;

public class ClusterAndVeTuneTests
{
    static TuneTable Grid(double v = 50) => new()
    {
        Def = new("t", "Test", "x", "rpm", "y", "load", "z", null, null),
        XBins = [1000, 2000, 3000, 4000], YBins = [20, 40, 60, 80],
        Z = Enumerable.Repeat(v, 16).ToArray(), Digits = 1, Min = 0, Max = 120
    };

    [Fact]
    public void Cluster_layout_fits_7in_and_10in_without_dropping_the_trace()
    {
        foreach (var (w, h) in new[] { (1024, 600), (800, 480), (1280, 800), (1280, 720) })
        {
            var drive = ClusterLayoutPlan.Compute(w, h, ClusterMode.Drive);
            Assert.True(drive.Trace.H >= 60, $"trace dropped at {w}x{h}");
            Assert.True(drive.ShiftBar.H >= 24);
            Assert.Equal(6, drive.Slots.Count);
            foreach (var c in drive.Cards) Assert.True(c.X >= -0.1 && c.Y >= -0.1 && c.Right <= w + 0.1 && c.Bottom <= h + 0.1);
            var pit = ClusterLayoutPlan.Compute(w, h, ClusterMode.Pit);
            Assert.NotNull(pit.Table);
            Assert.True(pit.Trace.H >= 48);
        }
    }

    [Fact]
    public void Validator_issues_and_link_loss_become_full_word_alerts()
    {
        var issues = new[] { new ValidationIssue("map", "2 outside plausible 5..400") };
        var st = ClusterState.From(_ => null, new DashboardOptions(), new LinkBadge(LinkKind.Reconnecting, "RECONNECTING"), issues);
        Assert.Contains(st.Alerts, a => a.Word == "SENSOR");
        Assert.Contains(st.Alerts, a => a.Word == "LINK LOST / RECONNECTING");
        Assert.DoesNotContain(st.Alerts, a => a.Word == "NO");
        Assert.All(st.Slots, t => Assert.Equal("—", t.Value));
    }

    [Fact]
    public void Demo_cluster_shows_oil_and_shift_lights_from_real_decode()
    {
        var def = DemoDefinition.Load(true);
        var s = new DemoScenario().At(12.5);
        var b = new byte[512];
        ChannelEncoder.Set(def, b, "rpm", 7000); ChannelEncoder.Set(def, b, "oilPressure", 90);
        ChannelEncoder.Set(def, b, "fuelPressure", 180); ChannelEncoder.Set(def, b, "afr1", 15.9);
        ChannelEncoder.Set(def, b, "afrtgt1", 12.6); ChannelEncoder.Set(def, b, "tps", 90);
        ChannelEncoder.Set(def, b, "coolant", 104); ChannelEncoder.Set(def, b, "batteryVoltage", 11.2);
        ChannelEncoder.Set(def, b, "map", 96); ChannelEncoder.Set(def, b, "barometer", 101.3);
        var f = new ChannelFrame(def, b);
        var st = ClusterState.From(f.TryGet, new DashboardOptions { ShiftStartRpm = 6400, Redline = 7200 }, new LinkBadge(LinkKind.Live, "LIVE"));
        Assert.Contains(st.Alerts, a => a.Word == "REDLINE" || a.Word == "SHIFT");
        Assert.Contains(st.Alerts, a => a.Word == "LOW OIL");
        Assert.Contains(st.Alerts, a => a.Word == "LOW FUEL");
        Assert.Contains(st.Alerts, a => a.Word == "LEAN");
        Assert.True(st.Shift.Lit > 0);
        _ = s;
    }

    [Fact]
    public void Trace_keeps_samples_by_timestamp_not_ui_frame()
    {
        var tr = new ClusterTrace(100);
        for (int i = 0; i < 50; i++) tr.Push(i * 0.05, 0.5f, 0.5f);
        var snap = tr.Snapshot(1.0);
        Assert.True(snap.Length >= 20);
        Assert.True(snap[^1].Time - snap[0].Time <= 1.01);
    }

    [Fact]
    public void Vehicle_profile_persists_cluster_preferences()
    {
        var v = new VehicleProfile { ShiftStartRpm = 6000, Theme = "Daylight", ClusterSlots = ["map", "coolant", "oilPressure", "batteryVoltage"] };
        Assert.Empty(v.Validate());
        Assert.Equal(6000, v.Dashboard.ShiftStartRpm);
        Assert.ThrowsAny<Exception>(() => new VehicleStore(Path.Combine(Path.GetTempPath(), "wmt-bad-" + Guid.NewGuid().ToString("N"))).Update(v with { ShiftStartRpm = 8000, Redline = 7200 }));
    }

    [Fact]
    public void Ve_engine_reports_reject_histogram_and_confidence_from_occupancy()
    {
        var ve = Grid();
        var s = new List<AnalyzeSampleEx>();
        for (int i = 0; i < 400; i++) s.Add(new(i * 0.05, 2000, 40, 14.7 * 1.10, 14.7, 90, 10, null, 100, 0, 100, 40));
        s.Add(new(20.1, 2000, 40, 14.7, 14.7, 40, 10, null, 100, 0, 100, 40));
        s.Add(new(20.2, 400, 40, 14.7, 14.7, 90, 10, null, 100, 0, 100, 40));
        s.Add(new(20.3, 2000, 40, 14.7, 14.7, 90, 10, null, 140, 0, 100, 40));
        s.Add(new(20.4, 2000, 40, 22, 14.7, 90, 10, null, 100, 0, 100, 40));
        s.Add(new(20.5, 2000, 40, 14.7, 14.7, 90, 10, 30, 100, 0, 100, 40));
        s.Add(new(20.6, 2000, 40, 14.7, 14.7, 90, 10, null, 100, 0, 100, 95));
        var a = VeTuneEngine.Analyze(ve, s);
        Assert.True(a.Rejected["cold coolant"] >= 1);
        Assert.True(a.Rejected["cranking"] >= 1);
        Assert.True(a.Rejected["WUE enrichment active"] >= 1);
        Assert.True(a.Rejected["fuel cut"] >= 1);
        Assert.True(a.Rejected["EGO saturated"] >= 1);
        Assert.True(a.Rejected["high injector duty"] >= 1);
        var cell = a.Cells.Single(c => c.Row == 1 && c.Col == 1);
        Assert.Equal(55, cell.Proposed, 1);
        Assert.True(cell.Hits > 10 && cell.OccupancySeconds > 1);
        Assert.Equal(Confidence.High, cell.Confidence);
    }

    [Fact]
    public void Missing_tps_and_throttle_is_a_named_error()
    {
        var def = EcuDefinition.Parse(EngineTests.MiniIni.Split('\n'), true, OxygenMode.WidebandAfr);
        var path = Path.Combine(Path.GetTempPath(), $"wmt-{Guid.NewGuid():N}.csv");
        File.WriteAllText(path, "Time,RPM\n0,1000\n");
        try
        {
            var log = LogData.Load(path);
            var miss = VeTuneEngine.MissingColumns(log, def);
            Assert.Contains(miss, m => m.Contains("tps") || m.Contains("fuelload") || m.Contains("rpm") || m.Contains("afr"));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Apply_accepted_only_changes_checked_cells_and_interpolate_fills_a_range()
    {
        var ed = new TableEditor(Grid());
        var cells = new[] { new CellEvidence(1, 1, 50, 55, 12, 1.1, 0.02, Confidence.High, 20, 2, 0.01) };
        Assert.Equal(1, VeTuneEngine.ApplyAccepted(ed, cells));
        Assert.Equal(55, ed.Table[1, 1]);
        Assert.Equal(50, ed.Table[0, 0]);
        ed.Set(CellRange.One(0, 0), 40); ed.Set(CellRange.One(0, 2), 60); ed.Set(CellRange.One(2, 0), 50); ed.Set(CellRange.One(2, 2), 70);
        ed.Interpolate(new CellRange(0, 0, 2, 2));
        Assert.Equal(55, ed.Table[1, 1], 0);
    }

    [Fact]
    public void Cluster_painter_renders_drive_and_workshop_frames()
    {
        var st = ClusterState.From(k => k switch { "rpm" => 3200, "afr1" => 14.7, "afrtgt1" => 14.7, "map" => 50, "coolant" => 88, "batteryVoltage" => 14, "tps" => 20, _ => null },
            new DashboardOptions(), new LinkBadge(LinkKind.Demo, "DEMO · SIMULATED"));
        using var bmp = new SkiaSharp.SKBitmap(1024, 600);
        using var canvas = new SkiaSharp.SKCanvas(bmp);
        new ClusterPainter { State = st, Theme = ClusterTheme.Night, Mode = ClusterMode.Drive }.Draw(canvas, 1024, 600);
        Assert.NotEqual(0, bmp.GetPixel(20, 20).Alpha);
        new ClusterPainter { State = st, Theme = ClusterTheme.Daylight, Mode = ClusterMode.Pit }.Draw(canvas, 1024, 600);
    }
}
