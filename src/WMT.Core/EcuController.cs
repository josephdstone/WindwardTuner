using WMT.Core.Tuning;
using System.Net.Sockets;
using WMT.Core.Ini;
using WMT.Core.Logging;
using WMT.Core.Protocol;
using WMT.Core.Tune;

namespace WMT.Core;

public enum LinkState { Idle, LoadingConfig, Connecting, Streaming, Reconnecting, Stopped, Failed }

public sealed record ControllerOptions(string IniPath, string? MsqPath, bool Celsius, string Target, string LogDirectory)
{
    public OxygenMode Oxygen { get; init; } = OxygenMode.WidebandAfr;
    public bool AutoReconnect { get; init; } = true;
    public int MaxReconnectAttempts { get; init; } = 5;
    public TimeSpan ReconnectDelay { get; init; } = TimeSpan.FromSeconds(2);
    public TimeSpan ReadTimeout { get; init; } = TimeSpan.FromMilliseconds(800);
    /// <summary>Datalog channels to record; null = <see cref="LogProfiles.Essential"/>, empty = every channel the firmware lists.</summary>
    public IReadOnlyCollection<string>? LogChannels { get; init; }
    /// <summary>Simulated link latency per request in demo mode.</summary>
    /// <summary>Csv, or Msl for TunerStudio/MegaLogViewer-style tab-separated logs.</summary>
    public LogFormat LogFormat { get; init; } = LogFormat.Csv;
    public TimeSpan DemoRequestDelay { get; init; } = TimeSpan.FromMilliseconds(12);
}

public sealed record RunSummary(LinkState FinalState, string? LogPath, int Rows, int Reconnects, string? Error, string? Firmware, bool IsDemo = false);

/// <summary>
/// Owns one monitoring/logging run: load config → connect → verify → stream → (reconnect on link loss) → stop.
/// Never throws for operational failures; it reports them through <see cref="StateChanged"/> and <see cref="RunSummary"/>.
/// Local files and the ECU link only; there is no account, server, or network service of any kind.
/// </summary>
public sealed class EcuController(ITransportFactory factory)
{
    public event Action<LinkState, string?>? StateChanged;
    void Set(LinkState s, string? msg = null) => StateChanged?.Invoke(s, msg);

