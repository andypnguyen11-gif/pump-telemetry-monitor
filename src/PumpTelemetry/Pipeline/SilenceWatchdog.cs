using System.Threading.Channels;
using PumpTelemetry.Models;

namespace PumpTelemetry.Pipeline;

/// <summary>
/// Writes a tick to the channel at a fixed interval. The consumer checks for silent devices when it
/// reads one, so the check runs on the consumer like every other message and needs no locking.
/// </summary>
public sealed class SilenceWatchdog(TimeSpan interval, TimeProvider timeProvider)
{
    public async Task RunAsync(ChannelWriter<TelemetryMessage> writer, CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(interval, timeProvider);
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken))
            {
                await writer.WriteAsync(new TelemetryMessage.Tick(timeProvider.GetTimestamp()), cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
            // Cancellation is the normal way to stop the watchdog.
        }
    }
}
