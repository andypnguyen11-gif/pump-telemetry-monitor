using System.Threading.Channels;
using PumpTelemetry.Models;

namespace PumpTelemetry.Pipeline;

/// <summary>
/// Anything that writes readings to the channel until it is cancelled. A simulated device's loop is one.
/// A caller can supply others, which is how readings from outside the process reach the same pipeline.
/// </summary>
public delegate Task TelemetryProducer(ChannelWriter<TelemetryMessage> writer, CancellationToken cancellationToken);
