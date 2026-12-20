using PumpTelemetry.Alerts;
using PumpTelemetry.Models;

namespace PumpTelemetry.Pipeline;

/// <summary>
/// One message the consumer has finished handling: the alerts it raised, the detector's device state
/// straight afterwards, and how many messages were still waiting in the channel.
/// </summary>
public sealed record MessageHandled(
    TelemetryMessage Message,
    IReadOnlyList<Alert> Alerts,
    IReadOnlyList<DeviceSnapshot> Devices,
    int ChannelDepth,
    PipelineStats Stats);
