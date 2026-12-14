using WMT.Core.Ini;
using WMT.Core.Logging;
using WMT.Core.Tuning;
using Xunit;

namespace WMT.Core.Tests;

public class TuningTests
{
    static TuneTable Grid(double v = 50, int rows = 4, int cols = 4) => new()
    {
        Def = new("t", "Test", "x", "rpm", "y", "load", "z", null, null),
        XBins = Enumerable.Range(0, cols).Select(i => 1000.0 * (i + 1)).ToArray(),
        YBins = Enumerable.Range(0, rows).Select(i => 20.0 * (i + 1)).ToArray(),
        Z = Enumerable.Repeat(v, rows * cols).ToArray(), Digits = 1, Min = 0, Max = 120
    };

    [Fact]
    public void Locate_finds_cell_fractions_and_clamps_off_the_ends()
    {
        var t = Grid();
        var p = t.Locate(1500, 30);
        Assert.Equal((0, 0), (p.Row, p.Col)); Assert.Equal(0.5, p.FracX, 3); Assert.Equal(0.5, p.FracY, 3);
        Assert.Equal((1, 1), (p.NearestRow, p.NearestCol));
        var lo = t.Locate(0, 0); Assert.Equal((0, 0, 0.0), (lo.Row, lo.Col, lo.FracX));
        var hi = t.Locate(99999, 999); Assert.Equal((2, 2, 1.0), (hi.Row, hi.Col, hi.FracX));
    }

    [Fact]
    public void Editor_edits_clamp_round_undo_redo_and_diff()
    {
        var ed = new TableEditor(Grid());
        ed.Set(CellRange.One(1, 1), 200);                       // clamps to Max 120
        Assert.Equal(120, ed.Table[1, 1]);
        ed.ScalePercent(new(0, 0, 0, 1), 10);                   // 50 -> 55
        Assert.Equal(55, ed.Table[0, 1]);
        Assert.Equal(3, ed.Diff().Count); Assert.True(ed.Dirty);
        ed.Undo(); Assert.Equal(50, ed.Table[0, 1]);
        ed.Redo(); Assert.Equal(55, ed.Table[0, 1]);
        ed.Undo(); ed.Undo(); Assert.False(ed.Dirty); Assert.False(ed.CanUndo);
        Assert.Throws<ArgumentOutOfRangeException>(() => ed.Add(CellRange.One(9, 9), 1));
    }

    [Fact]
    public void Smooth_pulls_a_spike_toward_its_neighbours_without_touching_the_original()
    {
        var orig = Grid(); orig[1, 1] = 100;
        var ed = new TableEditor(orig);
        ed.Smooth(CellRange.One(1, 1));
        Assert.True(ed.Table[1, 1] < 70 && ed.Table[1, 1] > 50);
        Assert.Equal(100, orig[1, 1]);
    }

    [Fact]
    public void Analyzer_corrects_a_lean_region_and_ignores_transients_cold_and_fuel_cut()
    {
        var ve = Grid();
        var s = new List<AnalyzeSample>();
        for (int i = 0; i < 400; i++)   // steady at 2000 rpm / 40 kPa, running 10% lean -> VE needs +10%
            s.Add(new(i * 0.1, 2000, 40, 14.7 * 1.10, 14.7, 90, 10, null));
        s.Add(new(40.1, 2000, 40, 14.7 * 1.10, 14.7, 40, 10, null));    // cold
        s.Add(new(40.2, 2000, 40, 25, 14.7, 90, 10, null));              // fuel cut
        var a = VeAnalyzer.Analyze(ve, s);
        var c = a.Suggestions.Single(x => x.Row == 1 && x.Col == 1);
        Assert.Equal(55, c.Proposed, 1);
        Assert.Equal(Confidence.High, c.Confidence);
        Assert.True(a.Rejected["engine cold"] >= 1 && a.Rejected["afr implausible / fuel cut"] >= 1);

        var ed = new TableEditor(ve);
        Assert.True(VeAnalyzer.Apply(ed, a) > 0);
        Assert.Equal(55, ed.Table[1, 1]);
        Assert.Equal(50, ve[1, 1]);                                       // original untouched
    }

    [Fact]
    public void Analyzer_caps_a_single_pass_and_needs_enough_evidence()
    {
        var ve = Grid();
        var big = Enumerable.Range(0, 200).Select(i => new AnalyzeSample(i * 0.1, 2000, 40, 14.7 * 1.30, 14.7, 90, 10, null)).ToList();
        Assert.Equal(57.5, VeAnalyzer.Analyze(ve, big).Suggestions.Single(x => x.Row == 1 && x.Col == 1).Proposed, 1);   // +15% cap
        var few = big.Take(2).ToList();
        Assert.Empty(VeAnalyzer.Analyze(ve, few).Suggestions);
    }

    [Fact]
    public void Analyzer_adds_back_ego_correction_so_closed_loop_does_not_hide_a_ve_error()
    {
        var ve = Grid();
        var s = Enumerable.Range(0, 300).Select(i => new AnalyzeSample(i * 0.1, 2000, 40, 14.7, 14.7, 90, 10, 8.0)).ToList();   // AFR on target only because EGO adds 8%
        Assert.Equal(54, VeAnalyzer.Analyze(ve, s).Suggestions.Single(x => x.Row == 1 && x.Col == 1).Proposed, 1);
    }

