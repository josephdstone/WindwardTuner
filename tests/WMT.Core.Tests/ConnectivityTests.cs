using WMT.Core.Protocol;
using Xunit;

namespace WMT.Core.Tests;

public class TransportTargetTests
{
    [Theory]
    [InlineData("192.168.4.1", TransportKind.Tcp, "192.168.4.1", 23)]
    [InlineData("192.168.4.1:8080", TransportKind.Tcp, "192.168.4.1", 8080)]
    [InlineData("tcp:ecu.local:35000", TransportKind.Tcp, "ecu.local", 35000)]
    [InlineData("spp:HC-05", TransportKind.ClassicSpp, "HC-05", 0)]
    [InlineData("ble:MS3-Link", TransportKind.Ble, "MS3-Link", 0)]
    [InlineData("  MS3-Link  ", TransportKind.Ble, "MS3-Link", 0)]
    [InlineData("HM-10", TransportKind.Ble, "HM-10", 0)]
    public void Parses_what_the_user_types(string text, TransportKind kind, string name, int port)
        => Assert.Equal(new TransportTarget(kind, name, port), TransportTarget.Parse(text));

    [Theory]
    [InlineData("")] [InlineData("   ")] [InlineData("10.0.0.1:99999")]
    public void Rejects_unusable_input(string text) => Assert.Throws<ArgumentException>(() => TransportTarget.Parse(text));
}

public class BleTransportTests
{
    static (Ms3Session s, FakeBleDevice dev, EcuSimulator sim, BleUartTransport t) Rig(BleLayout l, Action<FakeBleDevice>? cfg = null)
    {
        var sim = EcuSimulator.Running(); var dev = new FakeBleDevice(sim, l); cfg?.Invoke(dev);
        var t = new BleUartTransport(dev, "MS3-Link");
        return (new Ms3Session(t, Ini.EcuDefinition.Parse(EngineTests.MiniIni.Split('\n'), true, Ini.OxygenMode.WidebandAfr)) { ReadTimeout = TimeSpan.FromSeconds(2) }, dev, sim, t);
    }

    [Theory]
    [InlineData(BleLayout.Nordic, "Nordic UART")]
    [InlineData(BleLayout.Hm10, "HM-10 / FFE0")]
    [InlineData(BleLayout.VendorGeneric, "Generic UART")]
    public async Task Detects_adapter_profile_and_talks_to_the_ecu(BleLayout layout, string expected)
    {
        var (s, dev, _, t) = Rig(layout);
        var id = await s.ConnectAsync();
        Assert.Equal("1.6.1", id.Firmware);
        Assert.StartsWith(expected, t.ProfileName);
        Assert.Equal("MS3-Link", dev.RequestedName);
        // 253-byte block arrives as 20-byte notifications and is reassembled exactly
        var raw = await s.ReadRealtimeAsync(253);
        Assert.Equal(2850, (raw[6] << 8) | raw[7]);
        Assert.Equal(147, raw[252]);
    }

    [Fact]
    public async Task Commands_go_out_as_one_write_without_response()
    {
        var (s, dev, _, _) = Rig(BleLayout.Nordic);
        await s.ConnectAsync();
        Assert.All(dev.WriteSizes, w => Assert.Equal(7, w));
        Assert.True(dev.LastWriteWithoutResponse);
    }

    [Fact]
    public async Task Long_writes_are_split_to_the_mtu()
    {
        var (_, dev, _, t) = Rig(BleLayout.Nordic);
        await t.OpenAsync(default);
        var seven = new byte[] { 0x72, 0, 0x0f, 0, 0, 0, 0x14 };
        await t.WriteAsync(Enumerable.Repeat(seven, 7).SelectMany(x => x).ToArray(), default);   // 49 bytes
        Assert.Equal([20, 20, 9], dev.WriteSizes);
    }

    [Fact]
    public async Task Adapter_without_a_serial_service_is_a_fatal_clear_error()
    {
        var (s, _, _, _) = Rig(BleLayout.NoSerialService);
        var ex = await Assert.ThrowsAsync<FatalLinkException>(() => s.ConnectAsync());
        Assert.Contains("no serial-style service", ex.Message);
    }

