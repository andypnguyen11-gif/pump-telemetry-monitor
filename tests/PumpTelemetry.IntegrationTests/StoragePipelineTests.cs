using Npgsql;
using PumpTelemetry.Alerts;
using PumpTelemetry.Dashboard.Storage;
using PumpTelemetry.Models;
using PumpTelemetry.Pipeline;

namespace PumpTelemetry.IntegrationTests;

[Collection(PostgresCollection.Name)]
public class StoragePipelineTests(PostgresFixture postgres)
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);
    private static readonly DateTimeOffset Start = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly StorageWriterOptions NoWaiting = new() { Linger = TimeSpan.Zero, RetryDelay = TimeSpan.Zero };

    private sealed class NoSink : IAlertSink
    {
        public void Write(Alert alert)
        {
        }
    }

    /// <summary>Sends the readings through the real pipeline with <paramref name="writer"/> watching, and waits for both to finish.</summary>
    private static async Task RunPipelineAsync(StorageWriter writer, IEnumerable<TelemetryReading> readings)
    {
        var pipeline = new TelemetryPipeline(new AlertDetector(new AlertOptions(), TimeProvider.System), new NoSink(), observer: writer);
        var consumer = pipeline.RunAsync();
        var writing = writer.RunAsync();

        long stamp = 0;
        foreach (var reading in readings)
        {
            await pipeline.Writer.WriteAsync(new TelemetryMessage.Reading(reading, ++stamp));
        }

        pipeline.Writer.Complete();
        await consumer.WaitAsync(Timeout);
        writer.Complete();
        await writing.WaitAsync(Timeout);
    }

    [Fact]
    public async Task Readings_and_the_alerts_they_raise_reach_the_database()
    {
        var store = await postgres.EmptyStoreAsync();
        var writer = new StorageWriter(store.WriteAsync, TimeProvider.System, NoWaiting);

        await RunPipelineAsync(writer,
        [
            new TelemetryReading("pump-1", Start.AddSeconds(1), 70.0, 40.0, 400.0, 1.0, 42.0, 1),
            new TelemetryReading("pump-1", Start.AddSeconds(2), 130.0, 40.0, 400.0, 1.0, 42.0, 2),
            new TelemetryReading("pump-1", Start.AddSeconds(3), 71.0, 40.0, 400.0, 1.0, 42.0, 3),
        ]);

        Assert.Equal(3, await store.CountReadingsAsync());
        Assert.Equal(
            [new Alert(AlertType.PressureHigh, AlertSeverity.Critical, "pump-1", Start.AddSeconds(2), "pressure 130.0 psi is above 100.0")],
            await store.RecentAlertsAsync(10));
        Assert.Equal(new StorageStats(3, 1, 0, 0, null), writer.Stats);
    }

    [Fact]
    public async Task An_unreachable_database_costs_the_rows_but_not_the_pipeline()
    {
        // Nothing listens on port 1, so every write fails the way it would with the database down.
        await using var unreachable = NpgsqlDataSource.Create("Host=127.0.0.1;Port=1;Username=nobody;Timeout=1");
        var store = new TelemetryStore(unreachable);
        var writer = new StorageWriter(store.WriteAsync, TimeProvider.System, NoWaiting);

        await RunPipelineAsync(writer,
        [
            new TelemetryReading("pump-1", Start.AddSeconds(1), 70.0, 40.0, 400.0, 1.0, 42.0, 1),
            new TelemetryReading("pump-1", Start.AddSeconds(2), 71.0, 40.0, 400.0, 1.0, 42.0, 2),
        ]);

        var stats = writer.Stats;
        Assert.Equal(0, stats.ReadingsWritten);
        Assert.Equal(2, stats.RowsDropped);
        Assert.NotNull(stats.LastError);
    }
}
