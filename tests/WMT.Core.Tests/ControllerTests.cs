using WMT.Core.Logging;
using WMT.Core.Protocol;
using Xunit;
using Xunit.Abstractions;

namespace WMT.Core.Tests;

/// <summary>Full-stack runs: real files on disk, real controller/session/decoder/logger, mocked radio or serial link.</summary>
public sealed class ControllerTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "wmt-it-" + Guid.NewGuid().ToString("N"));
    readonly ITestOutputHelper _out;
    public ControllerTests(ITestOutputHelper o) { _out = o; Directory.CreateDirectory(_dir); }
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    string Ini => Path.Combine(_dir, "ms3.ini");
    string Msq => Path.Combine(_dir, "tune.msq");
    string Logs => Path.Combine(_dir, "logs");

    ControllerOptions Opt(string target = "MS3-Link", bool withMsq = true) =>
        new(Ini, withMsq ? Msq : null, true, target, Logs)
        { ReconnectDelay = TimeSpan.FromMilliseconds(10), ReadTimeout = TimeSpan.FromMilliseconds(150), MaxReconnectAttempts = 2, LogChannels = [] };

    void WriteFiles(string msqSignature = "MS3 Format 0592.13P")
    {
        File.WriteAllText(Ini, EngineTests.MiniIni, System.Text.Encoding.Latin1);
        File.WriteAllText(Msq, $"""
            <?xml version="1.0" encoding="ISO-8859-1"?>
            <msq xmlns="http://www.msefi.com/:msq"><versionInfo fileFormat="5.0" firmwareInfo="MS3+1.6.1+release" nPages="21" signature="{msqSignature}"/>
            <page><constant name="egonum">1.0</constant></page></msq>
            """);
    }

    static (EcuController c, List<(LinkState, string?)> states) Make(ITransportFactory f)
    {
        var c = new EcuController(f); var st = new List<(LinkState, string?)>();
        c.StateChanged += (s, m) => st.Add((s, m));
        return (c, st);
    }

    [Fact]
    public async Task Happy_path_over_mocked_BLE_streams_logs_and_stops_cleanly()
    {
        WriteFiles();
        var sim = EcuSimulator.Running();
        var f = new FakeFactory((_, t) => new BleUartTransport(new FakeBleDevice(sim), t.Name));
        var (c, states) = Make(f);
        using var cts = new CancellationTokenSource();
        var seen = new List<LiveSample>();

        var sum = await c.RunAsync(Opt(), s => { seen.Add(s); if (seen.Count == 20) cts.Cancel(); }, cts.Token);

        Assert.Equal(LinkState.Stopped, sum.FinalState);
        Assert.Equal("1.6.1", sum.Firmware);
        Assert.Equal(20, sum.Rows);
        Assert.Equal(0, sum.Reconnects);
        Assert.Equal(TransportKind.Ble, f.Targets[0].Kind);
        Assert.Equal([LinkState.LoadingConfig, LinkState.Connecting, LinkState.Streaming, LinkState.Stopped], states.Select(s => s.Item1));
        Assert.All(seen, s => { Assert.Equal(2850, s.Frame.Get("rpm")); Assert.Empty(s.Issues); });

        var report = LogSummary.FromCsv(sum.LogPath!);
        Assert.Equal(20, report.Rows);
        var rpm = report.Columns.Single(x => x.Name == "RPM");
        Assert.Equal(2850, rpm.Min); Assert.Equal(2850, rpm.Max); Assert.Equal(0, rpm.Blank);
        Assert.Equal(14.7, report.Columns.Single(x => x.Name == "AFR").Mean, 2);
        _out.WriteLine($"{report.Rows} rows, {report.SamplesPerSecond:0.0} samples/s through a mocked 20-byte BLE link");
    }

    [Fact]
    public async Task Link_drop_reconnects_and_keeps_logging_to_the_same_file()
    {
        WriteFiles();
        var states = new List<LinkState>();
        var f = new FakeFactory((n, _) => n == 1 ? new FakeEcu { DieAfterRealtime = 6 } : new FakeEcu());   // 3 polls, then the cable falls out
        var c = new EcuController(f); c.StateChanged += (s, _) => states.Add(s);
        using var cts = new CancellationTokenSource(); int n = 0;

        var sum = await c.RunAsync(Opt("192.168.4.1"), _ => { if (++n == 12) cts.Cancel(); }, cts.Token);

        Assert.Equal(LinkState.Stopped, sum.FinalState);
        Assert.Equal(1, sum.Reconnects);
        Assert.Equal(2, f.Created);
        Assert.Equal(12, sum.Rows);
        Assert.Contains(LinkState.Reconnecting, states);
        Assert.Equal(LinkState.Streaming, states[states.IndexOf(LinkState.Reconnecting) + 1]);
        Assert.Single(Directory.GetFiles(Logs));
    }

    [Fact]
    public async Task Gives_up_after_the_configured_number_of_attempts()
    {
        WriteFiles();
        var f = new FakeFactory((_, _) => new FakeEcu { Silent = true });
        var (c, states) = Make(f);
        var sum = await c.RunAsync(Opt("192.168.4.1"), _ => { }, CancellationToken.None);
        Assert.Equal(LinkState.Failed, sum.FinalState);
        Assert.Equal(3, f.Created);                                   // 1 try + 2 reconnects
        Assert.Contains("Link lost", sum.Error);
    }

    [Fact]
    public async Task Transient_open_failures_recover()
    {
        WriteFiles();
        using var cts = new CancellationTokenSource();
        var f = new FakeFactory((n, _) => new FakeEcu { OpenError = n < 3 ? new IOException("radio busy") : null });
        var (c, _) = Make(f);
        var sum = await c.RunAsync(Opt("192.168.4.1"), _ => cts.Cancel(), cts.Token);
        Assert.Equal(LinkState.Stopped, sum.FinalState);
        Assert.Equal(2, sum.Reconnects);
    }

    [Fact]
    public async Task Wrong_firmware_or_signature_is_fatal_and_never_retried()
    {
        WriteFiles();
        var f = new FakeFactory((_, _) => new FakeEcu { Version = "MS3 1.5.2 release" });
        var (c, _) = Make(f);
        var sum = await c.RunAsync(Opt("192.168.4.1"), _ => Assert.Fail("no data should be shown"), CancellationToken.None);
        Assert.Equal(LinkState.Failed, sum.FinalState);
        Assert.Equal(1, f.Created);
        Assert.Contains("1.5.2", sum.Error);
    }

    [Fact]
    public async Task Adapter_with_no_serial_service_fails_fast_with_a_useful_message()
    {
        WriteFiles();
        var f = new FakeFactory((_, t) => new BleUartTransport(new FakeBleDevice(EcuSimulator.Running(), BleLayout.NoSerialService), t.Name));
        var sum = await new EcuController(f).RunAsync(Opt(), _ => { }, CancellationToken.None);
        Assert.Equal(LinkState.Failed, sum.FinalState);
        Assert.Equal(1, f.Created);
        Assert.Contains("serial", sum.Error);
    }

    [Fact]
    public async Task Tune_for_a_different_ecu_is_rejected_before_any_connection()
    {
        WriteFiles(msqSignature: "MS3 Format 0999.99X");
        var f = new FakeFactory((_, _) => new FakeEcu());
        var sum = await new EcuController(f).RunAsync(Opt(), _ => { }, CancellationToken.None);
        Assert.Equal(LinkState.Failed, sum.FinalState);
        Assert.Equal(0, f.Created);
        Assert.Contains("different", sum.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("missing-ini")]
    [InlineData("empty-target")]
    public async Task Bad_setup_reports_instead_of_throwing(string what)
    {
        if (what != "missing-ini") WriteFiles();
        var f = new FakeFactory((_, _) => new FakeEcu());
        var o = what == "empty-target" ? Opt("  ") : Opt();
        var sum = await new EcuController(f).RunAsync(o, _ => { }, CancellationToken.None);
        Assert.Equal(LinkState.Failed, sum.FinalState);
        Assert.NotNull(sum.Error);
        Assert.Equal(0, f.Created);
    }

    [Fact]
    public async Task Bad_values_reach_the_ui_as_validation_issues_and_are_still_logged()
    {
        WriteFiles();
        var ecu = new FakeEcu(); ecu.SetS16(26, 3);   // 0.3 V battery
        using var cts = new CancellationTokenSource(); LiveSample? last = null;
        var sum = await new EcuController(new FakeFactory((_, _) => ecu)).RunAsync(Opt("10.0.0.5"), s => { last = s; cts.Cancel(); }, cts.Token);
        Assert.Contains(last!.Issues, i => i.Channel == "batteryVoltage");
        Assert.Equal(1, sum.Rows);
    }

    [Fact]
    public async Task Essential_profile_keeps_the_log_small_and_full_profile_keeps_everything()
    {
        WriteFiles();
        async Task<int> Columns(IReadOnlyCollection<string>? ch)
        {
            using var cts = new CancellationTokenSource();
            var o = Opt("10.0.0.5") with { LogChannels = ch };
            var sum = await new EcuController(new FakeFactory((_, _) => new FakeEcu())).RunAsync(o, _ => cts.Cancel(), cts.Token);
            return File.ReadAllLines(sum.LogPath!)[0].Split(',').Length;
        }
        Assert.Equal(8, await Columns([]));                       // everything in the mini INI's datalog (AFR2 hidden by egonum)
        Assert.Equal(4, await Columns(["rpm", "map", "coolant"]));  // the three requested + Time
    }

    [Fact]
    public void Log_summary_reports_rate_and_blank_channels()
    {
        var p = Path.Combine(_dir, "x.csv");
        File.WriteAllLines(p, ["Time,RPM,AFR", "s,RPM,AFR", "0.000,1000,14.7", "0.100,2000,", "0.200,3000,"]);
        var s = LogSummary.FromCsv(p);
        Assert.Equal(3, s.Rows); Assert.Equal(15, s.SamplesPerSecond, 3);
        Assert.Equal(2, s.Columns.Single(c => c.Name == "AFR").Blank);
        Assert.Equal(2000, s.Columns.Single(c => c.Name == "RPM").Mean);
    }
}

