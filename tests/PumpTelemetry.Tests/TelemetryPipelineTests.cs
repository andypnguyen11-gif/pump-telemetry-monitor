using System.Threading.Channels;
using Microsoft.Extensions.Time.Testing;
using PumpTelemetry.Alerts;
using PumpTelemetry.Models;
using PumpTelemetry.Pipeline;

namespace PumpTelemetry.Tests;

public class TelemetryPipelineTests
{
    private static readonly DateTimeOffset Start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private readonly CollectingAlertSink _sink = new();

    private TelemetryPipeline Pipeline(
        int capacity = TelemetryPipeline.DefaultCapacity,
        TimeProvider? clock = null,
        IAlertSink? sink = null,
        IPipelineObserver? observer = null) =>
        new(new AlertDetector(new AlertOptions(), clock ?? TimeProvider.System), sink ?? _sink, capacity, observer);

    private static TelemetryMessage Reading(string deviceId, long sequence, double pressure = 50.0, long receivedTimestamp = 0) =>
        new TelemetryMessage.Reading(
            new TelemetryReading(deviceId, Start.AddSeconds(sequence), pressure, Temperature: 40.0, Flow: 400.0, Vibration: 1.0, MotorCurrent: 42.0, sequence),
            receivedTimestamp);

    private static void Write(TelemetryPipeline pipeline, TelemetryMessage message) =>
        Assert.True(pipeline.Writer.TryWrite(message));

    [Fact]
    public async Task Observer_sees_each_message_with_its_alerts_and_the_device_state()
    {
        var observer = new CollectingObserver();
        var pipeline = Pipeline(observer: observer);

        Write(pipeline, Reading("pump-1", 1, pressure: 150.0));
        Write(pipeline, Reading("pump-1", 2));
        pipeline.Writer.Complete();
        await pipeline.RunAsync().WaitAsync(Timeout);

        Assert.Equal(2, observer.Handled.Count);
        Assert.Equal(AlertType.PressureHigh, Assert.Single(observer.Handled[0].Alerts).Type);
        Assert.Equal(
            [new DeviceSnapshot("pump-1", 1, TimeSpan.Zero, SilenceAlerted: false)],
            observer.Handled[0].Devices);
        Assert.Empty(observer.Handled[1].Alerts);
        Assert.Equal(2, Assert.Single(observer.Handled[1].Devices).HighestSequence);
    }

    [Fact]
    public async Task Observer_sees_which_conditions_are_still_active_after_each_message()
    {
        var observer = new CollectingObserver();
        var pipeline = Pipeline(observer: observer);
        Write(pipeline, Reading("pump-1", 1, pressure: 130.0));
        Write(pipeline, Reading("pump-1", 2));
        pipeline.Writer.Complete();

        await pipeline.RunAsync().WaitAsync(Timeout);

        Assert.Equal(
            [new ActiveAlert("pump-1", AlertType.PressureHigh, AlertSeverity.Critical)],
            observer.Handled[0].ActiveAlerts);
        Assert.Empty(observer.Handled[1].ActiveAlerts);
    }

    [Fact]
    public async Task Observer_sees_ticks()
    {
        var observer = new CollectingObserver();
        var pipeline = Pipeline(observer: observer);

        Write(pipeline, Reading("pump-1", 1));
        Write(pipeline, new TelemetryMessage.Tick(Timestamp: 0));
        pipeline.Writer.Complete();
        await pipeline.RunAsync().WaitAsync(Timeout);

        Assert.IsType<TelemetryMessage.Tick>(observer.Handled[1].Message);
    }

    [Fact]
    public async Task Observer_sees_the_channel_depth_left_behind()
    {
        var observer = new CollectingObserver();
        var pipeline = Pipeline(observer: observer);

        Write(pipeline, Reading("pump-1", 1));
        Write(pipeline, Reading("pump-1", 2));
        Write(pipeline, Reading("pump-1", 3));
        pipeline.Writer.Complete();
        await pipeline.RunAsync().WaitAsync(Timeout);

        Assert.Equal([2, 1, 0], observer.Handled.Select(h => h.ChannelDepth));
    }

    [Fact]
    public async Task Consumer_waits_for_the_observer_before_reading_the_next_message()
    {
        var firstHandled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var observer = new CollectingObserver
        {
            OnHandled = _ =>
            {
                firstHandled.TrySetResult();
                return new ValueTask(release.Task);
            },
        };
        var pipeline = Pipeline(observer: observer);
        Write(pipeline, Reading("pump-1", 1));
        Write(pipeline, Reading("pump-1", 2));

        var consumer = pipeline.RunAsync();
        await firstHandled.Task.WaitAsync(Timeout);
        var handledWhileHeld = observer.Handled.Count;
        release.SetResult();
        pipeline.Writer.Complete();
        await consumer.WaitAsync(Timeout);

        Assert.Equal(1, handledWhileHeld);
        Assert.Equal(2, observer.Handled.Count);
    }

