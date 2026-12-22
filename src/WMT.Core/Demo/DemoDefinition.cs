namespace WMT.Core.Demo;

/// <summary>
/// A tiny, self-authored channel definition so demo mode works before any INI is imported. Channel names, offsets and
/// scales mirror the MS3 1.6.1 realtime layout; the real firmware INI is never bundled with the app.
/// </summary>
public static class DemoDefinition
{
    public const string IniText = """
        [MegaTune]
           versionInfo    = "r\$tsCanId\x0e\x00\x00\x00\x3c"
           queryCommand   = "r\$tsCanId\x0f\x00\x00\x00\x14"
           signature      = "MS3 Format 0592.13P"
        [Constants]
           endianness     = big
        [OutputChannels]
           ochBlockSize   = 512
           ochGetCommand  = "r\$tsCanId\x07%2o%2c"
           seconds        = scalar, U16,    0, "s",   1.000, 0.0
           pulseWidth1    = scalar, U16,    2, "ms",  0.001, 0.0
           rpm            = scalar, U16,    6, "RPM", 1.000, 0.0
           advance        = scalar, S16,    8, "deg", 0.100, 0.0
           engine         = scalar, U08,   11, "bit", 1.000, 0.0
           afrtgt1        = scalar, U08,   12, "AFR", 0.1, 0.0
           barometer      = scalar, S16,   16, "kPa", 0.100, 0.0
           map            = scalar, S16,   18, "kPa", 0.100, 0.0
        #if CELSIUS
           mat            = scalar, S16,   20, "°C",  0.05555, -320.0
           coolant        = scalar, S16,   22, "°C",  0.05555, -320.0
        #else
           mat            = scalar, S16,   20, "°F",  0.100, 0.0
           coolant        = scalar, S16,   22, "°F",  0.100, 0.0
        #endif
           tps            = scalar, S16,   24, "%",   0.100, 0.0
           throttle       = { tps }, "%"
           batteryVoltage = scalar, S16,   26, "v",   0.100, 0.0
           fuelload       = scalar, S16,   28, "%",   0.100, 0.0
           oilPressure    = scalar, S16,   30, "kPa", 0.100, 0.0
           fuelPressure   = scalar, S16,   32, "kPa", 0.100, 0.0
           knk_rtd        = scalar, S16,   34, "deg", 0.100, 0.0
           dutyCycle1     = scalar, U16,   36, "%",   0.100, 0.0
           gear           = scalar, U08,   38, "",    1.000, 0.0
           warmupEnrich   = scalar, U16,   42, "%",   1.000, 0.0
           accelEnrich    = scalar, S16,   44, "ms",  0.010, 0.0
           gammaEnrich    = scalar, S16,   46, "%",   1.000, 0.0
           dwell          = scalar, U16,   62, "ms",  0.1000, 0.0
           afr1           = scalar, U08,  252, "AFR", 0.1, 0.0
           egocor1        = scalar, S16,  300, "%",   0.1000, 0.0
           boostpsig      = { (map - barometer) * 0.14504}
        [Datalog]
           entry = time,            "Time",        float,  "%.3f"
           entry = seconds,         "SecL",        int,    "%d"
           entry = rpm,             "RPM",         int,    "%d"
           entry = map,             "MAP",         float,  "%.1f"
           entry = boostpsig,       "Boost psi",   float,  "%.1f"
           entry = throttle,        "TPS",         float,  "%.1f"
           entry = afr1,            "AFR",         float,  "%.2f"
           entry = afrtgt1,         "AFR Target",  float,  "%.1f"
           entry = mat,             "MAT",         float,  "%.1f"
           entry = coolant,         "CLT",         float,  "%.1f"
           entry = batteryVoltage,  "Batt V",      float,  "%.1f"
           entry = egocor1,         "EGO cor1",    float,  "%.1f"
           entry = pulseWidth1,     "PW",          float,  "%.3f"
           entry = advance,         "Spark Advance", float, "%.1f"
           entry = dwell,           "Dwell",       float,  "%.1f"
           entry = fuelload,        "Fuel Load",   float,  "%.1f"
           entry = oilPressure,     "Oil Press",   float,  "%.1f"
           entry = fuelPressure,    "Fuel Press",  float,  "%.1f"
           entry = knk_rtd,         "Knock Retard", float, "%.1f"
           entry = dutyCycle1,      "Duty Cycle",  float,  "%.1f"
           entry = gear,            "Gear",        int,    "%d"
           entry = warmupEnrich,    "Warmup Enrich", float, "%.0f"
           entry = accelEnrich,     "Accel Enrich", float, "%.2f"
           entry = gammaEnrich,     "Gamma Enrich", float, "%.0f"
        """;

    public static Ini.EcuDefinition Load(bool celsius) =>
        Ini.EcuDefinition.Parse(IniText.Split('\n'), celsius, Ini.OxygenMode.WidebandAfr);
}
