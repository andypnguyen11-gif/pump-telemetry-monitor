namespace PumpTelemetry.Alerts;

public sealed record AlertOptions
{
    /// <summary>A reading alerts when its pressure is strictly above this value (psi).</summary>
    public double PressureThreshold { get; init; } = 100.0;

    /// <summary>A device alerts when it has been quiet for strictly longer than this.</summary>
    public TimeSpan SilenceTimeout { get; init; } = TimeSpan.FromSeconds(5);
}
