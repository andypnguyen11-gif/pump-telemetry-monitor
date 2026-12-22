namespace PumpTelemetry.Dashboard.Storage;

/// <summary>
/// Deletes stored rows older than the retention period, once at startup and then every hour. Four pumps
/// write about a million readings a day, so without this the database grows until its disk is full.
/// </summary>
public sealed class RetentionJob(TelemetryStore store, TimeSpan retention, TimeProvider timeProvider) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1), timeProvider);
        try
        {
            do
            {
                try
                {
                    await store.DeleteOlderThanAsync(timeProvider.GetUtcNow() - retention, stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // An unreachable database now does not stop the next attempt an hour from now.
                    Console.Error.WriteLine($"Retention could not delete old rows: {ex.Message}");
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException)
        {
            // The host is stopping.
        }
    }
}
