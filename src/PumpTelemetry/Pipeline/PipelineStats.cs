namespace PumpTelemetry.Pipeline;

/// <summary>Running totals, printed at shutdown.</summary>
public sealed class PipelineStats
{
    private long _readingsDropped;

    // These three are only written by the single consumer, and only read after it has finished.
    public long ReadingsProcessed { get; private set; }

    public long AlertsRaised { get; private set; }

    public long MessagesFailed { get; private set; }

    // The channel's drop callback runs on whichever producer thread caused the drop, so this is the
    // one counter that several threads can update at once. It is the only shared state in the app.
    public long ReadingsDropped => Interlocked.Read(ref _readingsDropped);

    internal void RecordReadingProcessed() => ReadingsProcessed++;

    internal void RecordAlertRaised() => AlertsRaised++;

    internal void RecordMessageFailed() => MessagesFailed++;

    internal void RecordReadingDropped() => Interlocked.Increment(ref _readingsDropped);
}
