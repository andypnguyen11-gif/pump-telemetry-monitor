using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using PumpTelemetry.Alerts;
using PumpTelemetry.Dashboard;
using PumpTelemetry.Models;
using PumpTelemetry.Pipeline;

namespace PumpTelemetry.Tests;

public class EventBroadcasterTests
{
    private static readonly DateTimeOffset Start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    // The clock is a source of timestamps here, and it releases the consumer delay. No pipeline runs in these tests.
    private readonly FakeTimeProvider _clock = new(Start);
    private readonly EventBroadcaster _broadcaster;

    public EventBroadcasterTests()
    {
        _broadcaster = new EventBroadcaster(_clock);
    }

    private static TelemetryReading Reading(long sequence = 7) =>
        new("pump-1", Start, Pressure: 130.0, Temperature: 40.0, Flow: 400.0, Vibration: 1.0, MotorCurrent: 42.0, sequence);

    private MessageHandled HandledReading() => new(
        new TelemetryMessage.Reading(Reading(), _clock.GetTimestamp()),
        [new Alert(AlertType.PressureHigh, AlertSeverity.Critical, "pump-1", Start, "pressure 130.0 psi is above 100.0")],
        [new DeviceSnapshot("pump-1", 7, TimeSpan.Zero, SilenceAlerted: false)],
        [new ActiveAlert("pump-1", AlertType.PressureHigh, AlertSeverity.Critical)],
        ChannelDepth: 3,
        new PipelineStats());

    private MessageHandled HandledTick() => new(
        new TelemetryMessage.Tick(_clock.GetTimestamp()),
        [],
        [],
        [],
        ChannelDepth: 0,
        new PipelineStats());

    private static JsonElement ReadOne(Subscription subscription)
    {
        Assert.True(subscription.Reader.TryRead(out var json));
        return JsonDocument.Parse(json).RootElement;
    }

    [Fact]
    public async Task A_handled_reading_becomes_a_message_handled_event()
    {
        using var subscription = _broadcaster.Subscribe();
        var handled = HandledReading();
        _clock.Advance(TimeSpan.FromMilliseconds(250));

        await _broadcaster.OnMessageHandledAsync(handled);

        var json = ReadOne(subscription);
        Assert.Equal("message-handled", json.GetProperty("type").GetString());
        Assert.Equal("reading", json.GetProperty("kind").GetString());
        Assert.Equal(7, json.GetProperty("reading").GetProperty("sequenceNumber").GetInt64());
        Assert.Equal(250, json.GetProperty("waitedMs").GetDouble());
        Assert.Equal("pressureHigh", json.GetProperty("alerts")[0].GetProperty("type").GetString());
        Assert.Equal("critical", json.GetProperty("alerts")[0].GetProperty("severity").GetString());
        Assert.Equal(
            """[{"deviceId":"pump-1","type":"pressureHigh","severity":"critical","acknowledged":false}]""",
            json.GetProperty("activeAlerts").GetRawText());
        Assert.Equal(7, json.GetProperty("devices")[0].GetProperty("highestSequence").GetInt64());
        Assert.Equal(3, json.GetProperty("channelDepth").GetInt32());
    }

    [Fact]
    public async Task An_acknowledged_alert_is_published_and_stays_acknowledged_while_it_is_active()
    {
        using var subscription = _broadcaster.Subscribe();
        await _broadcaster.OnMessageHandledAsync(HandledReading());
        ReadOne(subscription);

        var accepted = _broadcaster.AcknowledgeAlert("pump-1", AlertType.PressureHigh);
        var acknowledged = ReadOne(subscription);
        await _broadcaster.OnMessageHandledAsync(HandledReading());
        var next = ReadOne(subscription);

        Assert.True(accepted);
        Assert.Equal(
            """{"deviceId":"pump-1","alertType":"pressureHigh","type":"alert-acknowledged"}""",
            acknowledged.GetRawText());
        Assert.True(next.GetProperty("activeAlerts")[0].GetProperty("acknowledged").GetBoolean());
        Assert.True(Assert.Single(_broadcaster.ActiveAlerts).Acknowledged);
    }

    [Fact]
    public void Acknowledging_an_alert_that_is_not_active_is_refused_and_publishes_nothing()
    {
        using var subscription = _broadcaster.Subscribe();

        var accepted = _broadcaster.AcknowledgeAlert("pump-1", AlertType.PressureHigh);

        Assert.False(accepted);
        Assert.False(subscription.Reader.TryRead(out _));
    }

    [Fact]
    public async Task A_new_run_starts_with_nothing_active()
    {
        await _broadcaster.OnMessageHandledAsync(HandledReading());

        _broadcaster.Publish(new RunStarted([new DeviceInfo("pump-1", "Intake")], 100.0, 5.0, Capacity: 50, ConsumerDelayMs: 0));

        Assert.Empty(_broadcaster.ActiveAlerts);
    }

    [Fact]
    public async Task A_handled_tick_has_no_reading()
    {
        using var subscription = _broadcaster.Subscribe();

        await _broadcaster.OnMessageHandledAsync(HandledTick());

        var json = ReadOne(subscription);
        Assert.Equal("tick", json.GetProperty("kind").GetString());
        Assert.Equal(JsonValueKind.Null, json.GetProperty("reading").ValueKind);
    }

    [Fact]
    public void A_dropped_reading_is_counted_from_one()
    {
        using var subscription = _broadcaster.Subscribe();

        _broadcaster.OnReadingDropped(Reading(1));
        _broadcaster.OnReadingDropped(Reading(2));

        Assert.Equal(1, ReadOne(subscription).GetProperty("droppedTotal").GetInt64());
        Assert.Equal(2, ReadOne(subscription).GetProperty("droppedTotal").GetInt64());
    }

