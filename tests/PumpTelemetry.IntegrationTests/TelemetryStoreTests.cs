using PumpTelemetry.Dashboard.Storage;
using PumpTelemetry.Models;

namespace PumpTelemetry.IntegrationTests;

[Collection(PostgresCollection.Name)]
public class TelemetryStoreTests(PostgresFixture postgres)
{
    private static readonly DateTimeOffset Start = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    private static TelemetryReading Reading(long sequence, string deviceId = "pump-1") =>
        new(deviceId, Start.AddSeconds(sequence), 70.5 + sequence, 40.25, sequence);

    private static Alert PressureAlert(int second, string deviceId = "pump-1") =>
        new(AlertType.PressureHigh, deviceId, Start.AddSeconds(second), "pressure 130.0 psi is above 100.0");

    private async Task<List<TelemetryReading>> StoredReadingsAsync()
    {
        await using var command = postgres.DataSource.CreateCommand(
            "SELECT device_id, recorded_at, pressure, temperature, sequence_number FROM readings ORDER BY device_id, sequence_number");
        await using var reader = await command.ExecuteReaderAsync();

        var readings = new List<TelemetryReading>();
        while (await reader.ReadAsync())
        {
            readings.Add(new TelemetryReading(
                reader.GetString(0),
                reader.GetFieldValue<DateTimeOffset>(1),
                reader.GetDouble(2),
                reader.GetDouble(3),
                reader.GetInt64(4)));
        }

        return readings;
    }

    [Fact]
    public async Task A_batch_is_stored_exactly_as_it_was_written()
    {
        var store = await postgres.EmptyStoreAsync();
        TelemetryReading[] readings = [Reading(1), Reading(2), Reading(1, "pump-2")];

        await store.WriteAsync(readings, [PressureAlert(2)]);

        Assert.Equal(readings, await StoredReadingsAsync());
        Assert.Equal([PressureAlert(2)], await store.RecentAlertsAsync(10));
    }

    [Fact]
    public async Task Writing_the_same_batch_twice_stores_it_once()
    {
        var store = await postgres.EmptyStoreAsync();
        TelemetryReading[] readings = [Reading(1), Reading(2)];
        Alert[] alerts = [PressureAlert(1)];

        await store.WriteAsync(readings, alerts);
        await store.WriteAsync(readings, alerts);

        Assert.Equal(2, await store.CountReadingsAsync());
        Assert.Equal(alerts, await store.RecentAlertsAsync(10));
    }

    [Fact]
    public async Task A_batch_that_overlaps_an_earlier_one_adds_only_the_new_rows()
    {
        var store = await postgres.EmptyStoreAsync();

        await store.WriteAsync([Reading(1), Reading(2)], []);
        await store.WriteAsync([Reading(2), Reading(3)], []);

        Assert.Equal([Reading(1), Reading(2), Reading(3)], await StoredReadingsAsync());
    }

    [Fact]
    public async Task Recent_alerts_come_newest_first_and_stop_at_the_limit()
    {
        var store = await postgres.EmptyStoreAsync();
        await store.WriteAsync([], [PressureAlert(1), PressureAlert(3), PressureAlert(2)]);

        var recent = await store.RecentAlertsAsync(2);

        Assert.Equal([PressureAlert(3), PressureAlert(2)], recent);
    }

    [Fact]
    public async Task Retention_deletes_only_rows_older_than_the_cutoff()
    {
        var store = await postgres.EmptyStoreAsync();
        await store.WriteAsync([Reading(1), Reading(2), Reading(3)], [PressureAlert(1), PressureAlert(3)]);

        // The cutoff is the time of reading 2, so reading 2 itself is kept.
        var deleted = await store.DeleteOlderThanAsync(Start.AddSeconds(2));

        Assert.Equal(2, deleted);
        Assert.Equal([Reading(2), Reading(3)], await StoredReadingsAsync());
        Assert.Equal([PressureAlert(3)], await store.RecentAlertsAsync(10));
    }

    [Fact]
    public async Task A_large_batch_is_stored_in_full()
    {
        var store = await postgres.EmptyStoreAsync();
        var readings = Enumerable.Range(1, 5_000).Select(sequence => Reading(sequence)).ToList();

        await store.WriteAsync(readings, []);

        Assert.Equal(5_000, await store.CountReadingsAsync());
    }
}
