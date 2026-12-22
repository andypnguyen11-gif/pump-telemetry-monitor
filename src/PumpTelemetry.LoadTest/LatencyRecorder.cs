using System.Diagnostics;
using PumpTelemetry.Models;
using PumpTelemetry.Pipeline;

namespace PumpTelemetry.LoadTest;

/// <summary>
/// Records how long each message waited between being written and being handled. Only the consumer
/// calls it, so it needs no locking. Waits are counted in buckets a tenth of a millisecond wide, which
/// keeps memory fixed however long the run is.
/// </summary>
public sealed class LatencyRecorder : IPipelineObserver
{
    private const double BucketMilliseconds = 0.1;

    // The last bucket holds everything from ten seconds up.
    private readonly long[] _buckets = new long[100_001];
    private long _count;

    public ValueTask OnMessageHandledAsync(MessageHandled handled)
    {
        if (handled.Message is TelemetryMessage.Reading reading)
        {
            Record(Stopwatch.GetElapsedTime(reading.ReceivedTimestamp).TotalMilliseconds);
        }

        return ValueTask.CompletedTask;
    }

    public void OnReadingDropped(TelemetryReading reading)
    {
    }

    public void OnShutdownStep(ShutdownStep step)
    {
    }

    public void Record(double milliseconds)
    {
        var bucket = (int)Math.Min(Math.Max(milliseconds, 0) / BucketMilliseconds, _buckets.Length - 1);
        _buckets[bucket]++;
        _count++;
    }

    /// <summary>
    /// The wait that <paramref name="percent"/> percent of messages stayed at or under, as the upper edge
    /// of its bucket. Zero when nothing was recorded.
    /// </summary>
    public double Percentile(double percent)
    {
        if (_count == 0)
        {
            return 0;
        }

        var target = Math.Max(1, (long)Math.Ceiling(_count * percent / 100.0));
        long seen = 0;
        for (var bucket = 0; bucket < _buckets.Length; bucket++)
        {
            seen += _buckets[bucket];
            if (seen >= target)
            {
                return (bucket + 1) * BucketMilliseconds;
            }
        }

        return _buckets.Length * BucketMilliseconds;
    }
}
