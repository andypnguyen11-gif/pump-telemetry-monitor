namespace PumpTelemetry.Models;

/// <summary>
/// What travels through the channel: a device reading, or a tick that tells the consumer to check for silent devices.
/// The private constructor keeps the set of message kinds closed to the two nested records.
/// </summary>
public abstract record TelemetryMessage
{
    private TelemetryMessage()
    {
    }

    public sealed record Reading(TelemetryReading Value) : TelemetryMessage;

    public sealed record Tick : TelemetryMessage;
}
