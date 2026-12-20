using PumpTelemetry.Models;
using PumpTelemetry.Pipeline;

namespace PumpTelemetry.Tests;

/// <summary>Stores what the pipeline reports so a test can assert on it once the consumer has finished.</summary>
public sealed class CollectingObserver : IPipelineObserver
{
    public List<MessageHandled> Handled { get; } = [];

    // Drops are reported from whichever thread wrote to the full channel. The tests that read this list
    // write from one thread, so a plain list is enough.
    public List<TelemetryReading> Dropped { get; } = [];

    public List<ShutdownStep> Steps { get; } = [];

    /// <summary>Runs after each handled message has been recorded. The consumer awaits what it returns.</summary>
    public Func<MessageHandled, ValueTask>? OnHandled { get; set; }

    public ValueTask OnMessageHandledAsync(MessageHandled handled)
    {
        Handled.Add(handled);
        return OnHandled?.Invoke(handled) ?? ValueTask.CompletedTask;
    }

    public void OnReadingDropped(TelemetryReading reading) => Dropped.Add(reading);

    public void OnShutdownStep(ShutdownStep step) => Steps.Add(step);
}