public sealed class RealFilesIntegration(ITestOutputHelper output)
{
    // Gated on YOUR files: WMT_INI=/path/mainController.ini WMT_MSQ=/path/CurrentTune.msq dotnet test
    [Fact]
    public async Task Real_ini_and_tune_run_end_to_end_with_the_default_log_profile()
    {
        var ini = Environment.GetEnvironmentVariable("WMT_INI"); var msq = Environment.GetEnvironmentVariable("WMT_MSQ");
        if (ini == null || msq == null || !File.Exists(ini) || !File.Exists(msq)) return;
        var dir = Path.Combine(Path.GetTempPath(), "wmt-real-" + Guid.NewGuid().ToString("N"));
        try
        {
            var ecu = new FakeEcu(); int n = 0; using var cts = new CancellationTokenSource();
            var o = new ControllerOptions(ini, msq, true, "192.168.4.1", dir) { ReadTimeout = TimeSpan.FromSeconds(1) };
            var sum = await new EcuController(new FakeFactory((_, _) => ecu)).RunAsync(o, _ => { if (++n == 25) cts.Cancel(); }, cts.Token);

            Assert.Equal(LinkState.Stopped, sum.FinalState);
            Assert.Equal(25, sum.Rows);
            var rep = LogSummary.FromCsv(sum.LogPath!);
            output.WriteLine($"columns: {string.Join(" | ", rep.Columns.Select(c => c.Name))}");
            output.WriteLine($"realtime bytes per sample: {ecu.Sim.BytesServed / 25.0:0.0} (full block = 512), requests per sample: {ecu.Sim.RealtimeServed / 25.0:0.0}");
            foreach (var need in new[] { "Time", "RPM", "MAP", "AFR", "CLT", "TPS" })
                Assert.Contains(rep.Columns, c => c.Name.StartsWith(need, StringComparison.OrdinalIgnoreCase));
            Assert.Equal(2850, rep.Columns.Single(c => c.Name == "RPM").Mean);
            Assert.True(ecu.Sim.BytesServed / 25.0 < 512, "Essential profile should not need the whole block");

            // Same run over the BLE-style merge gap: fewer round trips (each costs a connection interval), a few more bytes.
            var def = Ini.EcuDefinition.Load(ini, true, Ini.OxygenMode.WidebandAfr);
            var wanted = LiveRunner.DashboardChannels.Concat(rep.Columns.Select(c => c.Name)).ToList();
            var names = def.Datalog.Where(d => d.Channel != "time" && rep.Columns.Any(c => c.Name == d.Label)).Select(d => d.Channel).Concat(LiveRunner.DashboardChannels).ToList();
            var wired = Ms3Session.NeededRanges(def, names, 24); var ble = Ms3Session.NeededRanges(def, names, 128);
            output.WriteLine($"wired: {wired.Count} requests / {wired.Sum(r => r.Length)} B; BLE: {ble.Count} requests / {ble.Sum(r => r.Length)} B");
            Assert.True(ble.Count <= wired.Count);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }
}
