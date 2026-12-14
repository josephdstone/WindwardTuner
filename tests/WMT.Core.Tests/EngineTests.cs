using WMT.Core.Ini;
using WMT.Core.Logging;
using WMT.Core.Protocol;
using Xunit;

namespace WMT.Core.Tests;

public class EngineTests
{
    // Lines copied verbatim from the real MS3 1.6.1 mainController.ini (offsets/scales unchanged).
    internal const string MiniIni = """
        #set CAN_COMMANDS
        [MegaTune]
        #if CAN_COMMANDS
           versionInfo    = "r\$tsCanId\x0e\x00\x00\x00\x3c"  ; Title bar
           queryCommand   = "r\$tsCanId\x0f\x00\x00\x00\x14"  ; Verify against signature.
        #else
           queryCommand   = "Q"
        #endif
           signature      = "MS3 Format 0592.13P"
        [Constants]
           endianness          = big
        [OutputChannels]
           ochBlockSize     = 512
           ochGetCommand    = "r\$tsCanId\x07%2o%2c" ; leave this alone
           seconds          = scalar, U16,    0, "s",   1.000, 0.0
           secl = { seconds % 256 }, "s"
           rpm              = scalar, U16,    6, "RPM", 1.000, 0.0
           engine           = scalar, U08,   11, "bit", 1.000, 0.0
           ready            = bits,   U08,   11, [0:0]
           crank            = bits,   U08,   11, [1:1]
           barometer        = scalar, S16,   16, "kPa", 0.100, 0.0
           map              = scalar, S16,   18, "kPa", 0.100, 0.0
        #if CELSIUS
           coolant          = scalar, S16,   22, "°C",  0.05555, -320.0
        #else
           coolant          = scalar, S16,   22, "°F",  0.100, 0.0
        #endif
           batteryVoltage   = scalar, S16,   26, "v",   0.100, 0.0
           afr1             = scalar, U08,  252, "AFR", 0.1, 0.0
           boostpsig = { (map - barometer) * 0.14504}
           weird = { getChannelValueByOffset(1) }
        [Datalog]
           entry = time,            "Time",        float,  "%.3f"
           entry = seconds,         "SecL",        int,    "%d"
           entry = rpm,             "RPM",         int,    "%d"
           entry = map,             "MAP",         float,  "%.1f"
           entry = afr1,            "AFR",         float,  "%.2f", {egonum > 0}
           entry = afr2,            "AFR2",        float,  "%.2f", {egonum > 1}
           entry = batteryVoltage,  "Batt V",      float,  "%.1f"
           entry = coolant,         "CLT",         float,  "%.1f"
           entry = boostpsig,       "Boost psi",   float,  "%.1f"
        """;

    static EcuDefinition Def(bool celsius = true) =>
        EcuDefinition.Parse(MiniIni.Split('\n'), celsius, OxygenMode.WidebandAfr);

    static FakeEcu RunningEcu()
    {
        var e = new FakeEcu();
        e.SetU16(6, 2850);        // rpm
        e.SetS16(16, 1013);       // baro 101.3
        e.SetS16(18, 1500);       // map 150.0 kPa
        e.SetS16(22, 2120);       // coolant raw: 212.0F  == 100C
        e.SetS16(26, 138);        // 13.8 V
        e.Block[252] = 147;       // 14.7 AFR
        e.Block[11] = 0b01;
        return e;
    }

    [Fact]
    public void Preprocessor_picks_branches_and_honours_set_unset()
    {
        var o = IniPreprocessor.Process(["#set A", "#if A", "a1", "#elif B", "b", "#else", "c", "#endif",
                                         "#unset A", "#if A", "x", "#else", "y", "#endif",
                                         "#if B", "#if A", "n1", "#else", "n2", "#endif", "#endif"], ["B"]);
        Assert.Equal(["a1", "y", "n2"], o);
    }

