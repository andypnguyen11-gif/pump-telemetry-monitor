using PumpTelemetry.Models;
using PumpTelemetry.Pipeline;

namespace PumpTelemetry.Dashboard;

/// <summary>
/// Lets several observers watch one pipeline, which takes only one. They are told in order, and the
/// consumer moves on once the last of them has answered.
/// </summary>
public sealed class CompositeObserver(IReadOnlyList<IPipelineObserver> observers) : IPipelineObserver
{
    public async ValueTask OnMessageHandledAsync(MessageHandled handled)
    {
        foreach (var observer in observers)
        {
            await observer.OnMessageHandledAsync(handled);
        }
    }

    public void OnReadingDropped(TelemetryReading reading)
    {
        foreach (var observer in observers)
        {
            observer.OnReadingDropped(reading);
        }
    }

    public void OnShutdownStep(ShutdownStep step)
    {
        foreach (var observer in observers)
        {
            observer.OnShutdownStep(step);
        }
    }
}
