namespace PumpTelemetry.Models;

/// <summary>
/// What travels through the channel: a device reading, or a tick that tells the consumer to check for silent devices.
/// The private constructor keeps the set of message kinds closed to the two nested records.
/// Both kinds carry the monotonic timestamp (<see cref="TimeProvider.GetTimestamp"/>) taken when they were
/// written to the channel, so the silence check does not depend on how long a message waited to be read.
/// </summary>
public abstract record TelemetryMessage
{
    private TelemetryMessage()
    {
    }

    public sealed record Reading(TelemetryReading Value, long ReceivedTimestamp) : TelemetryMessage;

    public sealed record Tick(long Timestamp) : TelemetryMessage;
}