    [Fact]
    public void Expressions_evaluate_with_precedence_and_ternary()
    {
        double Ev(string s, Func<string, double>? r = null) => Expression.Parse(s).Evaluate(r ?? (n => throw new UnresolvedSymbolException(n)));
        Assert.Equal(7, Ev("1 + 2 * 3"));
        Assert.Equal(1, Ev("(2 > 1) && !(3 < 2)"));
        Assert.Equal(300 % 256, Ev("x % 256", _ => 300));
        Assert.Equal(100, Ev("(a > 0) ? 100 : 5", _ => 1));
        Assert.Equal(5, Ev("1 || zzz ? 5 : 6")); // short-circuit: zzz never resolved
        Assert.Throws<NotSupportedException>(() => Ev("bitStringValue(a,a)", _ => 0));
    }

    [Fact]
    public void Command_template_matches_ms3_wire_format()
    {
        Assert.Equal([0x72, 0, 7, 0, 0, 0x01, 0xF4], CommandTemplate.Build(Def().RealtimeCommand, 0, 0, 500));
        Assert.Equal([0x72, 0, 0x0f, 0, 0, 0, 0x14], CommandTemplate.Build(Def().QueryCommand));
    }

    [Fact]
    public void Decodes_real_channel_offsets_scales_and_units()
    {
        var def = Def(celsius: true);
        var f = new ChannelFrame(def, RunningEcu().Block);
        Assert.Equal(2850, f.Get("rpm"));
        Assert.Equal(150.0, f.Get("map"), 3);
        Assert.Equal(13.8, f.Get("batteryVoltage"), 3);
        Assert.Equal(14.7, f.Get("afr1"), 3);
        Assert.Equal(100.0, f.Get("coolant"), 1);         // (2120 - 320) * 0.05555
        Assert.Equal(1, f.Get("ready"));
        Assert.Equal(0, f.Get("crank"));
        Assert.Equal((150.0 - 101.3) * 0.14504, f.Get("boostpsig"), 3);   // derived channel
        Assert.Equal(2850 % 256, 0 + (f.Get("rpm") % 256));
        Assert.Null(f.TryGet("weird"));                    // unsupported function => unavailable, not guessed
        Assert.Equal(212.0, new ChannelFrame(Def(false), RunningEcu().Block).Get("coolant"), 1);
    }

    [Fact]
    public async Task Connect_verifies_signature_and_firmware_then_streams_real_bytes()
    {
        var def = Def(); var ecu = RunningEcu();
        var s = new Ms3Session(ecu, def);
        var id = await s.ConnectAsync();
        Assert.Equal("1.6.1", id.Firmware);

        int len = Ms3Session.RequiredLength(def, ["rpm", "map", "afr1", "coolant", "batteryVoltage", "boostpsig"]);
        Assert.Equal(253, len);   // afr1 at 252 is the farthest byte
        var raw = await s.ReadRealtimeAsync(len);
        Assert.Equal(len, raw.Length);
        Assert.Equal(2850, new ChannelFrame(def, raw).Get("rpm"));
        Assert.Equal([0x72, 0, 7, 0, 0, 0, 253], ecu.Commands[^1]);
    }

    [Fact]
    public async Task Refuses_wrong_signature_and_unsupported_firmware()
    {
        var bad = RunningEcu(); bad.Signature = "MS3 Format 0999.99X";
        await Assert.ThrowsAsync<UnsupportedEcuException>(() => new Ms3Session(bad, Def()).ConnectAsync());

        var old = RunningEcu(); old.Version = "MS3 1.5.2 release";
        var ex = await Assert.ThrowsAsync<UnsupportedEcuException>(() => new Ms3Session(old, Def()).ConnectAsync());
        Assert.Contains("1.5.2", ex.Message);
    }

    [Fact]
    public async Task Recovers_from_a_dropped_reply_and_times_out_on_dead_link()
    {
        var ecu = RunningEcu();
        var s = new Ms3Session(ecu, Def()) { ReadTimeout = TimeSpan.FromMilliseconds(60) };
        await s.ConnectAsync();
        ecu.DropNextResponses = 1;
        Assert.Equal(20, (await s.ReadRealtimeAsync(20)).Length);   // retry succeeds

        ecu.Silent = true;
        await Assert.ThrowsAsync<TimeoutException>(() => s.ReadRealtimeAsync(20));
    }

