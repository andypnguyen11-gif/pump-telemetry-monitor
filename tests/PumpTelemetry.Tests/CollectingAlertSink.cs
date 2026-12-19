using PumpTelemetry.Alerts;
using PumpTelemetry.Models;

namespace PumpTelemetry.Tests;

/// <summary>Stores alerts so a test can assert on them once the consumer has finished.</summary>
public sealed class CollectingAlertSink : IAlertSink
{
    public List<Alert> Alerts { get; } = [];

    public void Write(Alert alert) => Alerts.Add(alert);
}
