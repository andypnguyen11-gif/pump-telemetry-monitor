using Npgsql;
using NpgsqlTypes;
using PumpTelemetry.Models;

namespace PumpTelemetry.Dashboard.Storage;

/// <summary>
/// The Postgres tables for readings and alerts, and the few statements the host runs against them.
/// Every write is safe to repeat: a row that is already stored is skipped, so a batch can be retried.
/// </summary>
public sealed class TelemetryStore(NpgsqlDataSource dataSource)
{
    // A reading is identified by what the device said about it, so the same reading delivered twice is one row.
    // The BRIN index is small and suits a table that only ever grows in time order; retention deletes by it.
    private const string Schema = """
        CREATE TABLE IF NOT EXISTS readings (
            device_id       text             NOT NULL,
            recorded_at     timestamptz      NOT NULL,
            sequence_number bigint           NOT NULL,
            pressure        double precision NOT NULL,
            temperature     double precision NOT NULL,
            PRIMARY KEY (device_id, recorded_at, sequence_number)
        );
        CREATE INDEX IF NOT EXISTS readings_recorded_at_idx ON readings USING brin (recorded_at);

        -- Added after the first release. A table created before then gains them here, and its old rows read as zero.
        ALTER TABLE readings ADD COLUMN IF NOT EXISTS flow double precision NOT NULL DEFAULT 0;
        ALTER TABLE readings ADD COLUMN IF NOT EXISTS vibration double precision NOT NULL DEFAULT 0;
        ALTER TABLE readings ADD COLUMN IF NOT EXISTS motor_current double precision NOT NULL DEFAULT 0;

        CREATE TABLE IF NOT EXISTS alerts (
            id        bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
            type      text        NOT NULL,
            device_id text        NOT NULL,
            raised_at timestamptz NOT NULL,
            detail    text        NOT NULL,
            UNIQUE (device_id, type, raised_at, detail)
        );
        CREATE INDEX IF NOT EXISTS alerts_raised_at_idx ON alerts (raised_at DESC);

        -- Also added later. Alerts stored before then were of three types, whose severity is known.
        ALTER TABLE alerts ADD COLUMN IF NOT EXISTS severity text;
        UPDATE alerts SET severity = CASE WHEN type = 'OutOfOrder' THEN 'Warning' ELSE 'Critical' END WHERE severity IS NULL;
        ALTER TABLE alerts ALTER COLUMN severity SET NOT NULL;
        """;

    // Named in every statement that moves readings, so none of them depends on the order of the table's columns.
    private const string ReadingColumns =
        "device_id, recorded_at, sequence_number, pressure, temperature, flow, vibration, motor_current";

    // The tables are created by whichever call comes first, and not at startup, so the host can start
    // before its database does. The semaphore keeps two first calls from creating them at the same time.
    private readonly SemaphoreSlim _schemaGate = new(1, 1);
    private bool _schemaReady;

    public async Task EnsureSchemaAsync(CancellationToken cancellationToken = default)
    {
        if (Volatile.Read(ref _schemaReady))
        {
            return;
        }

        await _schemaGate.WaitAsync(cancellationToken);
        try
        {
            if (!_schemaReady)
            {
                await using var command = dataSource.CreateCommand(Schema);
                await command.ExecuteNonQueryAsync(cancellationToken);
                Volatile.Write(ref _schemaReady, true);
            }
        }
        finally
        {
            _schemaGate.Release();
        }
    }

