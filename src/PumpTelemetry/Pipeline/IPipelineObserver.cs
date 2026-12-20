using PumpTelemetry.Models;

namespace PumpTelemetry.Pipeline;

/// <summary>
/// Lets something outside the pipeline watch it work without touching its state. The pipeline runs the
/// same with or without one. The tests collect what it reports and the dashboard turns it into events.
/// </summary>
public interface IPipelineObserver
{
    /// <summary>
    /// Called by the consumer after it has handled one message. The consumer awaits the result before it
    /// reads the next message, so an observer that waits here slows the consumer down.
    /// </summary>
    ValueTask OnMessageHandledAsync(MessageHandled handled);

    /// <summary>Called when a full channel discards a reading. Runs on the producer thread that caused the drop.</summary>
    void OnReadingDropped(TelemetryReading reading);

    /// <summary>Called as each step of the shutdown order completes.</summary>
    void OnShutdownStep(ShutdownStep step);
}
