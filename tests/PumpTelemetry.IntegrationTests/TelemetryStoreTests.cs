using PumpTelemetry.Dashboard.Storage;
using PumpTelemetry.Models;

namespace PumpTelemetry.IntegrationTests;

[Collection(PostgresCollection.Name)]
public class TelemetryStoreTests(PostgresFixture postgres)
{
    private static readonly DateTimeOffset Start = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    private static TelemetryReading Reading(long sequence, string deviceId = "pump-1") =>
        new(deviceId, Start.AddSeconds(sequence), 70.5 + sequence, 40.25, 400.5 + sequence, 1.125, 42.75, sequence);

    private static Alert PressureAlert(int second, string deviceId = "pump-1") =>
        new(AlertType.PressureHigh, AlertSeverity.Critical, deviceId, Start.AddSeconds(second), "pressure 130.0 psi is above 100.0");

    private async Task<List<TelemetryReading>> StoredReadingsAsync()
    {
        await using var command = postgres.DataSource.CreateCommand(
            """
            SELECT device_id, recorded_at, pressure, temperature, flow, vibration, motor_current, sequence_number
            FROM readings ORDER BY device_id, sequence_number
            """);
        await using var reader = await command.ExecuteReaderAsync();

        var readings = new List<TelemetryReading>();
        while (await reader.ReadAsync())
        {
            readings.Add(new TelemetryReading(
                reader.GetString(0),
                reader.GetFieldValue<DateTimeOffset>(1),
                reader.GetDouble(2),
                reader.GetDouble(3),
                reader.GetDouble(4),
                reader.GetDouble(5),
                reader.GetDouble(6),
                reader.GetInt64(7)));
        }

        return readings;
    }

    [Fact]
    public async Task A_table_from_before_the_extra_measurements_is_upgraded_in_place()
    {
        await using (var old = postgres.DataSource.CreateCommand(
            """
            DROP TABLE IF EXISTS readings;
            CREATE TABLE readings (
                device_id       text             NOT NULL,
                recorded_at     timestamptz      NOT NULL,
                sequence_number bigint           NOT NULL,
                pressure        double precision NOT NULL,
                temperature     double precision NOT NULL,
                PRIMARY KEY (device_id, recorded_at, sequence_number)
            );
            INSERT INTO readings VALUES ('pump-0', '2026-01-01T12:00:00Z', 1, 70, 40);
            """))
        {
            await old.ExecuteNonQueryAsync();
        }

        var store = new TelemetryStore(postgres.DataSource);
        await store.WriteAsync([Reading(1)], []);

        Assert.Equal(
            [new TelemetryReading("pump-0", Start, 70.0, 40.0, 0.0, 0.0, 0.0, 1), Reading(1)],
            await StoredReadingsAsync());
    }

    [Fact]
    public async Task Alerts_from_before_severity_was_stored_are_given_the_severity_of_their_type()
    {
        await using (var old = postgres.DataSource.CreateCommand(
            """
            DROP TABLE IF EXISTS alerts;
            CREATE TABLE alerts (
                id        bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
                type      text        NOT NULL,
                device_id text        NOT NULL,
                raised_at timestamptz NOT NULL,
                detail    text        NOT NULL,
                UNIQUE (device_id, type, raised_at, detail)
            );
            INSERT INTO alerts (type, device_id, raised_at, detail) VALUES
                ('OutOfOrder', 'pump-0', '2026-01-01T12:00:01Z', 'sequence 5 arrived after 6'),
                ('DeviceSilent', 'pump-0', '2026-01-01T12:00:02Z', 'no reading for 5.6 s');
            """))
        {
            await old.ExecuteNonQueryAsync();
        }

        var store = new TelemetryStore(postgres.DataSource);
        var trend = new Alert(AlertType.TrendWarning, AlertSeverity.Warning, "pump-0", Start.AddSeconds(3), "pressure rising");
        await store.WriteAsync([], [trend]);

        Assert.Equal(
            [
                trend,
                new Alert(AlertType.DeviceSilent, AlertSeverity.Critical, "pump-0", Start.AddSeconds(2), "no reading for 5.6 s"),
                new Alert(AlertType.OutOfOrder, AlertSeverity.Warning, "pump-0", Start.AddSeconds(1), "sequence 5 arrived after 6"),
            ],
            await store.RecentAlertsAsync(10));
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

    [Fact]
    public async Task History_gives_one_point_for_each_stretch_of_time_holding_its_worst_values()
    {
        var store = await postgres.EmptyStoreAsync();

        // Readings at 12:00:01 to 12:00:05, one a second, with pressure and flow rising by one each time.
        await store.WriteAsync([Reading(1), Reading(2), Reading(3), Reading(4), Reading(5)], []);

        var history = await store.HistoryAsync(Start, TimeSpan.FromSeconds(2));

        Assert.Equal(
            [
                new HistoryPoint("pump-1", Start, 71.5, 40.25, 401.5, 1.125),
                new HistoryPoint("pump-1", Start.AddSeconds(2), 73.5, 40.25, 402.5, 1.125),
                new HistoryPoint("pump-1", Start.AddSeconds(4), 75.5, 40.25, 404.5, 1.125),
            ],
            history);
    }

    [Fact]
    public async Task History_keeps_devices_apart_and_leaves_out_what_is_older_than_asked_for()
    {
        var store = await postgres.EmptyStoreAsync();
        await store.WriteAsync([Reading(1), Reading(10), Reading(10, "pump-2")], []);

        var history = await store.HistoryAsync(Start.AddSeconds(10), TimeSpan.FromSeconds(1));

        Assert.Equal(
            [
                new HistoryPoint("pump-1", Start.AddSeconds(10), 80.5, 40.25, 410.5, 1.125),
                new HistoryPoint("pump-2", Start.AddSeconds(10), 80.5, 40.25, 410.5, 1.125),
            ],
            history);
    }

    [Fact]
    public async Task Alerts_since_a_time_are_the_newest_first_up_to_the_limit()
    {
        var store = await postgres.EmptyStoreAsync();
        await store.WriteAsync([], [PressureAlert(1), PressureAlert(2), PressureAlert(3), PressureAlert(4)]);

        var alerts = await store.AlertsSinceAsync(Start.AddSeconds(2), 2);

        Assert.Equal([PressureAlert(4), PressureAlert(3)], alerts);
    }
}
