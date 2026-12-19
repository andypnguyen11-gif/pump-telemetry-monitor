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

    public TelemetryPipeline(AlertDetector detector, IAlertSink sink, int capacity = DefaultCapacity)
    {
        _detector = detector;
        _sink = sink;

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
                Handle(message);
            }
            catch (Exception ex)
            {
                Stats.RecordMessageFailed();
                Console.Error.WriteLine($"Failed to handle {message.GetType().Name}: {ex.Message}");
            }
        }
    }

    private void Handle(TelemetryMessage message)
    {
        IReadOnlyList<Alert> alerts;
        switch (message)
        {
            case TelemetryMessage.Reading reading:
                alerts = _detector.Process(reading.Value);

                // "Processed" means the detector has seen it, even if writing one of its alerts fails below.
                Stats.RecordReadingProcessed();
                break;
            case TelemetryMessage.Tick:
                alerts = _detector.CheckSilence();
                break;
            default:
                throw new InvalidOperationException($"Unknown message type {message.GetType().Name}");
        }

        foreach (var alert in alerts)
        {
            _sink.Write(alert);
            Stats.RecordAlertRaised();
        }
    }

    // Ticks can be dropped too, but only lost readings are data loss worth reporting.
    private void OnDropped(TelemetryMessage dropped)
    {
        if (dropped is TelemetryMessage.Reading)
        {
            Stats.RecordReadingDropped();
        }
    }
}
