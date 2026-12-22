using SkiaSharp;
using WMT.Core;
using WMT.Core.Demo;
using WMT.Core.Ini;
using WMT.Core.Tuning;
using WMT.Core.Ui;

namespace WMT.ClusterUi;

public static class PreviewRenderer
{
    public static void RenderAll(string outDir)
    {
        Directory.CreateDirectory(outDir);
        var def = DemoDefinition.Load(true);
        var scn = new DemoScenario();
        ClusterState StateAt(double t, LinkBadge link, Func<DemoState, DemoState>? tweak = null)
        {
            var hist = new SampleHistory(90);
            var trace = new ClusterTrace();
            ClusterState? last = null;
            for (double u = Math.Max(0, t - 29.9); u <= t + 1e-6; u += 0.1)
            {
                var s = scn.At(u); if (tweak != null && Math.Abs(u - t) < 0.05) s = tweak(s);
                var block = Encode(def, s);
                var f = new ChannelFrame(def, block);
                last = ClusterState.From(f.TryGet, new DashboardOptions { ShiftStartRpm = 6400 }, link, FrameValidator.Check(f, def), hist, trace, u);
            }
            return last!;
        }

        var live = new LinkBadge(LinkKind.Live, "LIVE");
        var demo = new LinkBadge(LinkKind.Demo, "DEMO · SIMULATED");
        RenderCluster(outDir, "drive-7in-night", 1024, 600, StateAt(12.5, demo), ClusterTheme.Night, ClusterMode.Drive);
        RenderCluster(outDir, "drive-7in-daylight", 1024, 600, StateAt(12.5, live), ClusterTheme.Daylight, ClusterMode.Drive);
        RenderCluster(outDir, "drive-10in-night", 1280, 800, StateAt(12.5, live), ClusterTheme.Night, ClusterMode.Drive);
        RenderCluster(outDir, "drive-10in-daylight", 1280, 800, StateAt(12.5, live), ClusterTheme.Daylight, ClusterMode.Drive);
        RenderCluster(outDir, "drive-7in-warnings", 1024, 600, StateAt(20, live, s => s with { Rpm = 7350, CltC = 104, BattV = 11.2, Afr = 15.9, AfrTarget = 12.6, TpsPct = 90, MapKpa = 96, OilKpa = 80, FuelKpa = 180, KnockDeg = 5 }), ClusterTheme.Night, ClusterMode.Drive);
        RenderCluster(outDir, "drive-10in-warnings", 1280, 800, StateAt(20, live, s => s with { Rpm = 7350, CltC = 104, BattV = 11.2, Afr = 15.9, AfrTarget = 12.6, TpsPct = 90, OilKpa = 80, FuelKpa = 180, KnockDeg = 5 }), ClusterTheme.Night, ClusterMode.Drive);
        RenderCluster(outDir, "pit-10in-night", 1280, 800, StateAt(19, live), ClusterTheme.Night, ClusterMode.Pit, withTable: true);
        RenderCluster(outDir, "pit-7in-night", 1024, 600, StateAt(19, live), ClusterTheme.Night, ClusterMode.Pit, withTable: true);
        RenderCluster(outDir, "drive-800x480-night", 800, 480, StateAt(12.5, live), ClusterTheme.Night, ClusterMode.Drive);
        RenderCluster(outDir, "drive-1280x720-night", 1280, 720, StateAt(12.5, live), ClusterTheme.Night, ClusterMode.Drive);
        RenderWorkshop(outDir, "ve-workshop-10in", 1280, 800, ClusterTheme.Night);
        RenderWorkshop(outDir, "ve-workshop-7in", 1024, 600, ClusterTheme.Night);
        RenderWorkshop(outDir, "ve-workshop-10in-daylight", 1280, 800, ClusterTheme.Daylight);
        RenderGrokEval(outDir, "grok-ve-eval-10in", 1280, 800, ClusterTheme.Night);
        RenderGrokEval(outDir, "grok-ve-eval-7in", 1024, 600, ClusterTheme.Night);
        RenderGrokEval(outDir, "grok-ve-eval-10in-daylight", 1280, 800, ClusterTheme.Daylight);
        RenderTrigger(outDir, "tooth-logger-10in", 1280, 800, ClusterTheme.Night, TriggerViewMode.Tooth);
        RenderTrigger(outDir, "tooth-logger-7in", 1024, 600, ClusterTheme.Night, TriggerViewMode.Tooth);
        RenderTrigger(outDir, "composite-logger-10in", 1280, 800, ClusterTheme.Night, TriggerViewMode.Composite);
        RenderTrigger(outDir, "composite-logger-7in", 1024, 600, ClusterTheme.Night, TriggerViewMode.Composite);
        RenderTrigger(outDir, "composite-logger-10in-daylight", 1280, 800, ClusterTheme.Daylight, TriggerViewMode.Composite);
    }

