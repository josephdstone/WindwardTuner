namespace WMT.Core.Demo;

public readonly record struct DemoState(double Seconds, double Rpm, double MapKpa, double TpsPct, double CltC, double MatC,
    double BattV, double Afr, double AfrTarget, double AdvanceDeg, double PulseWidthMs, double EgoCorrPct, double DwellMs, double BaroKpa,
    double OilKpa = 0, double FuelKpa = 0, double KnockDeg = 0, double DutyPct = 0, double Gear = 0, double FuelLoad = 0);

/// <summary>
/// A repeating 60 s "drive": idle, a full-throttle pull, a shift, a second pull, lift-off, cruise, coast back to idle,
/// while the engine slowly warms up. Deterministic (no RNG) so demos and tests are reproducible. Always physically plausible.
/// </summary>
public sealed class DemoScenario
{
    public const double LoopSeconds = 60;

    public DemoState At(double t)
    {
        double p = t % LoopSeconds;
        double rpm, map, tps, afr, tgt, adv;
        if (p < 6) { rpm = 900 + 18 * Math.Sin(p * 3.1); map = 36; tps = 0; afr = 14.7; tgt = 14.7; adv = 12; }
        else if (p < 14) { double k = Ease((p - 6) / 8); rpm = L(900, 6500, k); map = L(36, 96, Ease((p - 6) / 2)); tps = L(8, 100, Ease((p - 6) / 1.5)); afr = L(14.4, 12.6, k); tgt = 12.5; adv = L(14, 26, k); }
        else if (p < 15) { double k = Ease(p - 14); rpm = L(6500, 4200, k); map = L(96, 40, k); tps = L(100, 10, k); afr = 14.7; tgt = 14.7; adv = L(26, 18, k); }
        else if (p < 24) { double k = Ease((p - 15) / 9); rpm = L(4200, 6500, k); map = L(40, 96, Ease((p - 15) / 1.5)); tps = L(10, 100, Ease((p - 15) / 1.2)); afr = L(14.4, 12.5, k); tgt = 12.5; adv = L(18, 27, k); }
        else if (p < 30) { double k = Ease((p - 24) / 6); rpm = L(6500, 2500, k); map = L(96, 22, Ease((p - 24) / 1.0)); tps = 0; afr = L(12.8, 18.5, Ease((p - 24) / 1.5)); tgt = 14.7; adv = L(27, 30, k); }
        else if (p < 48) { rpm = 2800 + 90 * Math.Sin(p * 0.9); map = 48 + 3 * Math.Sin(p * 0.7); tps = 18 + 2 * Math.Sin(p * 0.8); afr = 14.7 + 0.25 * Math.Sin(p * 2.3); tgt = 14.7; adv = 33; }
        else if (p < 56) { double k = Ease((p - 48) / 8); rpm = L(2800, 900, k); map = L(48, 26, Ease((p - 48) / 2)); tps = 0; afr = L(14.7, 17, Ease((p - 48) / 2)); tgt = 14.7; adv = L(33, 12, k); }
        else { double k = Ease((p - 56) / 4); rpm = L(920, 900, k) + 15 * Math.Sin(p * 3.1); map = L(30, 36, k); tps = 0; afr = 14.7 + 0.2 * Math.Sin(p * 2.0); tgt = 14.7; adv = 12; }

        afr = Math.Clamp(afr, 9, 20);
        double clt = 40 + 48 * (1 - Math.Exp(-t / 240));                 // warms from 40 C toward ~88 C
        double mat = 28 + 14 * (1 - Math.Exp(-t / 400)) + (map > 80 ? 4 : 0);
        double pw = Math.Max(0.8, 1.1 + 5.2 * map / 100 * (14.7 / afr) * 0.55);
        double oil = rpm > 400 ? 180 + rpm / 40 : 40;
        double fuelP = 300 + (map > 80 ? 20 : 0);
        double duty = Math.Clamp(pw / 12.0 * 100, 4, 88);
        double gear = rpm < 1200 ? 1 : rpm < 2800 ? 2 : rpm < 4200 ? 3 : 4;
        return new DemoState(t, Math.Max(rpm, 0), map, tps, clt, mat, 14.0 - (tps > 90 ? 0.2 : 0) + 0.05 * Math.Sin(t * 1.7),
            afr, tgt, adv, pw, 3 * Math.Sin(t * 0.6), 3.0, 101.3, oil, fuelP, 0, duty, gear, map);
    }

    static double L(double a, double b, double k) => a + (b - a) * Math.Clamp(k, 0, 1);
    static double Ease(double k) { k = Math.Clamp(k, 0, 1); return k * k * (3 - 2 * k); }
}
