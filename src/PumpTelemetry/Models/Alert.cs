namespace PumpTelemetry.Models;

public enum AlertType
{
    PressureHigh,
    OutOfOrder,
    DeviceSilent,
    VibrationHigh,
    TemperatureHigh,
    FlowLow,
    TrendWarning,
}

/// <summary>How much an alert matters. Critical needs someone now; a warning is worth a look.</summary>
public enum AlertSeverity
{
    Warning,
    Critical,
}

/// <summary>An abnormal condition. Detail holds the value that triggered it, in words.</summary>
public sealed record Alert(AlertType Type, AlertSeverity Severity, string DeviceId, DateTimeOffset Timestamp, string Detail);
