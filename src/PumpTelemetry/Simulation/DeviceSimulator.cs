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

    // Fault requests arrive from another thread while this device's own task is producing readings, so
    // each flag is set and taken with Interlocked. Next to the dropped readings counter, these are the
    // only state in the app that two threads share.
    private int _spikeRequested;
    private int _swapRequested;
    private int _silenceRequested;

    // The reading count at which a requested swap began. Only this device's own task touches it.
    private long? _requestedSwapAt;

    public string DeviceId => profile.DeviceId;

    /// <summary>
    /// Asks for one fault: a spike or a swap on the next reading, or a silence after it. Asking again
    /// before it has been applied changes nothing.
    /// </summary>
    public void RequestFault(DeviceFault fault)
    {
        switch (fault)
        {
            case DeviceFault.PressureSpike:
                Interlocked.Exchange(ref _spikeRequested, 1);
                break;
            case DeviceFault.SequenceSwap:
                Interlocked.Exchange(ref _swapRequested, 1);
                break;
            case DeviceFault.Silence:
                Interlocked.Exchange(ref _silenceRequested, 1);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(fault), fault, "Unknown fault");
        }
    }

    public TelemetryReading NextReading()
    {
        _readingCount++;

        var normalPressure = Between(profile.MinPressure, profile.MaxPressure);
        var temperature = Between(profile.MinTemperature, profile.MaxTemperature);
        var spikeRequested = Take(ref _spikeRequested);
        var spike = spikeRequested || IsDue(profile.PressureSpikeEvery, _readingCount);
        var pressure = spike ? profile.PressureSpikeValue : normalPressure;

        return new TelemetryReading(profile.DeviceId, timeProvider.GetUtcNow(), pressure, temperature, SequenceNumber());
    }

    /// <summary>The next reading, stamped with the moment this app received it.</summary>
    public TelemetryMessage.Reading NextMessage() => new(NextReading(), timeProvider.GetTimestamp());

    public TimeSpan NextDelay()
    {
        var silenceRequested = Take(ref _silenceRequested);

        return silenceRequested || IsDue(profile.SilenceEvery, _readingCount)
            ? profile.SilenceDuration
            : TimeSpan.FromMilliseconds(_random.Next(100, 501));
    }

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
    // A requested swap does the same thing, starting at whichever reading comes next.
    private long SequenceNumber()
    {
        if (Take(ref _swapRequested))
        {
            _requestedSwapAt = _readingCount;
            return _readingCount + 1;
        }

        if (IsDue(profile.SequenceSwapEvery, _readingCount))
        {
            return _readingCount + 1;
        }

        if (IsDue(profile.SequenceSwapEvery, _readingCount - 1) || _requestedSwapAt == _readingCount - 1)
        {
            return _readingCount - 1;
        }

        return _readingCount;
    }

    private static bool Take(ref int requested) => Interlocked.Exchange(ref requested, 0) == 1;

    private static bool IsDue(int? every, long readingCount) =>
        every is > 0 and var n && readingCount > 0 && readingCount % n == 0;

    private double Between(double min, double max) => min + (_random.NextDouble() * (max - min));
}
