using System.Collections.Concurrent;
using System.Text.Json;
using System.Threading.Channels;
using PumpTelemetry.Models;
using PumpTelemetry.Pipeline;

namespace PumpTelemetry.Dashboard;

/// <summary>
/// Watches the pipeline and sends what it sees to every connected browser as JSON.
/// It can also slow the consumer down or pause it, because the consumer waits for it after every message.
/// Unlike the core app, this class is called from several threads at once (the consumer, the producers,
/// and web requests), so it keeps its clients in a concurrent collection.
/// </summary>
public sealed class EventBroadcaster(TimeProvider timeProvider) : IPipelineObserver
{
    public const int ClientCapacity = 500;

    private readonly ConcurrentDictionary<Guid, Channel<string>> _clients = new();

    private readonly AlertAcknowledgements _acknowledgements = new();

    private long _dropped;
    private int _consumerDelayMilliseconds;
    private CancellationTokenSource _delayChanged = new();

    // Not null while the consumer is paused. It completes when the consumer is resumed.
    private TaskCompletionSource? _resumed;

    // A pause and the publishing of a handled message take turns under this lock. That makes the order
    // a browser sees exact: the first message handled after "paused" is the one the consumer is held on.
    private readonly Lock _pauseGate = new();

    /// <summary>
    /// How long the consumer is held after each message. Zero means not at all. Setting it also releases
    /// a message that is being held right now, so a change (or a stop) takes effect straight away.
    /// </summary>
    public int ConsumerDelayMilliseconds
    {
        get => Volatile.Read(ref _consumerDelayMilliseconds);
        set
        {
            Volatile.Write(ref _consumerDelayMilliseconds, value);
            Interlocked.Exchange(ref _delayChanged, new CancellationTokenSource()).Cancel();
        }
    }

    /// <summary>While true the consumer is held after the message it is handling, for as long as the pause lasts.</summary>
    public bool ConsumerPaused => Volatile.Read(ref _resumed) is not null;

    /// <summary>
    /// Pauses or resumes the consumer and publishes the change. Resuming releases a message that is being
    /// held. False when the consumer was already in that state, and then nothing is published.
    /// </summary>
    public bool SetConsumerPaused(bool paused)
    {
        TaskCompletionSource? released;
        lock (_pauseGate)
        {
            if (ConsumerPaused == paused)
            {
                return false;
            }

            released = _resumed;

            // Continuations run elsewhere, so a resume from a web request does not carry on the consumer's work itself.
            Volatile.Write(
                ref _resumed,
                paused ? new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously) : null);
            Publish(new ConsumerPauseChanged(paused));
        }

        released?.TrySetResult();
        return true;
    }

    /// <summary>The active alerts as of the last handled message, each marked with whether it is acknowledged.</summary>
    public IReadOnlyList<ActiveAlertDto> ActiveAlerts => _acknowledgements.Current;

    /// <summary>Acknowledges an active alert and publishes that. False when that alert is not active.</summary>
    public bool AcknowledgeAlert(string deviceId, AlertType type)
    {
        if (!_acknowledgements.Acknowledge(deviceId, type))
        {
            return false;
        }

        Publish(new AlertAcknowledged(deviceId, type));
        return true;
    }

    public Subscription Subscribe()
    {
        // The same idea as the pipeline's own channel: a browser tab that stops reading loses its oldest
        // events, and the pipeline never waits for it.
        var channel = Channel.CreateBounded<string>(new BoundedChannelOptions(ClientCapacity)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
        });
        var id = Guid.NewGuid();
        _clients[id] = channel;

        return new Subscription(channel.Reader, () => _clients.TryRemove(id, out _));
    }

    public void Publish(DashboardEvent dashboardEvent)
    {
        if (dashboardEvent is RunStarted)
        {
            Interlocked.Exchange(ref _dropped, 0);
            _acknowledgements.Clear();
        }

        // Serialized as its own type, not as DashboardEvent, so the properties of the specific event are written.
        var json = JsonSerializer.Serialize(dashboardEvent, dashboardEvent.GetType(), DashboardJson.Options);
        foreach (var client in _clients.Values)
        {
            client.Writer.TryWrite(json);
        }
    }

    public ValueTask OnMessageHandledAsync(MessageHandled handled)
    {
        // The consumer awaits this, so waiting here is what holds it. A pause holds it until the resume.
        TaskCompletionSource? resumed;
        lock (_pauseGate)
        {
            Publish(ToEvent(handled));
            resumed = _resumed;
        }

        if (resumed is not null)
        {
            return new ValueTask(resumed.Task);
        }

        // Otherwise the delay, if there is one, is what makes it slow. The token is read before the
        // delay: if the delay changes in between, the token read here is the one that gets cancelled.
        var delayChanged = Volatile.Read(ref _delayChanged).Token;
        var delay = ConsumerDelayMilliseconds;
        return delay > 0 ? new ValueTask(HoldAsync(delay, delayChanged)) : ValueTask.CompletedTask;
    }

    private async Task HoldAsync(int milliseconds, CancellationToken delayChanged)
    {
        try
        {
            await Task.Delay(TimeSpan.FromMilliseconds(milliseconds), timeProvider, delayChanged);
        }
        catch (OperationCanceledException)
        {
            // The delay was changed while this message was held, so let the consumer carry on.
        }
    }

    public void OnReadingDropped(TelemetryReading reading) =>
        Publish(new ReadingDropped(reading.DeviceId, reading.SequenceNumber, Interlocked.Increment(ref _dropped)));

    public void OnShutdownStep(ShutdownStep step) => Publish(new ShutdownStepEvent(step));

    private MessageHandledEvent ToEvent(MessageHandled handled)
    {
        var (kind, reading, stamp) = handled.Message switch
        {
            TelemetryMessage.Reading r => ("reading", r.Value, r.ReceivedTimestamp),
            TelemetryMessage.Tick t => ("tick", null, t.Timestamp),
            _ => throw new InvalidOperationException($"Unknown message type {handled.Message.GetType().Name}"),
        };

        return new MessageHandledEvent(
            kind,
            reading is null
                ? null
                : new ReadingDto(
                    reading.DeviceId,
                    reading.Timestamp,
                    reading.Pressure,
                    reading.Temperature,
                    reading.Flow,
                    reading.Vibration,
                    reading.MotorCurrent,
                    reading.SequenceNumber),
            // How long the message sat in the channel: from when it was written to now.
            timeProvider.GetElapsedTime(stamp).TotalMilliseconds,
            handled.Alerts.Select(AlertDto.From).ToList(),
            handled.Devices
                .Select(d => new DeviceDto(d.DeviceId, d.HighestSequence, d.QuietFor.TotalSeconds, d.SilenceAlerted))
                .ToList(),
            _acknowledgements.Update(handled.ActiveAlerts),
            handled.ChannelDepth,
            StatsDto.From(handled.Stats));
    }
}

/// <summary>One client's stream of events. Disposing it stops the events.</summary>
public sealed class Subscription : IDisposable
{
    private readonly Action _unsubscribe;

    internal Subscription(ChannelReader<string> reader, Action unsubscribe)
    {
        Reader = reader;
        _unsubscribe = unsubscribe;
    }

    public ChannelReader<string> Reader { get; }

    public void Dispose() => _unsubscribe();
}