    /// <summary>Stores one batch in one transaction: all of it is stored, or none of it.</summary>
    public async Task WriteAsync(
        IReadOnlyList<TelemetryReading> readings,
        IReadOnlyList<Alert> alerts,
        CancellationToken cancellationToken = default)
    {
        await EnsureSchemaAsync(cancellationToken);
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        if (readings.Count > 0)
        {
            await CopyReadingsAsync(connection, transaction, readings, cancellationToken);
        }

        if (alerts.Count > 0)
        {
            await InsertAlertsAsync(connection, transaction, alerts, cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
    }

    /// <summary>The newest alerts, newest first.</summary>
    public async Task<IReadOnlyList<Alert>> RecentAlertsAsync(int limit, CancellationToken cancellationToken = default)
    {
        await EnsureSchemaAsync(cancellationToken);
        await using var command = dataSource.CreateCommand(
            "SELECT type, severity, device_id, raised_at, detail FROM alerts ORDER BY raised_at DESC, id DESC LIMIT $1");
        command.Parameters.AddWithValue(limit);
        return await ReadAlertsAsync(command, cancellationToken);
    }

    /// <summary>
    /// The readings since <paramref name="since"/>, one point per device for each stretch of
    /// <paramref name="bucket"/>, oldest first. A point holds the worst value of its stretch: the highest
    /// pressure, temperature, and vibration and the lowest flow, so a short spike is never averaged away.
    /// </summary>
    public async Task<IReadOnlyList<HistoryPoint>> HistoryAsync(
        DateTimeOffset since,
        TimeSpan bucket,
        CancellationToken cancellationToken = default)
    {
        await EnsureSchemaAsync(cancellationToken);
        await using var command = dataSource.CreateCommand(
            """
            SELECT device_id, date_bin($1, recorded_at, TIMESTAMPTZ '2000-01-01') AS bucket,
                   max(pressure), max(temperature), min(flow), max(vibration)
            FROM readings
            WHERE recorded_at >= $2
            GROUP BY device_id, bucket
            ORDER BY device_id, bucket
            """);
        command.Parameters.AddWithValue(bucket);
        command.Parameters.AddWithValue(since.ToUniversalTime());

        var points = new List<HistoryPoint>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            points.Add(new HistoryPoint(
                reader.GetString(0),
                reader.GetFieldValue<DateTimeOffset>(1),
                reader.GetDouble(2),
                reader.GetDouble(3),
                reader.GetDouble(4),
                reader.GetDouble(5)));
        }

        return points;
    }

    /// <summary>The alerts raised since <paramref name="since"/>, newest first, at most <paramref name="limit"/> of them.</summary>
    public async Task<IReadOnlyList<Alert>> AlertsSinceAsync(
        DateTimeOffset since,
        int limit,
        CancellationToken cancellationToken = default)
    {
        await EnsureSchemaAsync(cancellationToken);
        await using var command = dataSource.CreateCommand(
            """
            SELECT type, severity, device_id, raised_at, detail FROM alerts
            WHERE raised_at >= $1 ORDER BY raised_at DESC, id DESC LIMIT $2
            """);
        command.Parameters.AddWithValue(since.ToUniversalTime());
        command.Parameters.AddWithValue(limit);
        return await ReadAlertsAsync(command, cancellationToken);
    }

    /// <summary>Deletes readings and alerts recorded before <paramref name="cutoff"/> and returns how many rows went.</summary>
    public async Task<long> DeleteOlderThanAsync(DateTimeOffset cutoff, CancellationToken cancellationToken = default)
    {
        await EnsureSchemaAsync(cancellationToken);
        await using var batch = dataSource.CreateBatch();
        foreach (var sql in (string[])["DELETE FROM readings WHERE recorded_at < $1", "DELETE FROM alerts WHERE raised_at < $1"])
        {
            var command = new NpgsqlBatchCommand(sql);
            command.Parameters.AddWithValue(cutoff.ToUniversalTime());
            batch.BatchCommands.Add(command);
        }

        return await batch.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<long> CountReadingsAsync(CancellationToken cancellationToken = default)
    {
        await EnsureSchemaAsync(cancellationToken);
        await using var command = dataSource.CreateCommand("SELECT count(*) FROM readings");
        return (long)(await command.ExecuteScalarAsync(cancellationToken))!;
    }

    private static async Task<IReadOnlyList<Alert>> ReadAlertsAsync(NpgsqlCommand command, CancellationToken cancellationToken)
    {
        var alerts = new List<Alert>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            alerts.Add(new Alert(
                Enum.Parse<AlertType>(reader.GetString(0)),
                Enum.Parse<AlertSeverity>(reader.GetString(1)),
                reader.GetString(2),
                reader.GetFieldValue<DateTimeOffset>(3),
                reader.GetString(4)));
        }

        return alerts;
    }

    // COPY is the fastest way into Postgres, but it cannot skip rows that already exist. So the batch is
    // copied into a temporary table with no keys, and moved from there with ON CONFLICT DO NOTHING.
    private static async Task CopyReadingsAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        IReadOnlyList<TelemetryReading> readings,
        CancellationToken cancellationToken)
    {
        await using (var create = new NpgsqlCommand(
            "CREATE TEMP TABLE readings_staging (LIKE readings) ON COMMIT DROP", connection, transaction))
        {
            await create.ExecuteNonQueryAsync(cancellationToken);
        }

        await using (var importer = await connection.BeginBinaryImportAsync(
            $"COPY readings_staging ({ReadingColumns}) FROM STDIN (FORMAT BINARY)",
            cancellationToken))
        {
            foreach (var reading in readings)
            {
                await importer.StartRowAsync(cancellationToken);
                await importer.WriteAsync(reading.DeviceId, NpgsqlDbType.Text, cancellationToken);
                await importer.WriteAsync(reading.Timestamp.ToUniversalTime(), NpgsqlDbType.TimestampTz, cancellationToken);
                await importer.WriteAsync(reading.SequenceNumber, NpgsqlDbType.Bigint, cancellationToken);
                await importer.WriteAsync(reading.Pressure, NpgsqlDbType.Double, cancellationToken);
                await importer.WriteAsync(reading.Temperature, NpgsqlDbType.Double, cancellationToken);
                await importer.WriteAsync(reading.Flow, NpgsqlDbType.Double, cancellationToken);
                await importer.WriteAsync(reading.Vibration, NpgsqlDbType.Double, cancellationToken);
                await importer.WriteAsync(reading.MotorCurrent, NpgsqlDbType.Double, cancellationToken);
            }

            await importer.CompleteAsync(cancellationToken);
        }

        await using var move = new NpgsqlCommand(
            $"INSERT INTO readings ({ReadingColumns}) SELECT {ReadingColumns} FROM readings_staging ON CONFLICT DO NOTHING",
            connection,
            transaction);
        await move.ExecuteNonQueryAsync(cancellationToken);
    }

    // Alerts are few, so they go in as one statement fed by five arrays, one per column.
    private static async Task InsertAlertsAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        IReadOnlyList<Alert> alerts,
        CancellationToken cancellationToken)
    {
        await using var insert = new NpgsqlCommand(
            """
            INSERT INTO alerts (type, severity, device_id, raised_at, detail)
            SELECT * FROM unnest($1::text[], $2::text[], $3::text[], $4::timestamptz[], $5::text[])
            ON CONFLICT DO NOTHING
            """,
            connection,
            transaction);
        insert.Parameters.AddWithValue(alerts.Select(a => a.Type.ToString()).ToArray());
        insert.Parameters.AddWithValue(alerts.Select(a => a.Severity.ToString()).ToArray());
        insert.Parameters.AddWithValue(alerts.Select(a => a.DeviceId).ToArray());
        insert.Parameters.AddWithValue(alerts.Select(a => a.Timestamp.ToUniversalTime()).ToArray());
        insert.Parameters.AddWithValue(alerts.Select(a => a.Detail).ToArray());
        await insert.ExecuteNonQueryAsync(cancellationToken);
    }
}
