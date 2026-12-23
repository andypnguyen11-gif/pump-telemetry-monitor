using System.Text.Json;
using System.Text.Json.Serialization;
using PumpTelemetry.Alerts;
using PumpTelemetry.Models;
using PumpTelemetry.Pipeline;
using PumpTelemetry.Simulation;

namespace PumpTelemetry.Dashboard;

/// <summary>Something that happened in the running app, as the browser receives it. Type tells the kinds apart.</summary>
public abstract record DashboardEvent(string Type);

/// <summary>A device's id, which is its plant tag, and the name the plant knows it by.</summary>
public sealed record DeviceInfo(string DeviceId, string Name);

public sealed record RunStarted(
    IReadOnlyList<DeviceInfo> Devices,
    double PressureThreshold,
    double SilenceTimeoutSeconds,
    int Capacity,
    int ConsumerDelayMs) : DashboardEvent("run-started");

/// <summary>Kind is "reading" or "tick". Reading is null for a tick.</summary>
public sealed record MessageHandledEvent(
    string Kind,
    ReadingDto? Reading,
    double WaitedMs,
    IReadOnlyList<AlertDto> Alerts,
    IReadOnlyList<DeviceDto> Devices,
    IReadOnlyList<ActiveAlertDto> ActiveAlerts,
    int ChannelDepth,
    StatsDto Stats) : DashboardEvent("message-handled");

public sealed record ReadingDropped(string DeviceId, long SequenceNumber, long DroppedTotal)
    : DashboardEvent("reading-dropped");

public sealed record FaultRequested(string DeviceId, DeviceFault Fault) : DashboardEvent("fault-requested");

public sealed record AlertAcknowledged(string DeviceId, AlertType AlertType) : DashboardEvent("alert-acknowledged");

public sealed record ConsumerDelayChanged(int Milliseconds) : DashboardEvent("consumer-delay-changed");

public sealed record ConsumerPauseChanged(bool Paused) : DashboardEvent("consumer-pause-changed");

public sealed record ShutdownStepEvent(ShutdownStep Step) : DashboardEvent("shutdown-step");

/// <summary>Stats is null when the run failed. Failure is null when it stopped cleanly.</summary>
public sealed record RunStopped(StatsDto? Stats, string? Failure) : DashboardEvent("run-stopped");

public sealed record ReadingDto(
    string DeviceId,
    DateTimeOffset Timestamp,
    double Pressure,
    double Temperature,
    double Flow,
    double Vibration,
    double MotorCurrent,
    long SequenceNumber);

public sealed record AlertDto(AlertType Type, AlertSeverity Severity, string DeviceId, DateTimeOffset Timestamp, string Detail)
{
    public static AlertDto From(Alert alert) =>
        new(alert.Type, alert.Severity, alert.DeviceId, alert.Timestamp, alert.Detail);
}

/// <summary>A condition that holds right now, and whether someone has acknowledged it.</summary>
public sealed record ActiveAlertDto(string DeviceId, AlertType Type, AlertSeverity Severity, bool Acknowledged);

/// <summary>The limits the detector alerts on, so the page can draw them and say how close a value is.</summary>
public sealed record LimitsDto(
    double Pressure,
    double VibrationWarning,
    double VibrationCritical,
    double TemperatureWarning,
    double TemperatureCritical,
    double FlowLow)
{
    public static LimitsDto From(AlertOptions options) => new(
        options.PressureThreshold,
        options.VibrationWarning,
        options.VibrationCritical,
        options.TemperatureWarning,
        options.TemperatureCritical,
        options.FlowLowThreshold);
}

public sealed record DeviceDto(string DeviceId, long HighestSequence, double QuietSeconds, bool SilenceAlerted);

public sealed record StatsDto(long ReadingsProcessed, long AlertsRaised, long ReadingsDropped, long MessagesFailed)
{
    public static StatsDto From(PipelineStats stats) =>
        new(stats.ReadingsProcessed, stats.AlertsRaised, stats.ReadingsDropped, stats.MessagesFailed);
}

public static class DashboardJson
{
    /// <summary>camelCase property names, and enums as camelCase strings, which is what the browser code expects.</summary>
    public static JsonSerializerOptions Options { get; } = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };
}
