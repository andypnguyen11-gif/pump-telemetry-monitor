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

    public IReadOnlyList<Alert> Process(TelemetryReading reading, long receivedTimestamp)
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

        // Silence is measured from when this app received the reading, not from the device's own clock
        // and not from when the consumer got round to it, so a backed up channel cannot distort it.
        // It is a monotonic timestamp and not a time of day, so a correction to the system clock
        // cannot fake a silence or hide a real one.
        device.LastSeenTimestamp = receivedTimestamp;
        device.SilenceAlerted = false;

        return alerts;
    }

    /// <summary>
    /// Called on every tick, with the time the tick was written to the channel. The quiet time is the gap
    /// between that and the device's last reading, both stamped on the way in.
    /// Raises one alert per outage: the flag stops repeats until the device sends again.
    /// A device that has never sent a reading has no state here, so it is not tracked.
    /// </summary>
    public IReadOnlyList<Alert> CheckSilence(long tickTimestamp)
    {
        var alerts = new List<Alert>();
        // The time of day is only the label on the alert. The elapsed time below decides whether to raise it.
        var now = timeProvider.GetUtcNow();

        foreach (var (deviceId, device) in _devices)
        {
            var quietFor = timeProvider.GetElapsedTime(device.LastSeenTimestamp, tickTimestamp);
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

    /// <summary>
    /// A copy of the per-device state, with each device's quiet time measured up to <paramref name="asOfTimestamp"/>.
    /// Like every other method here it is for the single consumer to call. It changes nothing.
    /// </summary>
    public IReadOnlyList<DeviceSnapshot> Snapshot(long asOfTimestamp) =>
        _devices
            .Select(entry => new DeviceSnapshot(
                entry.Key,
                entry.Value.HighestSequence,
                timeProvider.GetElapsedTime(entry.Value.LastSeenTimestamp, asOfTimestamp),
                entry.Value.SilenceAlerted))
            .ToList();

    private sealed class DeviceState
    {
        public long HighestSequence { get; set; }

        public long LastSeenTimestamp { get; set; }

        public bool SilenceAlerted { get; set; }
    }
}
