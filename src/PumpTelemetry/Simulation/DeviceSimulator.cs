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

    // How far a sensor's reading strays from the true value: a fraction of it, or degrees for temperature.
    private const double PressureNoise = 0.015;
    private const double FlowNoise = 0.015;
    private const double VibrationNoise = 0.04;
    private const double CurrentNoise = 0.01;
    private const double TemperatureNoise = 0.4;

    private long _readingCount;

    // Fault requests arrive from another thread while this device's own task is producing readings, so
    // each flag is set and taken with Interlocked. Next to the dropped readings counter, these are the
    // only state in the app that two threads share.
    private int _spikeRequested;
    private int _swapRequested;
    private int _silenceRequested;

    // A requested machine fault, as its enum value plus one so that zero can mean "none".
    private int _scenarioRequested;

    // The machine fault in progress and when it began. Only this device's own task touches these.
    private DeviceFault? _scenario;
    private long _scenarioStarted;

    // The reading count at which a requested swap began. Only this device's own task touches it.
    private long? _requestedSwapAt;

    public string DeviceId => profile.DeviceId;

    /// <summary>
    /// Asks for one fault: a spike or a swap on the next reading, or a silence after it. Asking again
    /// before it has been applied changes nothing. A machine fault starts on the next reading and replaces
    /// one that is already running.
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
            case DeviceFault.BearingWear:
            case DeviceFault.Cavitation:
            case DeviceFault.BlockedDischarge:
            case DeviceFault.DryRun:
                Interlocked.Exchange(ref _scenarioRequested, (int)fault + 1);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(fault), fault, "Unknown fault");
        }
    }

    public TelemetryReading NextReading()
    {
        _readingCount++;

        var signals = CurrentSignals();

        // Every reading draws the same five numbers in the same order, so a fault never shifts the
        // noise on the readings after it and a seed still repeats a run exactly.
        var normalPressure = signals.Pressure * Noisy(PressureNoise * signals.Roughness);
        var temperature = signals.Temperature + (TemperatureNoise * Noise());
        var flow = signals.Flow * Noisy(FlowNoise * signals.Roughness);
        var vibration = signals.Vibration * Noisy(VibrationNoise);
        var current = signals.MotorCurrent * Noisy(CurrentNoise);

        var spikeRequested = Take(ref _spikeRequested);
        var spike = spikeRequested || IsDue(profile.PressureSpikeEvery, _readingCount);
        var pressure = spike ? profile.PressureSpikeValue : normalPressure;

        return new TelemetryReading(
            profile.DeviceId,
            timeProvider.GetUtcNow(),
            pressure,
            temperature,
            flow,
            vibration,
            current,
            SequenceNumber());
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

    // What the pump's instruments would read right now with perfect sensors: healthy, or wherever the
    // machine fault in progress has got to. A fault is timed from the reading it started on.
    private PumpSignals CurrentSignals()
    {
        if (Interlocked.Exchange(ref _scenarioRequested, 0) is > 0 and var requested)
        {
            _scenario = (DeviceFault)(requested - 1);
            _scenarioStarted = timeProvider.GetTimestamp();
        }

        if (_scenario is not { } scenario)
        {
            return PumpModel.Healthy(profile.Spec);
        }

        var elapsed = timeProvider.GetElapsedTime(_scenarioStarted);
        if (elapsed >= PumpModel.Duration(scenario))
        {
            _scenario = null;
        }

        return PumpModel.Signals(profile.Spec, scenario, elapsed);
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

    // Between -1 and 1.
    private double Noise() => (2.0 * _random.NextDouble()) - 1.0;

    // A factor within the given fraction either side of 1.
    private double Noisy(double fraction) => 1.0 + (fraction * Noise());
}
