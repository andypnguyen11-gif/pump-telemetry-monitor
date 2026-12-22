using PumpTelemetry.Alerts;
using PumpTelemetry.Models;

namespace PumpTelemetry.Pipeline;

/// <summary>
/// One message the consumer has finished handling: the alerts it raised, the detector's device state
/// and the conditions still active straight afterwards, and how many messages were still waiting in the channel.
/// </summary>
public sealed record MessageHandled(
    TelemetryMessage Message,
    IReadOnlyList<Alert> Alerts,
    IReadOnlyList<DeviceSnapshot> Devices,
    IReadOnlyList<ActiveAlert> ActiveAlerts,
    int ChannelDepth,
    PipelineStats Stats);