    [Fact]
    public void Run_started_resets_the_dropped_count()
    {
        _broadcaster.OnReadingDropped(Reading(1));
        _broadcaster.Publish(new RunStarted([new DeviceInfo("pump-1", "Intake")], 100.0, 5.0, Capacity: 50, ConsumerDelayMs: 0));
        using var subscription = _broadcaster.Subscribe();

        _broadcaster.OnReadingDropped(Reading(2));

        Assert.Equal(1, ReadOne(subscription).GetProperty("droppedTotal").GetInt64());
    }

    [Fact]
    public void A_shutdown_step_is_published_by_name()
    {
        using var subscription = _broadcaster.Subscribe();

        _broadcaster.OnShutdownStep(ShutdownStep.WriterCompleted);

        var json = ReadOne(subscription);
        Assert.Equal("shutdown-step", json.GetProperty("type").GetString());
        Assert.Equal("writerCompleted", json.GetProperty("step").GetString());
    }

    [Fact]
    public void Every_subscriber_receives_each_event()
    {
        using var first = _broadcaster.Subscribe();
        using var second = _broadcaster.Subscribe();

        _broadcaster.Publish(new ConsumerDelayChanged(300));

        Assert.Equal(300, ReadOne(first).GetProperty("milliseconds").GetInt32());
        Assert.Equal(300, ReadOne(second).GetProperty("milliseconds").GetInt32());
    }

    [Fact]
    public void A_disposed_subscription_receives_nothing_more()
    {
        var subscription = _broadcaster.Subscribe();
        subscription.Dispose();

        _broadcaster.Publish(new ConsumerDelayChanged(300));

        Assert.False(subscription.Reader.TryRead(out _));
    }

    [Fact]
    public void A_client_that_never_reads_does_not_block_publishing()
    {
        using var subscription = _broadcaster.Subscribe();

        for (var index = 0; index < EventBroadcaster.ClientCapacity + 10; index++)
        {
            _broadcaster.Publish(new ConsumerDelayChanged(index));
        }

        Assert.Equal(EventBroadcaster.ClientCapacity, subscription.Reader.Count);
        Assert.Equal(10, ReadOne(subscription).GetProperty("milliseconds").GetInt32());
    }

    [Fact]
    public async Task The_consumer_delay_holds_the_handled_callback()
    {
        _broadcaster.ConsumerDelayMilliseconds = 200;

        var held = _broadcaster.OnMessageHandledAsync(HandledTick()).AsTask();
        var completedBeforeTheDelay = held.IsCompleted;
        _clock.Advance(TimeSpan.FromMilliseconds(200));
        await held.WaitAsync(Timeout);

        Assert.False(completedBeforeTheDelay);
    }

    [Fact]
    public async Task Changing_the_delay_releases_a_callback_that_is_being_held()
    {
        _broadcaster.ConsumerDelayMilliseconds = 2000;
        var held = _broadcaster.OnMessageHandledAsync(HandledTick()).AsTask();
        var completedBeforeTheChange = held.IsCompleted;

        _broadcaster.ConsumerDelayMilliseconds = 0;
        await held.WaitAsync(Timeout);

        Assert.False(completedBeforeTheChange);
    }

    [Fact]
    public void No_delay_completes_straight_away()
    {
        Assert.True(_broadcaster.OnMessageHandledAsync(HandledTick()).IsCompletedSuccessfully);
    }

    [Fact]
    public async Task Pausing_holds_the_handled_callback_until_resumed()
    {
        _broadcaster.SetConsumerPaused(true);
        var held = _broadcaster.OnMessageHandledAsync(HandledTick()).AsTask();
        var completedBeforeTheResume = held.IsCompleted;

        _broadcaster.SetConsumerPaused(false);
        await held.WaitAsync(Timeout);

        Assert.False(completedBeforeTheResume);
    }

    [Fact]
    public async Task A_pause_outlasts_the_consumer_delay()
    {
        _broadcaster.ConsumerDelayMilliseconds = 200;
        _broadcaster.SetConsumerPaused(true);
        var held = _broadcaster.OnMessageHandledAsync(HandledTick()).AsTask();

        _clock.Advance(TimeSpan.FromMilliseconds(200));
        var completedAfterTheDelay = held.IsCompleted;
        _broadcaster.SetConsumerPaused(false);
        await held.WaitAsync(Timeout);

        Assert.False(completedAfterTheDelay);
    }

    [Fact]
    public void The_message_a_paused_consumer_is_held_on_is_published_between_the_pause_and_the_resume()
    {
        using var subscription = _broadcaster.Subscribe();
        _broadcaster.SetConsumerPaused(true);

        _ = _broadcaster.OnMessageHandledAsync(HandledTick());
        _broadcaster.SetConsumerPaused(false);

        Assert.Equal(
            ["consumer-pause-changed", "message-handled", "consumer-pause-changed"],
            new[] { ReadOne(subscription), ReadOne(subscription), ReadOne(subscription) }
                .Select(json => json.GetProperty("type").GetString()));
    }

    [Fact]
    public void Pausing_a_paused_consumer_changes_nothing()
    {
        _broadcaster.SetConsumerPaused(true);
        using var subscription = _broadcaster.Subscribe();

        var changed = _broadcaster.SetConsumerPaused(true);

        Assert.False(changed);
        Assert.False(subscription.Reader.TryRead(out _));
    }

    [Fact]
    public void After_a_resume_the_callback_completes_straight_away()
    {
        _broadcaster.SetConsumerPaused(true);
        _broadcaster.SetConsumerPaused(false);

        Assert.True(_broadcaster.OnMessageHandledAsync(HandledTick()).IsCompletedSuccessfully);
    }
}
