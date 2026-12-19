namespace PumpTelemetry.Models;

/// <summary>One measurement from one device. SequenceNumber increases by one per reading on a healthy device.</summary>
public sealed record TelemetryReading(
    string DeviceId,
    DateTimeOffset Timestamp,
    double Pressure,
    double Temperature,
    long SequenceNumber);
