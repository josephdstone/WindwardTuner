using Microsoft.Maui.Graphics;
using Microsoft.Maui.Graphics.Skia;
using SkiaSharp;
using WMT.Core.Demo;
using WMT.Core.Ini;
using WMT.Core.Ui;
using WMT.Ui;
using Xunit;

namespace WMT.Core.Tests;

public class DashboardStateTests
{
    static readonly LinkBadge Live = new(LinkKind.Live, "LIVE");

    static DashboardState Build(Dictionary<string, double> v, bool celsius = true)
        => DashboardState.From(k => v.TryGetValue(k, out var d) ? d : null, new DashboardOptions { Celsius = celsius }, Live);

    static Dictionary<string, double> Healthy() => new()
    {
        ["rpm"] = 2850, ["map"] = 48, ["barometer"] = 101.3, ["coolant"] = 88, ["batteryVoltage"] = 14.0,
        ["afr1"] = 14.7, ["afrtgt1"] = 14.7, ["tps"] = 18, ["advance"] = 33, ["pulseWidth1"] = 3.2
    };

    [Fact]
    public void Healthy_engine_shows_values_and_no_warnings()
    {
        var s = Build(Healthy());
        Assert.Equal("2850", s.Rpm.Value); Assert.Equal("14.7", s.Afr.Value); Assert.Equal("14.0", s.Batt.Value); Assert.Equal("88", s.Clt.Value);
        Assert.All(new[] { s.Rpm, s.Afr, s.Map, s.Clt, s.Batt, s.Tps }, t => Assert.Equal(Severity.Normal, t.Severity));
        Assert.Equal("ON TARGET", s.Afr.Badge);
    }

    [Fact]
    public void Missing_values_are_dashes_flagged_NO_DATA_and_never_zero()
    {
        var s = DashboardState.From(_ => null, new DashboardOptions(), new LinkBadge(LinkKind.Reconnecting, "RECONNECTING"));
        Assert.All(new[] { s.Rpm, s.Afr, s.Map, s.Clt, s.Batt, s.Tps, s.Adv, s.Pw }, t => { Assert.Equal("—", t.Value); Assert.Equal("NO DATA", t.Badge); Assert.False(t.HasData); });
        Assert.Contains("no data", s.Summary);
    }

    [Theory]
    [InlineData(6600, Severity.Normal)] [InlineData(6800, Severity.Warn)] [InlineData(7200, Severity.Danger)]
    public void Rpm_warns_near_and_at_redline(double rpm, Severity expected)
    { var v = Healthy(); v["rpm"] = rpm; Assert.Equal(expected, Build(v).Rpm.Severity); }

    [Theory]
    [InlineData(99, Severity.Normal)] [InlineData(101, Severity.Warn)] [InlineData(109, Severity.Danger)]
    public void Coolant_thresholds_hold_in_celsius(double c, Severity expected)
    { var v = Healthy(); v["coolant"] = c; Assert.Equal(expected, Build(v).Clt.Severity); }

    [Fact]
    public void Coolant_thresholds_are_unit_aware_in_fahrenheit()
    {
        var v = Healthy(); v["coolant"] = 212;           // 100 C
        var s = Build(v, celsius: false);
        Assert.Equal("°F", s.Clt.Unit); Assert.Equal(Severity.Warn, s.Clt.Severity);
        v["coolant"] = 190; Assert.Equal(Severity.Normal, Build(v, celsius: false).Clt.Severity);
    }

    [Fact]
    public void Lean_under_load_is_dangerous_but_decel_lean_is_expected()
    {
        var v = Healthy(); v["afr1"] = 16.2; v["afrtgt1"] = 12.6; v["tps"] = 80;
        var s = Build(v); Assert.Equal(Severity.Danger, s.Afr.Severity); Assert.Equal("LEAN", s.Afr.Badge);
        v["tps"] = 0; v["afr1"] = 18.5; v["afrtgt1"] = 14.7;
        s = Build(v); Assert.Equal(Severity.Normal, s.Afr.Severity); Assert.Equal("DECEL", s.Afr.Badge);
    }

    [Fact]
    public void Boost_is_reported_relative_to_barometric_pressure()
    {
        var v = Healthy(); v["map"] = 151.3;
        Assert.Equal("BOOST 7.3 psi", Build(v).Map.Badge);   // 50 kPa over 101.3 = 7.25 psi
        v["map"] = 60; Assert.Null(Build(v).Map.Badge);
    }

    [Fact]
    public void Implausible_barometer_reading_does_not_invent_boost()
    {
        var v = Healthy(); v["map"] = 96; v["barometer"] = 0;          // sensor unset
        Assert.Null(Build(v).Map.Badge);
    }