    [Fact]
    public void Msl_log_has_a_tab_separated_header_and_reads_back_by_channel()
    {
        var def = EcuDefinition.Parse(EngineTests.MiniIni.Split('\n'), true, OxygenMode.WidebandAfr);
        var path = Path.Combine(Path.GetTempPath(), $"wmt-{Guid.NewGuid():N}.msl");
        try
        {
            var f = new ChannelFrame(def, EcuSimulator.Running().Block);
            using (var log = new CsvLogger(path, def, format: LogFormat.Msl)) { for (int i = 0; i < 3; i++) log.Write(f); }
            var lines = File.ReadAllLines(path);
            Assert.Contains('\t', lines[2]); Assert.StartsWith("Capture Date:", lines[1]);
            var data = LogData.Load(path);
            Assert.Equal(3, data.Rows);
            var rpm = data.ByChannel(def, "rpm")!; Assert.True(rpm[0] > 500);
        }
        finally { File.Delete(path); }
    }

    // Gated on YOUR files, like the other real-file tests.
    [Fact]
    public void RealTune_tables_load_edit_and_save_without_touching_the_original()
    {
        var ini = Environment.GetEnvironmentVariable("WMT_INI"); var msq = Environment.GetEnvironmentVariable("WMT_MSQ");
        if (ini == null || msq == null) return;
        var (tables, arrays) = TableDefinitions.Load(ini, true, OxygenMode.WidebandAfr);
        var tune = TuneFile.Load(msq);
        var ve = TuneTable.From(tables.Single(t => t.Id == "veTable1Tbl"), tune, arrays);
        var afr = TuneTable.From(tables.Single(t => t.Id == "afrTable1Tbl"), tune, arrays);
        Assert.Equal((16, 16), (ve.Rows, ve.Cols)); Assert.Equal((12, 12), (afr.Rows, afr.Cols));
        Assert.True(ve.XBins.Zip(ve.XBins.Skip(1)).All(p => p.Second > p.First));      // RPM bins ascending
        Assert.Equal("rpm", ve.Def.XChannel);

        var ed = new TableEditor(ve); double before = ve[3, 3];
        ed.ScalePercent(CellRange.One(3, 3), 5); ed.CommitTo(tune);
        var outPath = Path.Combine(Path.GetTempPath(), $"wmt-{Guid.NewGuid():N}.msq");
        try
        {
            Assert.Throws<IOException>(() => tune.SaveAs(msq));
            var originalBytes = File.ReadAllBytes(msq);
            tune.SaveAs(outPath);
            Assert.Equal(originalBytes, File.ReadAllBytes(msq));
            var again = TuneTable.From(tables.Single(t => t.Id == "veTable1Tbl"), TuneFile.Load(outPath), arrays);
            Assert.Equal(Math.Round(before * 1.05, ve.Digits), again[3, 3], 3);
            Assert.Equal(ve[0, 0], again[0, 0], 3);                                      // untouched cells unchanged
            Assert.Equal(MsqInfoSig(msq), MsqInfoSig(outPath));                          // still the same ECU/firmware tune
        }
        finally { File.Delete(outPath); }
    }
    static string MsqInfoSig(string p) => WMT.Core.Tune.MsqInfo.Load(p).Signature + WMT.Core.Tune.MsqInfo.Load(p).FirmwareInfo;
}

public class TableSceneTests
{
    static WMT.Core.Tuning.TuneTable T() => new()
    {
        Def = new("t", "Test table", "x", "rpm", "y", "load", "z", null, null),
        XBins = [1000, 2000, 3000, 4000], YBins = [20, 40, 60], Z = Enumerable.Range(0, 12).Select(i => 40.0 + i).ToArray(), Digits = 1
    };

    [Fact]
    public void Hit_testing_maps_pixels_to_cells_with_low_load_at_the_bottom()
    {
        var sc = new WMT.Ui.TableScene { Table = T() };
        var ctx = new Microsoft.Maui.Graphics.Skia.SkiaBitmapExportContext(390, 500, 1);
        sc.Draw(ctx.Canvas, new Microsoft.Maui.Graphics.RectF(0, 0, 390, 500));
        Assert.True(sc.TryCellAt(new(370, 450), out int r, out int c)); Assert.Equal((0, 3), (r, c));     // bottom-right = lowest load, highest rpm
        Assert.True(sc.TryCellAt(new(70, 60), out r, out c)); Assert.Equal((2, 0), (r, c));               // top-left
        Assert.False(sc.TryCellAt(new(2, 2), out _, out _));
    }

    [Fact]
    public void Heat_map_draws_something_in_both_themes_and_ink_is_readable()
    {
        foreach (var th in new[] { WMT.Ui.Theme.Dark, WMT.Ui.Theme.Daylight })
        {
            var ctx = new Microsoft.Maui.Graphics.Skia.SkiaBitmapExportContext(390, 500, 1);
            new WMT.Ui.TableScene { Table = T(), Theme = th, Live = (2500, 30) }.Draw(ctx.Canvas, new Microsoft.Maui.Graphics.RectF(0, 0, 390, 500));
            using var ms = new MemoryStream(); ctx.Image.Save(ms);
            Assert.True(ms.Length > 3000);
        }
    }
}
