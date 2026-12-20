namespace PumpTelemetry.Pipeline;

/// <summary>The steps of the shutdown order, in the order they happen.</summary>
public enum ShutdownStep
{
    CancelRequested,
    ProducersStopped,
    WriterCompleted,
    ConsumerDrained,
}