    [Fact]
    public void Low_battery_only_alarms_with_the_engine_running()
    {
        var v = Healthy(); v["batteryVoltage"] = 11.9;
        Assert.Equal(Severity.Warn, Build(v).Batt.Severity);
        v["rpm"] = 0; Assert.Equal(Severity.Normal, Build(v).Batt.Severity);   // key-on, engine off
    }

    [Fact]
    public void Every_warning_carries_words_not_just_colour()
    {
        var v = Healthy(); v["rpm"] = 7400; v["coolant"] = 112; v["batteryVoltage"] = 11.0; v["afr1"] = 16.5; v["afrtgt1"] = 12.6; v["tps"] = 90;
        var s = Build(v);
        foreach (var t in new[] { s.Rpm, s.Afr, s.Clt, s.Batt }) { Assert.NotEqual(Severity.Normal, t.Severity); Assert.False(string.IsNullOrEmpty(t.Badge)); }
    }

    [Fact]
    public void Screen_reader_summary_is_plain_language_and_labels_demo()
    {
        var s = DashboardState.From(k => Healthy().TryGetValue(k, out var d) ? d : null, new DashboardOptions(), new LinkBadge(LinkKind.Demo, "DEMO"));
        Assert.StartsWith("Demo mode, simulated data.", s.Summary);
        Assert.Contains("Engine speed 2850 rpm", s.Summary); Assert.Contains("Battery 14.0 volts", s.Summary);
    }

    [Fact]
    public void History_ring_keeps_only_the_latest_samples_in_order()
    {
        var h = new SampleHistory(5);
        for (int i = 1; i <= 8; i++) h.Push("x", i / 10.0);
        Assert.Equal([0.4f, 0.5f, 0.6f, 0.7f, 0.8f], h.Snapshot("x"));
        Assert.Empty(h.Snapshot("nothing"));
    }
}

public class DashboardRenderingTests
{
    public static IEnumerable<object[]> Sizes() =>
        new (int w, int h)[] { (320, 568), (360, 640), (390, 844), (430, 932), (844, 390), (932, 430), (1194, 834), (1366, 1024), (1440, 900), (2560, 1440) }
            .Select(s => new object[] { s.w, s.h });

    [Theory, MemberData(nameof(Sizes))]
    public void Layout_fits_the_screen_with_no_overlaps_and_readable_tiles(int w, int h)
    {
        var bounds = new RectF(0, 0, w, h); var plan = LayoutPlan.Compute(bounds);
        var cards = plan.Cards.ToList();
        foreach (var c in cards)
        {
            Assert.True(c.Left >= -0.01 && c.Top >= -0.01 && c.Right <= w + 0.01 && c.Bottom <= h + 0.01, $"card {c} outside {w}x{h}");
            Assert.True(c.Width > 40 && c.Height > 40, $"card {c} too small");
        }
        for (int i = 0; i < cards.Count; i++)
            for (int j = i + 1; j < cards.Count; j++)
                Assert.False(cards[i].IntersectsWith(Shrink(cards[j], 0.5f)), $"cards {i} and {j} overlap at {w}x{h}");
        Assert.All(plan.Tiles, t => { Assert.True(t.Height >= 52, $"tile height {t.Height} at {w}x{h}"); Assert.True(t.Width >= 120); });
        Assert.True(plan.Header.Bottom <= plan.Hero.Top + 0.01f);
        // no stretched slabs: every tile stays within a sane aspect ratio even on enormous windows
        Assert.All(plan.Tiles, t => Assert.InRange(t.Height / t.Width, 0.25, 1.6));
    }
    static RectF Shrink(RectF r, float d) => new(r.X + d, r.Y + d, r.Width - 2 * d, r.Height - 2 * d);

    static DashboardState Demo(double t, Func<DemoState, DemoState>? tweak = null, bool celsius = true)
    {
        var def = DemoDefinition.Load(celsius); var s = new DemoScenario().At(t); if (tweak != null) s = tweak(s);
        var b = new byte[512];
        foreach (var (n, v) in new[] { ("rpm", s.Rpm), ("map", s.MapKpa), ("barometer", s.BaroKpa), ("tps", s.TpsPct), ("coolant", s.CltC), ("batteryVoltage", s.BattV),
                                       ("afr1", s.Afr), ("afrtgt1", s.AfrTarget), ("advance", s.AdvanceDeg), ("pulseWidth1", s.PulseWidthMs) })
            ChannelEncoder.Set(def, b, n, v);
        var f = new ChannelFrame(def, b);
        return DashboardState.From(f.TryGet, new DashboardOptions { Celsius = celsius }, new LinkBadge(LinkKind.Live, "LIVE"));
    }

    static SKBitmap Render(DashboardState st, Theme th, int w, int h)
    {
        var ctx = new SkiaBitmapExportContext(w, h, 1);
        new DashboardScene { State = st, Theme = th }.Draw(ctx.Canvas, new RectF(0, 0, w, h));
        using var ms = new MemoryStream(); ctx.WriteToStream(ms); ms.Position = 0;
        return SKBitmap.Decode(ms);
    }

