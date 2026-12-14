namespace WMT.Core.Logging;

/// <summary>
/// Which firmware datalog channels to record. The full MS3 datalog spans most of the 512-byte realtime block;
/// over a slow link (BLE) that would cut the sample rate hard, so the default is a tuning-focused subset.
/// Names not present in the loaded INI are simply skipped.
/// </summary>
public static class LogProfiles
{
    public static readonly string[] Essential =
    [
        "time", "seconds", "rpm", "fuelload", "map", "barometer", "boostpsig", "throttle", "tps", "afr1", "afrtgt1", "egocor1", "lambda1",
        "coolant", "mat", "batteryVoltage", "advance", "pulseWidth1", "pulseWidth2", "dwell", "veCurr1", "engine",
        "gammaEnrich", "accelEnrich", "warmupEnrich", "dutyCycle1", "knk_rtd", "idleDC", "vss1", "gear"
    ];
}
