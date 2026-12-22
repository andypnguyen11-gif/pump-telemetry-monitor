using System.Threading.Channels;
using PumpTelemetry.Alerts;
using PumpTelemetry.Models;

namespace PumpTelemetry.Pipeline;

/// <summary>
/// The channel between producers and the alert detector, plus the single loop that reads it.
/// Producers and the watchdog write to <see cref="Writer"/>; <see cref="RunAsync"/> is the only reader.
/// </summary>
public sealed class TelemetryPipeline
{
    public const int DefaultCapacity = 1_000;

    private readonly Channel<TelemetryMessage> _channel;
    private readonly AlertDetector _detector;
    private readonly IAlertSink _sink;
    private readonly IPipelineObserver? _observer;

    public TelemetryPipeline(
        AlertDetector detector,
        IAlertSink sink,
        int capacity = DefaultCapacity,
        IPipelineObserver? observer = null)
    {
        _detector = detector;
        _sink = sink;
        _observer = observer;

        // DropOldest means a write never waits: when the channel is full the oldest message is discarded
        // to make room. Memory stays capped and a slow consumer cannot stall a device.
        var options = new BoundedChannelOptions(capacity)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false,
        };
        _channel = Channel.CreateBounded<TelemetryMessage>(options, OnDropped);
    }

    public ChannelWriter<TelemetryMessage> Writer => _channel.Writer;

    public PipelineStats Stats { get; } = new();

    /// <summary>
    /// Reads until the writer is completed and the channel is empty. It takes no cancellation token on
    /// purpose: cancelling the read would throw away readings that are still buffered.
    /// </summary>
    public async Task RunAsync()
    {
        await foreach (var message in _channel.Reader.ReadAllAsync())
        {
            // An exception that escaped this loop would end it, and nobody would find out until shutdown
            // while every later reading piled up unread. One bad message is counted and reported instead.
            try
            {
                var alerts = Handle(message);

                if (_observer is not null)
                {
                    // The snapshot is taken here, on the consumer, so the detector's state still has one owner.
                    await _observer.OnMessageHandledAsync(new MessageHandled(
                        message,
                        alerts,
                        _detector.Snapshot(StampOf(message)),
                        _detector.ActiveAlerts(),
                        _channel.Reader.Count,
                        Stats));
                }
            }
            catch (Exception ex)
            {
                Stats.RecordMessageFailed();
                Console.Error.WriteLine($"Failed to handle {message.GetType().Name}: {ex.Message}");
            }
        }
    }

    private static long StampOf(TelemetryMessage message) => message switch
    {
        TelemetryMessage.Reading reading => reading.ReceivedTimestamp,
        TelemetryMessage.Tick tick => tick.Timestamp,
        _ => throw new InvalidOperationException($"Unknown message type {message.GetType().Name}"),
    };

    private IReadOnlyList<Alert> Handle(TelemetryMessage message)
    {
        IReadOnlyList<Alert> alerts;
        switch (message)
        {
            case TelemetryMessage.Reading reading:
                alerts = _detector.Process(reading.Value, reading.ReceivedTimestamp);

                // "Processed" means the detector has seen it, even if writing one of its alerts fails below.
                Stats.RecordReadingProcessed();
                break;
            case TelemetryMessage.Tick tick:
                alerts = _detector.CheckSilence(tick.Timestamp);
                break;
            default:
                throw new InvalidOperationException($"Unknown message type {message.GetType().Name}");
        }

        // Each alert is written on its own. The detector has already recorded these alerts (a silent
        // device is flagged as alerted), so one that is skipped here would never be raised again.
        List<Exception>? failures = null;
        foreach (var alert in alerts)
        {
            try
            {
                _sink.Write(alert);
                Stats.RecordAlertRaised();
            }
            catch (Exception ex)
            {
                (failures ??= []).Add(ex);
            }
        }

        // Thrown only after every alert has had its turn, so the message is counted as failed once.
        if (failures is not null)
        {
            throw new AggregateException(failures);
        }

        return alerts;
    }

    // Ticks can be dropped too, but only lost readings are data loss worth reporting.
    private void OnDropped(TelemetryMessage dropped)
    {
        if (dropped is TelemetryMessage.Reading reading)
        {
            Stats.RecordReadingDropped();
            _observer?.OnReadingDropped(reading.Value);
        }
    }
}
