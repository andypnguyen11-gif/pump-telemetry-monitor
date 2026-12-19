namespace PumpTelemetry.Simulation;

/// <summary>
/// How one simulated device behaves. The three fault settings are off when null or zero.
/// Each counts readings from 1, so "every 5" means readings 5, 10, 15 and so on.
/// </summary>
public sealed record DeviceProfile
{
    public required string DeviceId { get; init; }

    /// <summary>Seed for this device's own random generator, so a run can be repeated exactly.</summary>
    public required int Seed { get; init; }

    public double MinPressure { get; init; } = 60.0;

    public double MaxPressure { get; init; } = 90.0;

    public double MinTemperature { get; init; } = 35.0;

    public double MaxTemperature { get; init; } = 55.0;

    /// <summary>Every Nth reading reports <see cref="PressureSpikeValue"/> instead of a normal pressure.</summary>
    public int? PressureSpikeEvery { get; init; }

    public double PressureSpikeValue { get; init; } = 130.0;

    /// <summary>Every Nth reading swaps sequence numbers with the reading after it. Needs 2 or more to have an effect.</summary>
    public int? SequenceSwapEvery { get; init; }

    /// <summary>After every Nth reading the device stays quiet for <see cref="SilenceDuration"/>.</summary>
    public int? SilenceEvery { get; init; }

    public TimeSpan SilenceDuration { get; init; } = TimeSpan.FromSeconds(7);
}
