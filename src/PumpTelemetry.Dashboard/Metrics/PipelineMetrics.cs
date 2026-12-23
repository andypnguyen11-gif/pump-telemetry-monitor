using System.Diagnostics.Metrics;
using PumpTelemetry.Dashboard.Storage;
using PumpTelemetry.Models;
using PumpTelemetry.Pipeline;

namespace PumpTelemetry.Dashboard.Metrics;

/// <summary>
/// Turns what the pipeline reports into metrics, using the meters built into .NET. This class only
/// records. Whether anything collects the numbers, and where they go, is decided where the host is built.
/// </summary>
public sealed class PipelineMetrics : IPipelineObserver, IDisposable
{
    public const string MeterName = "PumpTelemetry";

    private readonly TimeProvider _timeProvider;
    private readonly Counter<long> _readingsProcessed;
    private readonly Counter<long> _readingsDropped;
    private readonly Counter<long> _alertsRaised;
    private readonly Histogram<double> _channelWait;

    // Written by the consumer, read by whichever thread collects the metrics.
    private int _channelDepth;
    private long _messagesFailed;

    public PipelineMetrics(TimeProvider timeProvider, StorageWriter? storage = null)
    {
        _timeProvider = timeProvider;
        Meter = new Meter(MeterName);

        _readingsProcessed = Meter.CreateCounter<long>(
            "pump.readings.processed", "{reading}", "Readings the consumer has handled.");
        _readingsDropped = Meter.CreateCounter<long>(
            "pump.readings.dropped", "{reading}", "Readings a full channel discarded before the consumer saw them.");
        _alertsRaised = Meter.CreateCounter<long>(
            "pump.alerts.raised", "{alert}", "Alerts raised, by type, severity, and device.");
        _channelWait = Meter.CreateHistogram(
            "pump.channel.wait",
            "ms",
            "How long a message waited in the channel before the consumer handled it.",
            advice: new InstrumentAdvice<double>
            {
                HistogramBucketBoundaries = [0.1, 0.5, 1, 5, 10, 50, 100, 500, 1_000, 5_000, 10_000],
            });

        Meter.CreateObservableGauge(
            "pump.channel.depth",
            () => Volatile.Read(ref _channelDepth),
            "{message}",
            "Messages waiting in the channel just after the consumer took one out.");
        Meter.CreateObservableCounter(
            "pump.messages.failed",
            () => Interlocked.Read(ref _messagesFailed),
            "{message}",
            "Messages the consumer could not handle in full, in the current run.");

        if (storage is not null)
        {
            Meter.CreateObservableCounter(
                "pump.storage.rows.written",
                () => (Measurement<long>[])
                [
                    new(storage.Stats.ReadingsWritten, new KeyValuePair<string, object?>("kind", "reading")),
                    new(storage.Stats.AlertsWritten, new KeyValuePair<string, object?>("kind", "alert")),
                ],
                "{row}",
                "Rows written to the database.");
            Meter.CreateObservableCounter(
                "pump.storage.rows.dropped",
                () => storage.Stats.RowsDropped,
                "{row}",
                "Rows that could not be stored: the queue was full or the database kept failing.");
            Meter.CreateObservableCounter(
                "pump.storage.writes.failed",
                () => storage.Stats.FailedWrites,
                "{write}",
                "Batch writes that failed, counting each attempt.");
        }
    }

    public Meter Meter { get; }

    public ValueTask OnMessageHandledAsync(MessageHandled handled)
    {
        var stamp = handled.Message switch
        {
            TelemetryMessage.Reading reading => reading.ReceivedTimestamp,
            TelemetryMessage.Tick tick => tick.Timestamp,
            _ => throw new InvalidOperationException($"Unknown message type {handled.Message.GetType().Name}"),
        };
        _channelWait.Record(_timeProvider.GetElapsedTime(stamp).TotalMilliseconds);

        if (handled.Message is TelemetryMessage.Reading { Value: var value })
        {
            _readingsProcessed.Add(1, new KeyValuePair<string, object?>("device", value.DeviceId));
        }

        foreach (var alert in handled.Alerts)
        {
            _alertsRaised.Add(
                1,
                new KeyValuePair<string, object?>("type", alert.Type.ToString()),
                new KeyValuePair<string, object?>("severity", alert.Severity.ToString()),
                new KeyValuePair<string, object?>("device", alert.DeviceId));
        }

        Volatile.Write(ref _channelDepth, handled.ChannelDepth);
        Interlocked.Exchange(ref _messagesFailed, handled.Stats.MessagesFailed);
        return ValueTask.CompletedTask;
    }

    public void OnReadingDropped(TelemetryReading reading) =>
        _readingsDropped.Add(1, new KeyValuePair<string, object?>("device", reading.DeviceId));

    public void OnShutdownStep(ShutdownStep step)
    {
    }

    public void Dispose() => Meter.Dispose();
}
