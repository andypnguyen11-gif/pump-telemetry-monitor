using System.Threading.Channels;
using PumpTelemetry.Models;

namespace PumpTelemetry.Simulation;

/// <summary>
/// One simulated device. NextReading and NextDelay hold all the logic and never wait, so tests call them
/// directly. RunAsync is only the loop that sends a reading and then waits.
/// </summary>
public sealed class DeviceSimulator(DeviceProfile profile, TimeProvider timeProvider)
{
    // Random is not thread safe, so each device owns its own instance. The seed makes runs repeatable.
    private readonly Random _random = new(profile.Seed);

    private long _readingCount;

    public TelemetryReading NextReading()
    {
        _readingCount++;

        var normalPressure = Between(profile.MinPressure, profile.MaxPressure);
        var temperature = Between(profile.MinTemperature, profile.MaxTemperature);
        var pressure = IsDue(profile.PressureSpikeEvery, _readingCount) ? profile.PressureSpikeValue : normalPressure;

        return new TelemetryReading(profile.DeviceId, timeProvider.GetUtcNow(), pressure, temperature, SequenceNumber());
    }

    /// <summary>The next reading, stamped with the moment this app received it.</summary>
    public TelemetryMessage.Reading NextMessage() => new(NextReading(), timeProvider.GetTimestamp());

    public TimeSpan NextDelay() =>
        IsDue(profile.SilenceEvery, _readingCount)
            ? profile.SilenceDuration
            : TimeSpan.FromMilliseconds(_random.Next(100, 501));

    public async Task RunAsync(ChannelWriter<TelemetryMessage> writer, CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                await writer.WriteAsync(NextMessage(), cancellationToken);
                await Task.Delay(NextDelay(), timeProvider, cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
            // Cancellation is the normal way to stop a device.
        }
    }

    // A channel keeps each producer's order, so out-of-order readings never happen by accident.
    // The swap fault creates them on purpose: reading N takes N+1's number and N+1 takes N's.
    private long SequenceNumber()
    {
        if (IsDue(profile.SequenceSwapEvery, _readingCount))
        {
            return _readingCount + 1;
        }

        if (IsDue(profile.SequenceSwapEvery, _readingCount - 1))
        {
            return _readingCount - 1;
        }

        return _readingCount;
    }

    private static bool IsDue(int? every, long readingCount) =>
        every is > 0 and var n && readingCount > 0 && readingCount % n == 0;

    private double Between(double min, double max) => min + (_random.NextDouble() * (max - min));
}
