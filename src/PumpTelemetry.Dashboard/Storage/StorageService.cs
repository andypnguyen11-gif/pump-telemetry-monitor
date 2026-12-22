namespace PumpTelemetry.Dashboard.Storage;

/// <summary>
/// Runs the storage writer's loop for as long as the host is up. When the host stops, the pipeline has
/// already drained, so this stores what is still waiting, for as long as the host is willing to wait.
/// </summary>
public sealed class StorageService(StorageWriter writer) : IHostedService
{
    private readonly CancellationTokenSource _abandon = new();
    private Task _loop = Task.CompletedTask;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _loop = writer.RunAsync(_abandon.Token);
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        writer.Complete();
        try
        {
            await _loop.WaitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // The host's patience ran out, most likely because the database is unreachable.
            await _abandon.CancelAsync();
        }
    }
}
