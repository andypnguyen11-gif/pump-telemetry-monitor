namespace PumpTelemetry.Models;

public enum AlertType
{
    PressureHigh,
    OutOfOrder,
    DeviceSilent,
}

/// <summary>An abnormal condition. Detail holds the value that triggered it, in words.</summary>
public sealed record Alert(AlertType Type, string DeviceId, DateTimeOffset Timestamp, string Detail);
