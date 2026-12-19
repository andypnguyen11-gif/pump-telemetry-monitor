using System.Globalization;
using PumpTelemetry.Models;

namespace PumpTelemetry.Alerts;

/// <summary>
/// Turns readings into alerts. Plain synchronous code with no locks: the pipeline's single consumer
/// is the only caller, so the per-device state below is never touched by two threads.
/// </summary>
public sealed class AlertDetector(AlertOptions options, TimeProvider timeProvider)
{
    private readonly Dictionary<string, DeviceState> _devices = [];

    public IReadOnlyList<Alert> Process(TelemetryReading reading)
    {
        var alerts = new List<Alert>();

        if (reading.Pressure > options.PressureThreshold)
        {
            alerts.Add(new Alert(
                AlertType.PressureHigh,
                reading.DeviceId,
                reading.Timestamp,
                // The invariant culture keeps the decimal point the same on every machine.
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"pressure {reading.Pressure:F1} psi is above {options.PressureThreshold:F1}")));
        }

        if (!_devices.TryGetValue(reading.DeviceId, out var device))
        {
            device = new DeviceState { HighestSequence = reading.SequenceNumber };
            _devices[reading.DeviceId] = device;
        }
        else if (reading.SequenceNumber <= device.HighestSequence)
        {
            // Compare against the highest sequence number seen, not the most recent one. A late reading
            // must not lower the mark, or the readings after it would slip through without an alert.
            alerts.Add(new Alert(
                AlertType.OutOfOrder,
                reading.DeviceId,
                reading.Timestamp,
                $"sequence {reading.SequenceNumber} arrived after {device.HighestSequence}"));
        }
        else
        {
            device.HighestSequence = reading.SequenceNumber;
        }

        // Silence is measured from when this app handled the reading, not from the device's own clock.
        // That is the receive time unless the channel is backed up. It is a monotonic timestamp and not
        // a time of day, so a correction to the system clock cannot fake a silence or hide a real one.
        device.LastSeenTimestamp = timeProvider.GetTimestamp();
        device.SilenceAlerted = false;

        return alerts;
    }

    /// <summary>
    /// Called on every tick. Raises one alert per outage: the flag stops repeats until the device sends again.
    /// A device that has never sent a reading has no state here, so it is not tracked.
    /// </summary>
    public IReadOnlyList<Alert> CheckSilence()
    {
        var alerts = new List<Alert>();
        // The time of day is only the label on the alert. The elapsed time below decides whether to raise it.
        var now = timeProvider.GetUtcNow();

        foreach (var (deviceId, device) in _devices)
        {
            var quietFor = timeProvider.GetElapsedTime(device.LastSeenTimestamp);
            if (device.SilenceAlerted || quietFor <= options.SilenceTimeout)
            {
                continue;
            }

            device.SilenceAlerted = true;
            alerts.Add(new Alert(
                AlertType.DeviceSilent,
                deviceId,
                now,
                string.Create(CultureInfo.InvariantCulture, $"no reading for {quietFor.TotalSeconds:F1} s")));
        }

        return alerts;
    }

    private sealed class DeviceState
    {
        public long HighestSequence { get; set; }

        public long LastSeenTimestamp { get; set; }

        public bool SilenceAlerted { get; set; }
    }
}
