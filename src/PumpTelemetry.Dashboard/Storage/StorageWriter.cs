using System.Threading.Channels;
using PumpTelemetry.Models;
using PumpTelemetry.Pipeline;

namespace PumpTelemetry.Dashboard.Storage;

/// <summary>How a batch reaches the database. A delegate, so the tests can stand in for the database.</summary>
public delegate Task WriteBatch(
    IReadOnlyList<TelemetryReading> readings,
    IReadOnlyList<Alert> alerts,
    CancellationToken cancellationToken);

public sealed record StorageWriterOptions
{
    /// <summary>Rows that may wait for the database. Beyond this the oldest waiting row is dropped.</summary>
    public int QueueCapacity { get; init; } = 50_000;

    public int MaxBatchSize { get; init; } = 5_000;

    /// <summary>
    /// How long to let rows gather before a write, so a quiet system still writes in batches. It is
    /// skipped when a full batch is already waiting.
    /// </summary>
    public TimeSpan Linger { get; init; } = TimeSpan.FromMilliseconds(500);

    /// <summary>How many times one batch is tried before it is given up on.</summary>
    public int Attempts { get; init; } = 3;

    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromSeconds(1);
}

/// <summary>A snapshot of what the writer has done so far.</summary>
public sealed record StorageStats(long ReadingsWritten, long AlertsWritten, long RowsDropped, long FailedWrites, string? LastError);

/// <summary>
/// Sits between the consumer and the database. The consumer hands each handled message over and carries
/// on at once; a separate loop writes what has gathered, in batches. This is the pipeline's own idea
/// applied a second time: a bounded queue that drops the oldest row when it is full, so a slow or
/// unreachable database costs stored history but never slows the consumer or holds back an alert.
/// </summary>
public sealed class StorageWriter : IPipelineObserver
{
    private readonly Channel<object> _queue;
    private readonly WriteBatch _write;
    private readonly StorageWriterOptions _options;
    private readonly TimeProvider _timeProvider;

    // Written by the write loop and the queue's drop callback, read by web requests.
    private long _readingsWritten;
    private long _alertsWritten;
    private long _rowsDropped;
    private long _failedWrites;
    private string? _lastError;

    public StorageWriter(WriteBatch write, TimeProvider timeProvider, StorageWriterOptions? options = null)
    {
        _write = write;
        _timeProvider = timeProvider;
        _options = options ?? new StorageWriterOptions();
        _queue = Channel.CreateBounded<object>(
            new BoundedChannelOptions(_options.QueueCapacity)
            {
                FullMode = BoundedChannelFullMode.DropOldest,
                SingleReader = true,
            },
            _ => Interlocked.Increment(ref _rowsDropped));
    }

    public StorageStats Stats => new(
        Interlocked.Read(ref _readingsWritten),
        Interlocked.Read(ref _alertsWritten),
        Interlocked.Read(ref _rowsDropped),
        Interlocked.Read(ref _failedWrites),
        Volatile.Read(ref _lastError));

    public ValueTask OnMessageHandledAsync(MessageHandled handled)
    {
        // TryWrite never waits. With DropOldest it also never fails while the queue is open.
        if (handled.Message is TelemetryMessage.Reading reading)
        {
            _queue.Writer.TryWrite(reading.Value);
        }

        foreach (var alert in handled.Alerts)
        {
            _queue.Writer.TryWrite(alert);
        }

        return ValueTask.CompletedTask;
    }

    // A reading the channel dropped never reached the consumer, so there is nothing to store.
    public void OnReadingDropped(TelemetryReading reading)
    {
    }

    public void OnShutdownStep(ShutdownStep step)
    {
    }

    /// <summary>No more rows will arrive. The write loop stores what is waiting and then ends.</summary>
    public void Complete() => _queue.Writer.TryComplete();

    /// <summary>
    /// Writes batches until <see cref="Complete"/> is called and the queue is empty. Cancelling
    /// <paramref name="cancellationToken"/> abandons whatever is still waiting.
    /// </summary>
    public async Task RunAsync(CancellationToken cancellationToken = default)
    {
        var readings = new List<TelemetryReading>();
        var alerts = new List<Alert>();
        try
        {
            while (await _queue.Reader.WaitToReadAsync(cancellationToken))
            {
                // Lingering is for a quiet system, where it turns many tiny writes into a few larger ones.
                // With a full batch already waiting it would only cap how fast rows can be stored.
                if (_options.Linger > TimeSpan.Zero &&
                    _queue.Reader.Count < _options.MaxBatchSize &&
                    !_queue.Reader.Completion.IsCompleted)
                {
                    await Task.Delay(_options.Linger, _timeProvider, cancellationToken);
                }

                readings.Clear();
                alerts.Clear();
                while (readings.Count + alerts.Count < _options.MaxBatchSize && _queue.Reader.TryRead(out var row))
                {
                    if (row is TelemetryReading reading)
                    {
                        readings.Add(reading);
                    }
                    else
                    {
                        alerts.Add((Alert)row);
                    }
                }

                await WriteWithRetriesAsync(readings, alerts, cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The host is stopping and has stopped waiting for the database.
        }
    }

    private async Task WriteWithRetriesAsync(List<TelemetryReading> readings, List<Alert> alerts, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await _write(readings, alerts, cancellationToken);
                Interlocked.Add(ref _readingsWritten, readings.Count);
                Interlocked.Add(ref _alertsWritten, alerts.Count);
                Volatile.Write(ref _lastError, null);
                return;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                Interlocked.Increment(ref _failedWrites);
                Volatile.Write(ref _lastError, ex.Message);

                // Retrying is safe because a stored row is skipped the second time. Giving up is safe too:
                // the batch is counted as dropped, and newer rows get their turn.
                if (attempt >= _options.Attempts)
                {
                    Interlocked.Add(ref _rowsDropped, readings.Count + alerts.Count);
                    Console.Error.WriteLine($"Dropped a batch of {readings.Count + alerts.Count} rows after {attempt} failed writes: {ex.Message}");
                    return;
                }

                if (_options.RetryDelay > TimeSpan.Zero)
                {
                    await Task.Delay(_options.RetryDelay, _timeProvider, cancellationToken);
                }
            }
        }
    }
}