    // Counts pixels clearly different from the card background inside a region: a missing/clipped label leaves ~0.
    static int InkPixels(SKBitmap bmp, RectF r, Color card)
    {
        var bg = new SKColor((byte)(card.Red * 255), (byte)(card.Green * 255), (byte)(card.Blue * 255)); int n = 0;
        for (int y = Math.Max(0, (int)r.Top); y < Math.Min(bmp.Height, (int)r.Bottom); y++)
            for (int x = Math.Max(0, (int)r.Left); x < Math.Min(bmp.Width, (int)r.Right); x++)
            { var p = bmp.GetPixel(x, y); if (Math.Abs(p.Red - bg.Red) + Math.Abs(p.Green - bg.Green) + Math.Abs(p.Blue - bg.Blue) > 150) n++; }
        return n;
    }

    [Theory, MemberData(nameof(Sizes))]
    public void Big_readouts_are_actually_drawn_at_every_size_in_both_themes(int w, int h)
    {
        foreach (var th in new[] { Theme.Dark, Theme.Daylight })
        {
            using var bmp = Render(Demo(12.5), th, w, h); var plan = LayoutPlan.Compute(new RectF(0, 0, w, h));
            // regression guard: DrawString silently drops text taller than its box; the hero number and every tile value must leave ink
            var hero = plan.Hero; Assert.True(InkPixels(bmp, new RectF(hero.Center.X - hero.Width * 0.2f, hero.Center.Y - hero.Height * 0.05f, hero.Width * 0.4f, hero.Height * 0.14f), th.Bg1) > 40, $"hero number missing at {w}x{h}");
            foreach (var t in plan.Tiles.Prepend(plan.Afr))
                Assert.True(InkPixels(bmp, new RectF(t.X + t.Width * 0.04f, t.Y + t.Height * 0.12f, t.Width * 0.40f, Math.Min(t.Height * 0.45f, 120)), th.Bg1) > 20, $"tile value missing at {w}x{h}");
        }
    }

    [Fact]
    public void Warning_states_and_no_data_render_without_error()
    {
        var warn = Demo(20, s => s with { Rpm = 7350, CltC = 104, BattV = 11.8, Afr = 15.9, AfrTarget = 12.6, TpsPct = 90, MapKpa = 235 });
        using var a = Render(warn, Theme.Dark, 390, 844);
        var none = DashboardState.From(_ => null, new DashboardOptions(), new LinkBadge(LinkKind.Offline, "OFFLINE"));
        using var b = Render(none, Theme.Daylight, 844, 390);
        using var c = Render(Demo(12.5, celsius: false), Theme.Dark, 390, 844);     // Fahrenheit path
        Assert.NotEqual(Render(Demo(12.5), Theme.Dark, 390, 844).GetPixel(195, 400), SKColors.Transparent);
    }

    [Fact]
    public void A_frame_draws_fast_enough_for_older_devices()
    {
        var st = Demo(12.5); var scene = new DashboardScene { State = st };
        var ctx = new SkiaBitmapExportContext(390, 844, 1);
        for (int i = 0; i < 5; i++) scene.Draw(ctx.Canvas, new RectF(0, 0, 390, 844));   // warm-up
        var sw = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < 60; i++) scene.Draw(ctx.Canvas, new RectF(0, 0, 390, 844));
        double ms = sw.Elapsed.TotalMilliseconds / 60;
        // software-rendered on a CI core; real devices use the GPU. The budget is for catching accidental 10x regressions.
        Assert.True(ms < 80, $"{ms:0.0} ms per frame");
    }

    static double Lum(Color c)
    {
        static double L(float v) => v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
        return 0.2126 * L(c.Red) + 0.7152 * L(c.Green) + 0.0722 * L(c.Blue);
    }
    static double Contrast(Color a, Color b) { double x = Lum(a), y = Lum(b); return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05); }

    [Theory]
    [InlineData("dark")] [InlineData("daylight")]
    public void Text_and_status_colours_meet_WCAG_contrast_on_cards(string name)
    {
        var t = name == "dark" ? Theme.Dark : Theme.Daylight;
        Assert.True(Contrast(t.Text, t.Bg1) >= 7, $"Text {Contrast(t.Text, t.Bg1):0.0}");
        foreach (var (n, c) in new[] { ("TextDim", t.TextDim), ("Accent", t.Accent), ("Ok", t.Ok), ("Warn", t.Warn), ("Danger", t.Danger), ("Demo", t.Demo) })
            Assert.True(Contrast(c, t.Bg1) >= 4.5, $"{name} {n} on card = {Contrast(c, t.Bg1):0.0}:1");
        Assert.True(Contrast(t.Text, t.Bg0) >= 7);
    }
}