    static byte[] Encode(EcuDefinition def, DemoState s)
    {
        var b = new byte[512];
        void S(string n, double v) => ChannelEncoder.Set(def, b, n, v);
        S("rpm", s.Rpm); S("map", s.MapKpa); S("barometer", s.BaroKpa); S("tps", s.TpsPct); S("coolant", s.CltC); S("mat", s.MatC);
        S("batteryVoltage", s.BattV); S("afr1", s.Afr); S("afrtgt1", s.AfrTarget); S("advance", s.AdvanceDeg); S("pulseWidth1", s.PulseWidthMs);
        S("fuelload", s.FuelLoad); S("oilPressure", s.OilKpa); S("fuelPressure", s.FuelKpa); S("knk_rtd", s.KnockDeg); S("dutyCycle1", s.DutyPct); S("gear", s.Gear);
        return b;
    }

    static void RenderCluster(string dir, string name, int w, int h, ClusterState st, ClusterTheme th, ClusterMode mode, bool withTable = false)
    {
        using var bmp = new SKBitmap(w, h);
        using var canvas = new SKCanvas(bmp);
        var painter = new ClusterPainter { State = st, Theme = th, Mode = mode, VehicleName = "NB MIATA" };
        if (withTable) painter.PitTable = MakeTablePainter(th, st);
        painter.Draw(canvas, w, h);
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 90);
        using var fs = File.OpenWrite(Path.Combine(dir, name + ".png"));
        data.SaveTo(fs);
        Console.WriteLine(name + ".png");
    }

    static void RenderWorkshop(string dir, string name, int w, int h, ClusterTheme th)
    {
        var rpmBins = new double[] { 700, 900, 1200, 1400, 1700, 2000, 2400, 2800, 3200, 3600, 4000, 4500, 5000, 5600, 6200, 7000 };
        var loadBins = new double[] { 25, 30, 35, 40, 50, 60, 70, 80, 90, 100, 110, 120, 140, 160, 190, 220 };
        var z = new double[256];
        for (int r = 0; r < 16; r++) for (int c = 0; c < 16; c++) z[r * 16 + c] = Math.Round(28 + r * 2.9 + 22 * Math.Exp(-Math.Pow((c - 9) / 4.5, 2)), 1);
        var tbl = new TuneTable { Def = new("veTable1Tbl", "Fuel VE Table 1", "frpm_table1", "rpm", "fmap_table1", "fuelload", "veTable1", null, null), XBins = rpmBins, YBins = loadBins, Z = z, Digits = 1, Min = 0, Max = 400, Units = "%" };
        var samples = new List<AnalyzeSampleEx>();
        for (int i = 0; i < 400; i++) samples.Add(new(i * 0.05, 2800, 70, 13.4, 12.6, 88, 40, 2, 100, 0, 100, 40));
        var result = VeTuneEngine.Analyze(tbl, samples);
        using var bmp = new SKBitmap(w, h);
        using var canvas = new SKCanvas(bmp);
        var painter = new TablePainter { Theme = th };
        painter.View.Table = tbl; painter.View.Live = (2800, 70); painter.View.Selection = new CellRange(6, 7, 8, 9);
        painter.View.Evidence = result.Cells; painter.View.ShowCoverage = false;
        foreach (var c in result.Cells.Where(c => c.Confidence >= Confidence.Medium).Take(8)) painter.View.Accepted.Add((c.Row, c.Col));
        painter.Draw(canvas, w, h);
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 90);
        using var fs = File.OpenWrite(Path.Combine(dir, name + ".png"));
        data.SaveTo(fs);
        Console.WriteLine(name + ".png");
    }

    static void RenderGrokEval(string dir, string name, int w, int h, ClusterTheme th)
    {
        var rpmBins = new double[] { 700, 900, 1200, 1400, 1700, 2000, 2400, 2800, 3200, 3600, 4000, 4500, 5000, 5600, 6200, 7000 };
        var loadBins = new double[] { 25, 30, 35, 40, 50, 60, 70, 80, 90, 100, 110, 120, 140, 160, 190, 220 };
        var z = new double[256];
        for (int r = 0; r < 16; r++) for (int c = 0; c < 16; c++) z[r * 16 + c] = Math.Round(28 + r * 2.9 + 22 * Math.Exp(-Math.Pow((c - 9) / 4.5, 2)), 1);
        var tbl = new TuneTable { Def = new("veTable1Tbl", "Fuel VE Table 1", "frpm_table1", "rpm", "fmap_table1", "fuelload", "veTable1", null, null), XBins = rpmBins, YBins = loadBins, Z = z, Digits = 1, Min = 0, Max = 400, Units = "%" };
        var samples = new List<AnalyzeSampleEx>();
        for (int i = 0; i < 400; i++) samples.Add(new(i * 0.05, 2800, 70, 13.4, 12.6, 88, 40, 2, 100, 0, 100, 40));
        for (int i = 0; i < 80; i++) samples.Add(new(20 + i * 0.05, 4500, 160, 13.8, 12.5, 90, 80, 1, 100, 0, 100, 70));
        var result = VeTuneEngine.Analyze(tbl, samples);
        var vehicle = new WMT.Core.Vehicles.VehicleProfile { Name = "NB MIATA", Redline = 7200, Car = new() { Make = "Mazda", Model = "MX-5", Cylinders = 4, Aspiration = WMT.Core.Vehicles.Aspiration.Naturally } };
        var eval = new GrokTuneEvaluator(new MockGrokChatClient()).EvaluateAsync(new(vehicle, tbl, result), new() { DemoMode = true }).GetAwaiter().GetResult();
        using var bmp = new SKBitmap(w, h);
        using var canvas = new SKCanvas(bmp);
        var painter = new GrokEvalPainter { Theme = th };
        painter.View.Table = tbl; painter.View.Analysis = result; painter.View.Evaluation = eval;
        foreach (var a in eval.Adjustments.Where(a => a.Action != GrokCellAction.Reject).Take(8)) painter.View.Accepted.Add((a.Row, a.Col));
        painter.Table.View.Live = (2800, 70); painter.Table.View.Selection = new CellRange(6, 7, 8, 9);
        painter.Draw(canvas, w, h);
        Save(dir, name, bmp);
    }

    static void RenderTrigger(string dir, string name, int w, int h, ClusterTheme th, TriggerViewMode mode)
    {
        using var bmp = new SKBitmap(w, h);
        using var canvas = new SKCanvas(bmp);
        var painter = new TriggerLogPainter { Theme = th };
        painter.View.Mode = mode;
        painter.View.Simulated = true;
        painter.View.Tooth = WMT.Core.Logging.FakeTriggerLog.Tooth(syncLoss: true);
        painter.View.Composite = WMT.Core.Logging.FakeTriggerLog.Composite(syncLoss: true);
        painter.View.WindowCount = mode == TriggerViewMode.Tooth ? 72 : 70;
        painter.Draw(canvas, w, h);
        Save(dir, name, bmp);
    }

    static void Save(string dir, string name, SKBitmap bmp)
    {
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 90);
        using var fs = File.OpenWrite(Path.Combine(dir, name + ".png"));
        data.SaveTo(fs);
        Console.WriteLine(name + ".png");
    }

    static TablePainter MakeTablePainter(ClusterTheme th, ClusterState st)
    {
        var rpmBins = new double[] { 700, 900, 1200, 1400, 1700, 2000, 2400, 2800, 3200, 3600, 4000, 4500, 5000, 5600, 6200, 7000 };
        var loadBins = new double[] { 25, 30, 35, 40, 50, 60, 70, 80, 90, 100, 110, 120, 140, 160, 190, 220 };
        var z = new double[256];
        for (int r = 0; r < 16; r++) for (int c = 0; c < 16; c++) z[r * 16 + c] = Math.Round(28 + r * 2.9 + 22 * Math.Exp(-Math.Pow((c - 9) / 4.5, 2)), 1);
        var tbl = new TuneTable { Def = new("veTable1Tbl", "Fuel VE Table 1", "frpm_table1", "rpm", "fmap_table1", "fuelload", "veTable1", null, null), XBins = rpmBins, YBins = loadBins, Z = z, Digits = 1, Min = 0, Max = 400, Units = "%" };
        var p = new TablePainter { Theme = th };
        p.View.Table = tbl;
        if (st.LiveRpm is { } rpm && st.LiveLoad is { } ld) p.View.Live = (rpm, ld);
        return p;
    }
}
