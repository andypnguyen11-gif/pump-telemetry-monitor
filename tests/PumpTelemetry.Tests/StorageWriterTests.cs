using PumpTelemetry.Alerts;
using PumpTelemetry.Dashboard.Storage;
using PumpTelemetry.Models;
using PumpTelemetry.Pipeline;

namespace PumpTelemetry.Tests;

public class StorageWriterTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
    private static readonly DateTimeOffset Start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    // No lingering and no pause between attempts, so nothing in these tests waits on a clock.
    private static readonly StorageWriterOptions NoWaiting = new() { Linger = TimeSpan.Zero, RetryDelay = TimeSpan.Zero };

    private readonly List<(int Readings, int Alerts)> _batches = [];

    private Task Record(IReadOnlyList<TelemetryReading> readings, IReadOnlyList<Alert> alerts, CancellationToken cancellationToken)
    {
        _batches.Add((readings.Count, alerts.Count));
        return Task.CompletedTask;
    }

    private static TelemetryReading Reading(long sequence) => new("pump-1", Start.AddSeconds(sequence), 70.0, 40.0, 400.0, 1.0, 42.0, sequence);

    private static MessageHandled Handled(long sequence, params Alert[] alerts) => new(
        new TelemetryMessage.Reading(Reading(sequence), sequence),
        alerts,
        [],
        [],
        0,
        new PipelineStats());

    private static Alert PressureAlert(long sequence) =>
        new(AlertType.PressureHigh, AlertSeverity.Critical, "pump-1", Start.AddSeconds(sequence), "pressure 130.0 psi is above 100.0");

    [Fact]
    public async Task Rows_that_gathered_are_written_as_one_batch()
    {
        var writer = new StorageWriter(Record, TimeProvider.System, NoWaiting);
        await writer.OnMessageHandledAsync(Handled(1));
        await writer.OnMessageHandledAsync(Handled(2, PressureAlert(2)));
        await writer.OnMessageHandledAsync(Handled(3));
        writer.Complete();

        await writer.RunAsync().WaitAsync(Timeout);

        Assert.Equal([(3, 1)], _batches);
        Assert.Equal(new StorageStats(3, 1, 0, 0, null), writer.Stats);
    }

    [Fact]
    public async Task A_batch_is_never_larger_than_the_limit()
    {
        var writer = new StorageWriter(Record, TimeProvider.System, NoWaiting with { MaxBatchSize = 2 });
        for (var sequence = 1; sequence <= 5; sequence++)
        {
            await writer.OnMessageHandledAsync(Handled(sequence));
        }

        writer.Complete();
        await writer.RunAsync().WaitAsync(Timeout);

        Assert.Equal([(2, 0), (2, 0), (1, 0)], _batches);
    }

    [Fact]
    public async Task A_full_batch_is_written_at_once_without_lingering()
    {
        // An hour's linger would hold this test up until its timeout if the writer lingered at all.
        var twoBatches = new TaskCompletionSource();
        using var abandon = new CancellationTokenSource();
        var writer = new StorageWriter(
            async (readings, alerts, cancellationToken) =>
            {
                await Record(readings, alerts, cancellationToken);
                if (_batches.Count == 2)
                {
                    twoBatches.SetResult();
                }
            },
            TimeProvider.System,
            new StorageWriterOptions { MaxBatchSize = 2, Linger = TimeSpan.FromHours(1), RetryDelay = TimeSpan.Zero });
        for (var sequence = 1; sequence <= 4; sequence++)
        {
            await writer.OnMessageHandledAsync(Handled(sequence));
        }

        var loop = writer.RunAsync(abandon.Token);
        await twoBatches.Task.WaitAsync(Timeout);
        await abandon.CancelAsync();
        await loop.WaitAsync(Timeout);

        Assert.Equal([(2, 0), (2, 0)], _batches);
    }

    [Fact]
    public async Task A_tick_stores_only_the_alerts_it_raised()
    {
        var silent = new Alert(AlertType.DeviceSilent, AlertSeverity.Critical, "pump-1", Start, "no reading for 5.6 s");
        var writer = new StorageWriter(Record, TimeProvider.System, NoWaiting);
        await writer.OnMessageHandledAsync(new MessageHandled(new TelemetryMessage.Tick(1), [silent], [], [], 0, new PipelineStats()));
        writer.Complete();

        await writer.RunAsync().WaitAsync(Timeout);

        Assert.Equal([(0, 1)], _batches);
    }

    [Fact]
    public async Task A_write_that_fails_is_tried_again_with_the_same_batch()
    {
        var calls = 0;
        var writer = new StorageWriter(
            (readings, alerts, cancellationToken) =>
                ++calls == 1 ? throw new InvalidOperationException("connection refused") : Record(readings, alerts, cancellationToken),
            TimeProvider.System,
            NoWaiting);
        await writer.OnMessageHandledAsync(Handled(1));
        await writer.OnMessageHandledAsync(Handled(2));
        writer.Complete();

        await writer.RunAsync().WaitAsync(Timeout);

        Assert.Equal([(2, 0)], _batches);
        Assert.Equal(new StorageStats(2, 0, 0, 1, null), writer.Stats);
    }

    [Fact]
    public async Task A_batch_that_keeps_failing_is_dropped_and_counted()
    {
        var calls = 0;
        var writer = new StorageWriter(
            (_, _, _) =>
            {
                calls++;
                throw new InvalidOperationException("connection refused");
            },
            TimeProvider.System,
            NoWaiting);
        await writer.OnMessageHandledAsync(Handled(1, PressureAlert(1)));
        writer.Complete();

        await writer.RunAsync().WaitAsync(Timeout);

        Assert.Equal(3, calls);
        Assert.Equal(new StorageStats(0, 0, 2, 3, "connection refused"), writer.Stats);
    }

    [Fact]
    public async Task A_full_queue_drops_its_oldest_rows_and_never_makes_the_consumer_wait()
    {
        var writer = new StorageWriter(Record, TimeProvider.System, NoWaiting with { QueueCapacity = 3 });

        // Nothing is reading the queue yet, which is what an unreachable database looks like to the consumer.
        for (var sequence = 1; sequence <= 5; sequence++)
        {
            Assert.True(writer.OnMessageHandledAsync(Handled(sequence)).IsCompletedSuccessfully);
        }

        writer.Complete();
        await writer.RunAsync().WaitAsync(Timeout);

        Assert.Equal([(3, 0)], _batches);
        Assert.Equal(new StorageStats(3, 0, 2, 0, null), writer.Stats);
    }

    [Fact]
    public async Task Cancelling_abandons_what_is_waiting()
    {
        using var abandon = new CancellationTokenSource();
        var writing = new TaskCompletionSource();
        var writer = new StorageWriter(
            async (_, _, cancellationToken) =>
            {
                writing.SetResult();
                await Task.Delay(System.Threading.Timeout.Infinite, cancellationToken);
            },
            TimeProvider.System,
            NoWaiting);
        await writer.OnMessageHandledAsync(Handled(1));

        var loop = writer.RunAsync(abandon.Token);
        await writing.Task.WaitAsync(Timeout);
        await abandon.CancelAsync();
        await loop.WaitAsync(Timeout);

        Assert.Equal(new StorageStats(0, 0, 0, 0, null), writer.Stats);
    }
}
