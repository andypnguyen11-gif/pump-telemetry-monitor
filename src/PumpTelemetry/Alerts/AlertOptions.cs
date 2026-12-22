namespace PumpTelemetry.Alerts;

public sealed record AlertOptions
{
    /// <summary>A reading alerts when its pressure is strictly above this value (psi).</summary>
    public double PressureThreshold { get; init; } = 100.0;

    /// <summary>A device alerts when it has been quiet for strictly longer than this.</summary>
    public TimeSpan SilenceTimeout { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Vibration above this is a warning (mm/s RMS). This and the critical limit are the zone boundaries
    /// commonly cited from ISO 10816-1 for medium sized machines.
    /// </summary>
    public double VibrationWarning { get; init; } = 2.8;

    public double VibrationCritical { get; init; } = 7.1;

    /// <summary>Bearing temperature above this is a warning (°C). Typical plant practice, not from a standard.</summary>
    public double TemperatureWarning { get; init; } = 80.0;

    public double TemperatureCritical { get; init; } = 95.0;

    /// <summary>Flow strictly below this is critical (gallons a minute): the pump is moving next to nothing.</summary>
    public double FlowLowThreshold { get; init; } = 150.0;

    /// <summary>
    /// How far back through its limit a value must come before a limit alert clears, as a fraction of the
    /// limit. Without it, a value that hovers at a limit would alert again and again.
    /// </summary>
    public double ClearMargin { get; init; } = 0.10;

    /// <summary>A trend warning is raised when a rising value is on course to pass its limit within this time.</summary>
    public TimeSpan TrendHorizon { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>How quickly the trend forgets old readings. Longer is steadier and slower to notice.</summary>
    public TimeSpan TrendSmoothing { get; init; } = TimeSpan.FromSeconds(2);
}