    public async Task<RunSummary> RunAsync(ControllerOptions o, Action<LiveSample> onSample, CancellationToken ct)
    {
        EcuDefinition def; MsqInfo? msq = null; TransportTarget target; CsvLogger? log = null; bool demo;
        string? fw = null; int reconnects = 0;
        try
        {
            Set(LinkState.LoadingConfig);
            target = TransportTarget.Parse(o.Target);
            demo = target.Kind == TransportKind.Demo;
            if (demo)
            {   // demo uses the user's INI if present (so the dashboard matches their setup), else the built-in minimal definition
                def = File.Exists(o.IniPath) ? EcuDefinition.Load(o.IniPath, o.Celsius, o.Oxygen) : Demo.DemoDefinition.Load(o.Celsius);
            }
            else
            {
                if (!File.Exists(o.IniPath)) throw new FatalLinkException("No INI imported yet.");
                def = EcuDefinition.Load(o.IniPath, o.Celsius, o.Oxygen);
                if (o.MsqPath != null && File.Exists(o.MsqPath))
                {
                    msq = MsqInfo.Load(o.MsqPath);
                    if (msq.Signature != def.Signature)
                        throw new FatalLinkException($"The tune file is for a different ECU/firmware ('{msq.Signature}') than the INI ('{def.Signature}'). Import matching files.");
                }
            }
            Directory.CreateDirectory(o.LogDirectory);
            var only = o.LogChannels is { Count: 0 } ? null : o.LogChannels ?? LogProfiles.Essential;
            log = new CsvLogger(Path.Combine(o.LogDirectory, $"{(demo ? "demo" : "wmt")}-{DateTime.Now:yyyyMMdd-HHmmss}.{(o.LogFormat == LogFormat.Msl ? "msl" : "csv")}"), def,
                demo ? new Dictionary<string, double> { ["egonum"] = 1 } : msq?.Numeric, only, format: o.LogFormat);
        }
        catch (Exception e) when (e is FatalLinkException or ArgumentException or FormatException or IOException or System.Xml.XmlException)
        {
            Set(LinkState.Failed, e.Message);
            return new RunSummary(LinkState.Failed, null, 0, 0, e.Message, null);
        }

        var consts = demo ? new Dictionary<string, double> { ["egonum"] = 1 } : msq?.Numeric ?? new Dictionary<string, double>();
        int failures = 0;
        try
        {
            while (true)
            {
                if (reconnects == 0 && failures == 0) Set(LinkState.Connecting);   // later attempts already announced Reconnecting
                try
                {
                    await using var transport = demo ? new Demo.DemoEcuTransport(def, o.DemoRequestDelay) : factory.Create(target);
                    var session = new Ms3Session(transport, def) { ReadTimeout = o.ReadTimeout };
                    var id = await session.ConnectAsync(ct);
                    fw = id.Firmware;
                    Set(LinkState.Streaming, demo ? "DEMO MODE - simulated data, no ECU connected" : $"MS3 {id.Firmware}");
                    await LiveRunner.RunAsync(session, def, log, consts, s => { failures = 0; onSample(s); }, ct, demo);
                    Set(LinkState.Stopped);
                    return Done(LinkState.Stopped, null);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    Set(LinkState.Stopped);
                    return Done(LinkState.Stopped, null);
                }
                catch (Exception e) when (e is UnsupportedEcuException or FatalLinkException)
                {
                    Set(LinkState.Failed, e.Message);
                    return Done(LinkState.Failed, e.Message);
                }
                catch (Exception e) when (e is TimeoutException or EcuProtocolException or IOException or SocketException or InvalidOperationException)
                {
                    if (!o.AutoReconnect || ++failures > o.MaxReconnectAttempts)
                    {
                        var m = $"Link lost: {e.Message}";
                        Set(LinkState.Failed, m);
                        return Done(LinkState.Failed, m);
                    }
                    reconnects++;
                    Set(LinkState.Reconnecting, $"{e.Message} (attempt {failures}/{o.MaxReconnectAttempts})");
                    try { await Task.Delay(o.ReconnectDelay, ct); }
                    catch (OperationCanceledException) { Set(LinkState.Stopped); return Done(LinkState.Stopped, null); }
                }
                catch (Exception e)
                {
                    Set(LinkState.Failed, e.Message);
                    return Done(LinkState.Failed, e.Message);
                }
            }
        }
        finally { log.Dispose(); }

        RunSummary Done(LinkState s, string? err) => new(s, log!.Path, log.Rows, reconnects, err, fw, demo);
    }

    /// <summary>
    /// One-shot tune download: load INI → connect → verify identity → read every page (checksummed) → save .msq → disconnect.
    /// Not available in demo mode (there is no real memory to read). Never throws for operational failures.
    /// </summary>
    public async Task<TuneReadOutcome> ReadTuneAsync(ControllerOptions o, string savePath, IProgress<TuneReadProgress>? progress, CancellationToken ct)
    {
        try
        {
            Set(LinkState.LoadingConfig);
            var target = TransportTarget.Parse(o.Target);
            if (target.Kind == TransportKind.Demo) throw new FatalLinkException("Reading a tune needs a real ECU; demo mode has none.");
            if (!File.Exists(o.IniPath)) throw new FatalLinkException("Import this vehicle's INI first; it describes how to read the tune.");
            var def = EcuDefinition.Load(o.IniPath, o.Celsius, o.Oxygen);
            Set(LinkState.Connecting);
            await using var transport = factory.Create(target);
            var session = new Ms3Session(transport, def) { ReadTimeout = o.ReadTimeout };
            await session.ConnectAsync(ct);
            Set(LinkState.Streaming, "Reading tune from ECU...");
            var r = await TuneReader.ReadAsync(session, o.IniPath, o.Oxygen, progress, ct: ct);
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(savePath))!);
            TuneReader.SaveMsq(r, savePath);
            Set(LinkState.Stopped, "Tune read complete.");
            return new(true, savePath, null, r);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { Set(LinkState.Stopped); return new(false, null, "Cancelled.", null); }
        catch (Exception e) when (e is FatalLinkException or UnsupportedEcuException or EcuProtocolException or TimeoutException or IOException or SocketException or InvalidDataException or FormatException or System.Xml.XmlException)
        { Set(LinkState.Failed, e.Message); return new(false, null, e.Message, null); }
    }
}

public sealed record TuneReadOutcome(bool Ok, string? Path, string? Error, TuneReadResult? Result);
