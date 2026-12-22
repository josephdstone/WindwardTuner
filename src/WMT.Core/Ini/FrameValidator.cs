namespace WMT.Core.Ini;

public sealed record ValidationIssue(string Channel, string Message);

/// <summary>
/// Plausibility checks on decoded data. A value outside its physical range almost always means a wrong offset,
/// wrong INI/units, or a corrupted frame — so the app flags it instead of displaying it as truth.
/// </summary>
public static class FrameValidator
{
    public static IReadOnlyList<ValidationIssue> Check(ChannelFrame f, EcuDefinition def)
    {
        List<ValidationIssue>? issues = null;
        void Range(string ch, double lo, double hi)
        {
            if (!def.Channels.ContainsKey(ch)) return;
            var v = f.TryGet(ch);
            if (v is null) (issues ??= []).Add(new(ch, "not decodable from received data"));
            else if (v < lo || v > hi) (issues ??= []).Add(new(ch, $"{v:0.##} outside plausible {lo}..{hi}"));
        }

        Range("rpm", 0, 12000);
        Range("map", 5, 400);                 // kPa; a sealed-sensor reading near 0 means wiring/scale fault
        Range("batteryVoltage", 6, 18);
        Range("afr1", 6, 25);
        Range("oilPressure", 0, 1000);
        Range("fuelPressure", 0, 1000);
        Range("dutyCycle1", 0, 100);
        bool celsius = def.Channels.TryGetValue("coolant", out var c) && c.Units.Contains('C');
        if (celsius) Range("coolant", -40, 150); else Range("coolant", -40, 302);
        if (def.Channels.TryGetValue("mat", out var mat))
        {
            if (mat.Units.Contains('C')) Range("mat", -40, 150); else Range("mat", -40, 302);
        }
        return issues ?? (IReadOnlyList<ValidationIssue>)Array.Empty<ValidationIssue>();
    }
}
