namespace WMT.Core.Vehicles;

public enum Aspiration { Naturally, Turbo, Supercharged }
public enum FuelType { Gasoline, E10, E85 }

/// <summary>What the user knows about their car. Stored with the project; used to fill the starting tune and for the project's record.</summary>
public sealed record CarSpec
{
    public string Make { get; init; } = "";
    public string Model { get; init; } = "";
    public int Year { get; init; }
    public int Cylinders { get; init; } = 4;
    public double DisplacementLiters { get; init; } = 2.0;
    public Aspiration Aspiration { get; init; } = Aspiration.Naturally;
    /// <summary>Injector size at its rated fuel pressure, cc/min (gasoline).</summary>
    public double InjectorCcPerMin { get; init; } = 440;
    public FuelType Fuel { get; init; } = FuelType.Gasoline;
    public bool OddFire { get; init; }
    public int IdleRpm { get; init; } = 850;

    public IReadOnlyList<string> Validate()
    {
        var e = new List<string>();
        if (Cylinders is < 1 or > 12) e.Add("Cylinders must be between 1 and 12.");
        if (DisplacementLiters is < 0.1 or > 12) e.Add("Engine size must be between 0.1 and 12 liters.");
        if (InjectorCcPerMin is < 50 or > 3000) e.Add("Injector size must be between 50 and 3000 cc/min.");
        if (IdleRpm is < 400 or > 2500) e.Add("Idle RPM should be between 400 and 2500.");
        return e;
    }

    /// <summary>Stoichiometric air:fuel ratio and fuel density (g/cc) for the chosen fuel.</summary>
    public (double Stoich, double Density) FuelProps => Fuel switch { FuelType.E85 => (9.8, 0.785), FuelType.E10 => (14.1, 0.745), _ => (14.7, 0.74) };

    /// <summary>
    /// Required fuel (ms): injector time to deliver stoichiometric fuel for one cylinder's full air charge at 100 % VE, sea level, 25 °C.
    /// Derived from first principles; TunerStudio's own calculator can differ by a few percent. The VE table absorbs any difference,
    /// but it is only a starting point and must be verified before the engine is started.
    /// </summary>
    public double RequiredFuelMs()
    {
        const double airDensityGPerCc = 1.184e-3;
        var (afr, rho) = FuelProps;
        double cylCc = DisplacementLiters * 1000 / Cylinders;
        double fuelG = airDensityGPerCc * cylCc / afr;
        double flowGPerMs = InjectorCcPerMin * rho / 60000.0;
        return Math.Round(fuelG / flowGPerMs, 3);
    }
}
