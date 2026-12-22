using PumpTelemetry.Models;

namespace PumpTelemetry.Alerts;

/// <summary>A condition that holds for a device right now, as opposed to the moment its alert was raised.</summary>
public sealed record ActiveAlert(string DeviceId, AlertType Type, AlertSeverity Severity);