    [Fact]
    public async Task Link_loss_mid_read_surfaces_as_IOException()
    {
        var (s, _, _, _) = Rig(BleLayout.Nordic, d => d.DropAfterRealtime = 0);
        await s.ConnectAsync();
        await Assert.ThrowsAsync<IOException>(() => s.ReadRealtimeAsync(20));
    }

    [Fact]
    public async Task Slow_link_still_returns_complete_frames()
    {
        var (s, _, _, _) = Rig(BleLayout.Nordic, d => d.Latency = 5);   // 5 ms per notification
        await s.ConnectAsync();
        Assert.Equal(253, (await s.ReadRealtimeAsync(253)).Length);
    }

    [Fact]
    public async Task Dashboard_polling_asks_for_ranges_not_the_whole_block()
    {
        var def = Ini.EcuDefinition.Parse(EngineTests.MiniIni.Split('\n'), true, Ini.OxygenMode.WidebandAfr);
        var ranges = Ms3Session.NeededRanges(def, WMT.Core.LiveRunner.DashboardChannels);
        Assert.Equal([(6, 2), (16, 4), (22, 2), (26, 2), (252, 1)], Ms3Session.NeededRanges(def, WMT.Core.LiveRunner.DashboardChannels, maxGap: 0));
        Assert.Equal([(6, 22), (252, 1)], ranges);     // default gap merges the low block, keeps AFR separate
        Assert.True(ranges.Sum(r => r.Length) < 30);   // still a small slice of the 253-byte block
    }
}

public class DesktopAndEfficiencyTests
{
    [Theory]
    [InlineData("com:COM3", "COM3", 115200)]
    [InlineData("com:COM12@57600", "COM12", 57600)]
    [InlineData("serial:/dev/tty.usbserial-1410", "/dev/tty.usbserial-1410", 115200)]
    [InlineData("serial:/dev/ttyUSB0@115200", "/dev/ttyUSB0", 115200)]
    public void Parses_desktop_serial_targets(string text, string name, int baud)
        => Assert.Equal(new TransportTarget(TransportKind.Serial, name, baud), TransportTarget.Parse(text));

    [Fact] public void Rejects_bad_baud() => Assert.Throws<ArgumentException>(() => TransportTarget.Parse("com:COM3@12"));

    [Fact]
    public void Ble_prefers_fewer_larger_reads_than_a_wired_link()
    {
        Assert.Equal(24, ((IEcuTransport)new FakeEcu()).PreferredRangeMergeGap);
        Assert.Equal(128, new BleUartTransport(new FakeBleDevice(EcuSimulator.Running()), "x").PreferredRangeMergeGap);
        var def = Ini.EcuDefinition.Parse(EngineTests.MiniIni.Split('\n'), true, Ini.OxygenMode.WidebandAfr);
        string[] ch = [.. LiveRunner.DashboardChannels, "seconds", "boostpsig"];
        Assert.Equal(2, Ms3Session.NeededRanges(def, ch, 24).Count);   // AFR at byte 252 stays separate on a wired link
        Assert.Single(Ms3Session.NeededRanges(def, ch, 300));          // a wide gap folds everything into one read
    }

    [Fact]
    public void Throttle_limits_ui_updates_to_the_interval()
    {
        long now = 0;
        var t = new SampleThrottle(TimeSpan.FromMilliseconds(100), () => now);
        int shown = 0;
        for (int i = 0; i < 100; i++) { now = i * TimeSpan.TicksPerMillisecond * 20; if (t.ShouldUpdate()) shown++; }  // 50 Hz input for 2 s
        Assert.InRange(shown, 19, 21);   // ~10 Hz
    }

    // Windows refuses a plain File.ReadAllLines on a file another handle still has open for writing; open it shared, as a log viewer would.
    static string[] ReadWhileOpen(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var sr = new StreamReader(fs); var lines = new List<string>(); string? l; while ((l = sr.ReadLine()) != null) lines.Add(l); return [.. lines];
    }

