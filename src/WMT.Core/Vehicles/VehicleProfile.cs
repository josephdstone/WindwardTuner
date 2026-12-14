using System.Text.Json.Serialization;
using WMT.Core.Ini;

namespace WMT.Core.Vehicles;

/// <summary>Everything that differs per car, like a TunerStudio project: its own INI, tune, logs, adapter, units and gauge limits.</summary>
public sealed record VehicleProfile
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public string Name { get; init; } = "My car";
    public string Notes { get; init; } = "";
    /// <summary>Adapter: BLE name, IP address, com:COM3, serial:/dev/..., or empty (then only demo mode works).</summary>
    public string Target { get; init; } = "";
    public bool Celsius { get; init; } = true;
    public OxygenMode Oxygen { get; init; } = OxygenMode.WidebandAfr;
    public double RpmMax { get; init; } = 8000;
    public double Redline { get; init; } = 7200;
    public double MapMaxKpa { get; init; } = 250;
    /// <summary>Firmware this car runs, for the user's reference and to catch a wrong INI (filled in when an INI is imported).</summary>
    public string Signature { get; init; } = "";
    /// <summary>What the user told us about the car (from the New Project form).</summary>
    public CarSpec Car { get; init; } = new();

    /// <summary>Problems that would make the gauges misleading. Empty = valid.</summary>
    public IReadOnlyList<string> Validate()
    {
        var e = new List<string>();
        if (string.IsNullOrWhiteSpace(Name)) e.Add("Give the vehicle a name.");
        if (RpmMax < 3000 || RpmMax > 20000) e.Add("Gauge maximum RPM should be between 3000 and 20000.");
        if (Redline < 1000 || Redline >= RpmMax) e.Add("Redline must be above 1000 and below the gauge maximum.");
        e.AddRange(Car.Validate());
        if (MapMaxKpa < 100 || MapMaxKpa > 600) e.Add("MAP gauge maximum should be between 100 and 600 kPa.");
        return e;
    }

    [JsonIgnore] public Ui.DashboardOptions Dashboard => new() { RpmMax = RpmMax, Redline = Redline, MapMaxKpa = MapMaxKpa, Celsius = Celsius };
}