    [Fact]
    public void Validator_flags_implausible_values()
    {
        var def = Def(); var ecu = RunningEcu();
        Assert.Empty(FrameValidator.Check(new ChannelFrame(def, ecu.Block), def));
        ecu.SetS16(26, 3);   // 0.3 V battery
        var issues = FrameValidator.Check(new ChannelFrame(def, ecu.Block), def);
        Assert.Contains(issues, i => i.Channel == "batteryVoltage");
    }

    [Fact]
    public void Logger_writes_firmware_channels_with_units_and_blanks_for_undecodable()
    {
        var def = Def(); var path = Path.Combine(Path.GetTempPath(), $"wmt-{Guid.NewGuid():N}.csv");
        try
        {
            using (var log = new CsvLogger(path, def, new Dictionary<string, double> { ["egonum"] = 1 }))
            {
                log.Write(new ChannelFrame(def, RunningEcu().Block));
                log.Write(new ChannelFrame(def, new byte[20]));   // truncated frame: afr1/coolant beyond it
            }
            var lines = File.ReadAllLines(path);
            Assert.Equal("Time,SecL,RPM,MAP,AFR,Batt V,CLT,Boost psi", lines[0]);   // AFR2 excluded: egonum=1
            Assert.Equal("s,s,RPM,kPa,AFR,v,°C,", lines[1].TrimEnd());              // boostpsig has no units in INI
            Assert.Matches(@"^\d+\.\d{3},0,2850,150\.0,14\.70,13\.8,100\.0,7\.1$", lines[2]);
            Assert.Matches(@",0\.0,,,,0\.0$", lines[3]);                                          // blanks, not zeros
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task LiveRunner_polls_logs_and_reports_until_cancelled()
    {
        var def = Def(); var ecu = RunningEcu(); var s = new Ms3Session(ecu, def);
        await s.ConnectAsync();
        var path = Path.Combine(Path.GetTempPath(), $"wmt-{Guid.NewGuid():N}.csv");
        using var cts = new CancellationTokenSource();
        int seen = 0; double? lastRpm = null;
        try
        {
            using (var log = new CsvLogger(path, def, new Dictionary<string, double> { ["egonum"] = 1 }))
            {
                await LiveRunner.RunAsync(s, def, log,
                    new Dictionary<string, double> { ["egonum"] = 1 }, smp =>
                    { seen = smp.FrameCount; lastRpm = smp.Frame.TryGet("rpm"); if (seen == 5) cts.Cancel(); }, cts.Token);
            }
            Assert.Equal(2850, lastRpm);
            Assert.Equal(5 + 2, File.ReadAllLines(path).Length);   // 2 header rows + 5 samples
        }
        finally { File.Delete(path); }
    }

    // Runs against YOUR files when WMT_INI / WMT_MSQ are set; otherwise it is a no-op.
    [Fact]
    public void Real_ms3_ini_and_tune_parse_consistently()
    {
        var ini = Environment.GetEnvironmentVariable("WMT_INI");
        if (ini == null || !File.Exists(ini)) return;
        var def = EcuDefinition.Load(ini, celsius: true, OxygenMode.WidebandAfr);
        Assert.Equal("MS3 Format 0592.13P", def.Signature);
        Assert.Equal(512, def.RealtimeBlockSize);
        Assert.Equal(6, def.Channels["rpm"].Offset);
        Assert.Equal(18, def.Channels["map"].Offset);
        Assert.Equal(22, def.Channels["coolant"].Offset);
        Assert.Equal(26, def.Channels["batteryVoltage"].Offset);
        Assert.Equal(252, def.Channels["afr1"].Offset);
        Assert.Contains("C", def.Channels["coolant"].Units);
        foreach (var c in def.Channels.Values.Where(c => c.Kind != ChannelKind.Expression))
            Assert.True(c.Offset + c.Size <= def.RealtimeBlockSize, $"{c.Name} overruns the realtime block");

        var msq = Environment.GetEnvironmentVariable("WMT_MSQ");
        if (msq != null && File.Exists(msq))
        {
            var t = Tune.MsqInfo.Load(msq);
            Assert.Equal(def.Signature, t.Signature);
            Assert.Contains("1.6.1", t.FirmwareInfo);
        }
    }
}
