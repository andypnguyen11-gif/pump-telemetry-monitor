using PumpTelemetry.Models;

namespace PumpTelemetry.Alerts;

/// <summary>
/// Turns readings into alerts. Plain synchronous code with no locks: the pipeline's single consumer
/// is the only caller, so the per-device state below is never touched by two threads.
/// </summary>
public sealed class AlertDetector(AlertOptions options)
{
    private readonly Dictionary<string, long> _highestSequenceByDevice = [];

    public IReadOnlyList<Alert> Process(TelemetryReading reading)
    {
        var alerts = new List<Alert>();

        if (reading.Pressure > options.PressureThreshold)
        {
            alerts.Add(new Alert(
                AlertType.PressureHigh,
                reading.DeviceId,
                reading.Timestamp,
                $"pressure {reading.Pressure:F1} psi is above {options.PressureThreshold:F1}"));
        }

        // Compare against the highest sequence number seen, not the most recent one. A late reading
        // must not lower the mark, or the readings after it would slip through without an alert.
        if (_highestSequenceByDevice.TryGetValue(reading.DeviceId, out var highest)
            && reading.SequenceNumber <= highest)
        {
            alerts.Add(new Alert(
                AlertType.OutOfOrder,
                reading.DeviceId,
                reading.Timestamp,
                $"sequence {reading.SequenceNumber} arrived after {highest}"));
        }
        else
        {
            _highestSequenceByDevice[reading.DeviceId] = reading.SequenceNumber;
        }

        return alerts;
    }
}
