namespace PumpTelemetry.Dashboard.Storage;

/// <summary>The store and its writer, or two nulls when the host runs without a database.</summary>
public sealed record StorageFeature(TelemetryStore? Store, StorageWriter? Writer);

/// <summary>What GET /api/storage answers. Enabled is false when the host has no database.</summary>
public sealed record StorageDto(
    bool Enabled,
    long ReadingsWritten,
    long AlertsWritten,
    long RowsDropped,
    long FailedWrites,
    string? LastError)
{
    public static StorageDto From(StorageStats? stats) => stats is null
        ? new StorageDto(false, 0, 0, 0, 0, null)
        : new StorageDto(true, stats.ReadingsWritten, stats.AlertsWritten, stats.RowsDropped, stats.FailedWrites, stats.LastError);
}