    [Fact]
    public async Task An_observer_that_throws_is_counted_as_a_failed_message_and_the_loop_carries_on()
    {
        var calls = 0;
        var observer = new CollectingObserver
        {
            OnHandled = _ => ++calls == 1 ? throw new InvalidOperationException("observer failed") : ValueTask.CompletedTask,
        };
        var pipeline = Pipeline(observer: observer);

        Write(pipeline, Reading("pump-1", 1));
        Write(pipeline, Reading("pump-1", 2));
        pipeline.Writer.Complete();
        await pipeline.RunAsync().WaitAsync(Timeout);

        Assert.Equal(1, pipeline.Stats.MessagesFailed);
        Assert.Equal(2, pipeline.Stats.ReadingsProcessed);
    }

    [Fact]
    public async Task Observer_is_told_about_each_dropped_reading()
    {
        var observer = new CollectingObserver();
        var pipeline = Pipeline(capacity: 10, observer: observer);

        for (var sequence = 1; sequence <= 25; sequence++)
        {
            Write(pipeline, Reading("pump-1", sequence));
        }

        pipeline.Writer.Complete();
        await pipeline.RunAsync().WaitAsync(Timeout);

        Assert.Equal(Enumerable.Range(1, 15).Select(n => (long)n), observer.Dropped.Select(r => r.SequenceNumber));
    }

    [Fact]
    public async Task Dropped_ticks_are_not_reported()
    {
        var observer = new CollectingObserver();
        var pipeline = Pipeline(capacity: 1, observer: observer);

        Write(pipeline, new TelemetryMessage.Tick(Timestamp: 0));
        Write(pipeline, Reading("pump-1", 1));
        pipeline.Writer.Complete();
        await pipeline.RunAsync().WaitAsync(Timeout);

        Assert.Empty(observer.Dropped);
    }

    [Fact]
    public async Task Parallel_producers_keep_each_devices_order_and_lose_nothing()
    {
        const int producers = 5;
        const int readingsPerProducer = 1_000;
        var pipeline = Pipeline(capacity: producers * readingsPerProducer);
        var consumer = pipeline.RunAsync();

        var producerTasks = Enumerable.Range(1, producers).Select(device => Task.Run(() =>
        {
            for (var sequence = 1; sequence <= readingsPerProducer; sequence++)
            {
                Write(pipeline, Reading($"pump-{device}", sequence));
            }
        }));
        await Task.WhenAll(producerTasks).WaitAsync(Timeout);
        pipeline.Writer.Complete();
        await consumer.WaitAsync(Timeout);

        Assert.Equal(5_000, pipeline.Stats.ReadingsProcessed);
        Assert.Equal(0, pipeline.Stats.ReadingsDropped);
        Assert.Empty(_sink.Alerts);
    }

    [Fact]
    public async Task Full_channel_drops_the_oldest_readings_and_counts_them()
    {
        var pipeline = Pipeline(capacity: 10);

        // Every reading is over the pressure threshold, so each one that is processed leaves an alert behind.
        for (var sequence = 1; sequence <= 25; sequence++)
        {
            Write(pipeline, Reading("pump-1", sequence, pressure: 150.0));
        }

        pipeline.Writer.Complete();
        await pipeline.RunAsync().WaitAsync(Timeout);

        Assert.Equal(15, pipeline.Stats.ReadingsDropped);
        Assert.Equal(10, pipeline.Stats.ReadingsProcessed);
        Assert.Equal(
            Enumerable.Range(16, 10).Select(sequence => Start.AddSeconds(sequence)),
            _sink.Alerts.Select(a => a.Timestamp));
    }

    [Fact]
    public async Task Dropped_ticks_are_not_counted_as_dropped_readings()
    {
        var pipeline = Pipeline(capacity: 2);

        Write(pipeline, new TelemetryMessage.Tick(Timestamp: 0));
        Write(pipeline, new TelemetryMessage.Tick(Timestamp: 0));
        Write(pipeline, new TelemetryMessage.Tick(Timestamp: 0));
        Write(pipeline, Reading("pump-1", 1));
        Write(pipeline, Reading("pump-1", 2));
        pipeline.Writer.Complete();
        await pipeline.RunAsync().WaitAsync(Timeout);

        Assert.Equal(0, pipeline.Stats.ReadingsDropped);
        Assert.Equal(2, pipeline.Stats.ReadingsProcessed);
    }

