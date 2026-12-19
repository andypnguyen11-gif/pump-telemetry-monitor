using PumpTelemetry.Models;

namespace PumpTelemetry.Alerts;

/// <summary>Where alerts go. The app prints them; tests collect them in a list.</summary>
public interface IAlertSink
{
    void Write(Alert alert);
}
