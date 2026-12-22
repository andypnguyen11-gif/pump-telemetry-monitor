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

    /// <summary>What the plant calls this pump, shown next to its id. Empty when it has no other name.</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>The pump's design point. Its healthy readings sit around these values.</summary>
    public PumpSpec Spec { get; init; } = new();

    /// <summary>Every Nth reading reports <see cref="PressureSpikeValue"/> instead of a normal pressure.</summary>
    public int? PressureSpikeEvery { get; init; }

    public double PressureSpikeValue { get; init; } = 130.0;

    /// <summary>Every Nth reading swaps sequence numbers with the reading after it. Needs 2 or more to have an effect.</summary>
    public int? SequenceSwapEvery { get; init; }

    /// <summary>After every Nth reading the device stays quiet for <see cref="SilenceDuration"/>.</summary>
    public int? SilenceEvery { get; init; }

    public TimeSpan SilenceDuration { get; init; } = TimeSpan.FromSeconds(7);
}