    [Fact]
    public async Task Readings_still_buffered_when_the_writer_completes_are_all_processed()
    {
        var pipeline = Pipeline();

        for (var sequence = 1; sequence <= 100; sequence++)
        {
            Write(pipeline, Reading("pump-1", sequence));
        }

        pipeline.Writer.Complete();
        await pipeline.RunAsync().WaitAsync(Timeout);

        Assert.Equal(100, pipeline.Stats.ReadingsProcessed);
    }

    [Fact]
    public async Task Tick_after_a_quiet_period_sends_a_DeviceSilent_alert_to_the_sink()
    {
        // The clock is only a source of timestamps here: the reading and the tick are stamped 6 seconds apart.
        var clock = new FakeTimeProvider(Start);
        var pipeline = Pipeline(clock: clock);

        Write(pipeline, Reading("pump-1", 1, receivedTimestamp: clock.GetTimestamp()));
        clock.Advance(TimeSpan.FromSeconds(6));
        Write(pipeline, new TelemetryMessage.Tick(clock.GetTimestamp()));
        pipeline.Writer.Complete();
        await pipeline.RunAsync().WaitAsync(Timeout);

        var alert = Assert.Single(_sink.Alerts);
        Assert.Equal(AlertType.DeviceSilent, alert.Type);
        Assert.Equal("pump-1", alert.DeviceId);
        Assert.Equal(1, pipeline.Stats.AlertsRaised);
    }

    [Fact]
    public async Task A_message_that_fails_is_counted_and_does_not_stop_the_consumer()
    {
        var sink = new FailingOnceSink();
        var pipeline = Pipeline(sink: sink);

        Write(pipeline, Reading("pump-1", 1, pressure: 150.0));
        Write(pipeline, Reading("pump-1", 2, pressure: 150.0));
        pipeline.Writer.Complete();
        await pipeline.RunAsync().WaitAsync(Timeout);

        Assert.Equal(1, pipeline.Stats.MessagesFailed);
        Assert.Equal(2, pipeline.Stats.ReadingsProcessed);
        Assert.Equal(Start.AddSeconds(2), Assert.Single(sink.Alerts).Timestamp);
    }

    [Fact]
    public async Task An_alert_that_cannot_be_written_does_not_lose_the_other_alerts_from_the_same_message()
    {
        var sink = new FailingOnceSink();
        var pipeline = Pipeline(sink: sink);

        // The second reading raises PressureHigh and then OutOfOrder. The sink fails on the first of the two.
        Write(pipeline, Reading("pump-1", 5));
        Write(pipeline, Reading("pump-1", 3, pressure: 150.0));
        pipeline.Writer.Complete();
        await pipeline.RunAsync().WaitAsync(Timeout);

        Assert.Equal(AlertType.OutOfOrder, Assert.Single(sink.Alerts).Type);
        Assert.Equal(1, pipeline.Stats.AlertsRaised);
        Assert.Equal(1, pipeline.Stats.MessagesFailed);
    }

    [Fact]
    public async Task Watchdog_writes_ticks_and_stops_without_throwing_when_cancelled()
    {
        var channel = Channel.CreateUnbounded<TelemetryMessage>();
        using var cts = new CancellationTokenSource();
        var watchdog = new SilenceWatchdog(TimeSpan.FromMilliseconds(10), TimeProvider.System);
        var before = TimeProvider.System.GetTimestamp();

        var run = watchdog.RunAsync(channel.Writer, cts.Token);
        var first = await channel.Reader.ReadAsync().AsTask().WaitAsync(Timeout);
        cts.Cancel();
        await run.WaitAsync(Timeout);

        // The tick is stamped from the real clock, so its exact value is not known in advance.
        var tick = Assert.IsType<TelemetryMessage.Tick>(first);
        Assert.InRange(tick.Timestamp, before, TimeProvider.System.GetTimestamp());
        Assert.True(run.IsCompletedSuccessfully);
    }

    private sealed class FailingOnceSink : IAlertSink
    {
        private bool _failed;

        public List<Alert> Alerts { get; } = [];

        public void Write(Alert alert)
        {
            if (!_failed)
            {
                _failed = true;
                throw new InvalidOperationException("sink failure for the test");
            }

            Alerts.Add(alert);
        }
    }
}
