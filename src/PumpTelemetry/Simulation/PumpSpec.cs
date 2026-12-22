namespace PumpTelemetry.Simulation;

/// <summary>What one pump was built to do: the point it runs at when nothing is wrong.</summary>
public sealed record PumpSpec
{
    /// <summary>Discharge pressure at the design point, in psi.</summary>
    public double DesignPressure { get; init; } = 75.0;

    /// <summary>Flow at the design point, in gallons a minute.</summary>
    public double DesignFlow { get; init; } = 400.0;

    /// <summary>What the motor draws at the design point, in amps.</summary>
    public double FullLoadCurrent { get; init; } = 42.0;
}

/// <summary>
/// The five measurements at one moment, before any sensor noise. Roughness says how unsteady the
/// pressure and flow are: 1 for a pump running smoothly, more when it is cavitating.
/// </summary>
public readonly record struct PumpSignals(
    double Pressure,
    double Temperature,
    double Flow,
    double Vibration,
    double MotorCurrent,
    double Roughness = 1.0);