    [Fact]
    public void Logger_flushes_on_a_timer_not_every_row_and_always_on_dispose()
    {
        var def = Ini.EcuDefinition.Parse(EngineTests.MiniIni.Split('\n'), true, Ini.OxygenMode.WidebandAfr);
        var path = Path.Combine(Path.GetTempPath(), $"wmt-{Guid.NewGuid():N}.csv");
        try
        {
            var f = new Ini.ChannelFrame(def, EcuSimulator.Running().Block);
            using (var log = new Logging.CsvLogger(path, def, flushInterval: TimeSpan.FromHours(1)))
            {
                for (int i = 0; i < 5; i++) log.Write(f);
                Assert.Equal(2, ReadWhileOpen(path).Length);      // only the header reached disk so far
                log.Flush();
                Assert.Equal(7, ReadWhileOpen(path).Length);
                log.Write(f);
            }
            Assert.Equal(8, ReadWhileOpen(path).Length);          // dispose flushed the last row
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Steady_state_decode_and_logging_stay_cheap()
    {
        var def = Ini.EcuDefinition.Parse(EngineTests.MiniIni.Split('\n'), true, Ini.OxygenMode.WidebandAfr);
        var raw = EcuSimulator.Running().Block;
        var cache = new Dictionary<string, Ini.Expression>();
        var path = Path.Combine(Path.GetTempPath(), $"wmt-{Guid.NewGuid():N}.csv");
        try
        {
            using var log = new Logging.CsvLogger(path, def);
            for (int i = 0; i < 2000; i++) log.Write(new Ini.ChannelFrame(def, [(0, raw)], null, cache));   // warm-up
            long a = GC.GetAllocatedBytesForCurrentThread(); var sw = System.Diagnostics.Stopwatch.StartNew();
            const int N = 20000;
            for (int i = 0; i < N; i++)
            {
                var f = new Ini.ChannelFrame(def, [(0, raw)], null, cache);
                log.Write(f); Ini.FrameValidator.Check(f, def);
            }
            double us = sw.Elapsed.TotalMilliseconds * 1000 / N; long bytes = (GC.GetAllocatedBytesForCurrentThread() - a) / N;
            // Generous budgets (a 2015-era phone is ~10-20x slower than this box and the link delivers 20-50 samples/s).
            Assert.True(us < 200, $"{us:0} us per sample");
            Assert.True(bytes < 8_000, $"{bytes} B allocated per sample");
        }
        finally { File.Delete(path); }
    }
}

public sealed class DemoModeTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "wmt-demo-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    [Theory] [InlineData("demo")] [InlineData("DEMO")] [InlineData(" demo: ")]
    public void Demo_target_parses(string text) => Assert.Equal(TransportKind.Demo, TransportTarget.Parse(text).Kind);

    [Theory]
    [InlineData("rpm", 2850.0)] [InlineData("map", 96.3)] [InlineData("batteryVoltage", 13.8)] [InlineData("afr1", 12.6)]
    [InlineData("coolant", 88.4)] [InlineData("advance", -3.5)] [InlineData("egocor1", -2.4)]
    public void Encoder_round_trips_through_the_decoder_in_both_unit_systems(string ch, double v)
    {
        foreach (var celsius in new[] { true, false })
        {
            var def = Demo.DemoDefinition.Load(celsius);
            var block = new byte[512];
            double user = ch == "coolant" && !celsius ? v * 9 / 5 + 32 : v;
            Assert.True(Demo.ChannelEncoder.Set(def, block, ch, user));
            double tol = def.Channels[ch].Scale / 2 + 1e-9;
            Assert.InRange(new Ini.ChannelFrame(def, block).Get(ch), user - tol, user + tol);
        }
    }

    [Fact]
    public void Scenario_is_always_physically_plausible_and_actually_varies()
    {
        var def = Demo.DemoDefinition.Load(true); var scn = new Demo.DemoScenario();
        var rpm = new List<double>();
        for (double t = 0; t < 600; t += 0.05)
        {
            var block = new byte[512]; var s = scn.At(t);
            foreach (var (n, v) in new[] { ("rpm", s.Rpm), ("map", s.MapKpa), ("coolant", s.CltC), ("batteryVoltage", s.BattV), ("afr1", s.Afr) })
                Demo.ChannelEncoder.Set(def, block, n, v);
            Assert.Empty(Ini.FrameValidator.Check(new Ini.ChannelFrame(def, block), def));
            rpm.Add(s.Rpm);
        }
        Assert.InRange(rpm.Min(), 800, 1000); Assert.InRange(rpm.Max(), 6000, 7000);
        Assert.Equal(scn.At(5.5).Rpm, scn.At(65.5).Rpm, 6);               // deterministic loop
    }

    [Fact]
    public async Task Demo_runs_end_to_end_with_no_files_no_hardware_and_is_labelled()
    {
        var f = new FakeFactory((_, _) => throw new InvalidOperationException("demo must not touch a real transport"));
        var states = new List<(LinkState, string?)>();
        var c = new EcuController(f); c.StateChanged += (s, m) => states.Add((s, m));
        using var cts = new CancellationTokenSource(); var rpms = new List<double>(); var demoFlags = new List<bool>();
        var o = new ControllerOptions(Path.Combine(_dir, "no-ini-imported.ini"), null, true, "demo", Path.Combine(_dir, "logs"))
        { DemoRequestDelay = TimeSpan.Zero };

        var sum = await c.RunAsync(o, s =>
        {
            rpms.Add(s.Frame.Get("rpm")); demoFlags.Add(s.IsDemo); Assert.Empty(s.Issues);
            if (rpms.Count == 40) cts.Cancel();
        }, cts.Token);

        Assert.Equal(LinkState.Stopped, sum.FinalState);
        Assert.True(sum.IsDemo); Assert.Equal(0, f.Created);
        Assert.All(demoFlags, x => Assert.True(x));
        Assert.Contains(states, s => s.Item1 == LinkState.Streaming && s.Item2!.Contains("DEMO"));
        Assert.StartsWith("demo-", Path.GetFileName(sum.LogPath!));        // never mistaken for a real drive log
        Assert.Equal(40, sum.Rows);
        Assert.Equal(40, Logging.LogSummary.FromCsv(sum.LogPath!).Rows);
        Assert.All(rpms, r => Assert.InRange(r, 850, 950));                // first ~half second of the scenario is idle
    }

    [Fact]
    public async Task Demo_also_works_in_fahrenheit_with_the_built_in_definition()
    {
        using var cts = new CancellationTokenSource(); double? clt = null;
        var o = new ControllerOptions(Path.Combine(_dir, "none.ini"), null, false, "demo", _dir) { DemoRequestDelay = TimeSpan.Zero };
        await new EcuController(new FakeFactory((_, _) => throw new InvalidOperationException())).RunAsync(o, s => { clt = s.Frame.Get("coolant"); cts.Cancel(); }, cts.Token);
        Assert.InRange(clt!.Value, 100, 200);   // ~104 F at start (40 C)
    }

    [Fact]
    public async Task Real_ini_in_demo_mode_decodes_cleanly()
    {
        var ini = Environment.GetEnvironmentVariable("WMT_INI");
        if (ini == null || !File.Exists(ini)) return;
        using var cts = new CancellationTokenSource(); int n = 0; var bad = new List<string>();
        var o = new ControllerOptions(ini, null, true, "demo", _dir) { DemoRequestDelay = TimeSpan.Zero };
        var sum = await new EcuController(new FakeFactory((_, _) => throw new InvalidOperationException())).RunAsync(o, s =>
        { bad.AddRange(s.Issues.Select(i => i.Channel + ": " + i.Message)); if (++n == 30) cts.Cancel(); }, cts.Token);
        Assert.Empty(bad);
        var rep = Logging.LogSummary.FromCsv(sum.LogPath!);
        var rpm = rep.Columns.Single(c => c.Name == "RPM");
        Assert.True(rpm.Max > rpm.Min || rpm.Blank == 0);
    }
}
