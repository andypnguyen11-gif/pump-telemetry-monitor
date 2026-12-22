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
                AlertSeverity.Critical,
                reading.DeviceId,
                reading.Timestamp,
                // The invariant culture keeps the decimal point the same on every machine.
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"pressure {reading.Pressure:F1} psi is above {options.PressureThreshold:F1}")));
        }

        var inOrder = true;
        TimeSpan? sincePrevious = null;
        if (!_devices.TryGetValue(reading.DeviceId, out var device))
        {
            device = new DeviceState { HighestSequence = reading.SequenceNumber };
            _devices[reading.DeviceId] = device;
        }
        else
        {
            sincePrevious = timeProvider.GetElapsedTime(device.LastSeenTimestamp, receivedTimestamp);
            if (reading.SequenceNumber <= device.HighestSequence)
            {
                // Compare against the highest sequence number seen, not the most recent one. A late reading
                // must not lower the mark, or the readings after it would slip through without an alert.
                inOrder = false;
                alerts.Add(new Alert(
                    AlertType.OutOfOrder,
                    AlertSeverity.Warning,
                    reading.DeviceId,
                    reading.Timestamp,
                    $"sequence {reading.SequenceNumber} arrived after {device.HighestSequence}"));
            }
            else
            {
                device.HighestSequence = reading.SequenceNumber;
            }
        }

        // A reading that arrived out of order is older than what is already known about the pump, so it
        // says nothing new about the state the pump is in now.
        if (inOrder)
        {
            device.PressureHigh = reading.Pressure > options.PressureThreshold;
            CheckLimits(device, reading, alerts);
            CheckTrends(device, reading, sincePrevious, alerts);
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
                AlertSeverity.Critical,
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

    /// <summary>
    /// The conditions that hold right now, device by device. An alert says when a condition began;
    /// this says whether it is still going on. Like <see cref="Snapshot"/> it changes nothing.
    /// </summary>
    public IReadOnlyList<ActiveAlert> ActiveAlerts()
    {
        var active = new List<ActiveAlert>();
        foreach (var (deviceId, device) in _devices)
        {
            if (device.PressureHigh)
            {
                active.Add(new ActiveAlert(deviceId, AlertType.PressureHigh, AlertSeverity.Critical));
            }

            if (device.SilenceAlerted)
            {
                active.Add(new ActiveAlert(deviceId, AlertType.DeviceSilent, AlertSeverity.Critical));
            }

            if (device.Vibration.Level is { } vibration)
            {
                active.Add(new ActiveAlert(deviceId, AlertType.VibrationHigh, vibration));
            }

            if (device.Temperature.Level is { } temperature)
            {
                active.Add(new ActiveAlert(deviceId, AlertType.TemperatureHigh, temperature));
            }

            if (device.FlowLow)
            {
                active.Add(new ActiveAlert(deviceId, AlertType.FlowLow, AlertSeverity.Critical));
            }
        }

        return active;
    }

    // Unlike pressure, which alerts on every reading above its threshold, these are states: one alert
    // when a level is entered and no more until the value has cleared and come back.
    private void CheckLimits(DeviceState device, TelemetryReading reading, List<Alert> alerts)
    {
        if (device.Vibration.Update(reading.Vibration, options.VibrationWarning, options.VibrationCritical, options.ClearMargin)
            is { } vibration)
        {
            var limit = vibration == AlertSeverity.Critical ? options.VibrationCritical : options.VibrationWarning;
            alerts.Add(new Alert(
                AlertType.VibrationHigh,
                vibration,
                reading.DeviceId,
                reading.Timestamp,
                string.Create(CultureInfo.InvariantCulture, $"vibration {reading.Vibration:F1} mm/s is above {limit:F1}")));
        }

        if (device.Temperature.Update(reading.Temperature, options.TemperatureWarning, options.TemperatureCritical, options.ClearMargin)
            is { } temperature)
        {
            var limit = temperature == AlertSeverity.Critical ? options.TemperatureCritical : options.TemperatureWarning;
            alerts.Add(new Alert(
                AlertType.TemperatureHigh,
                temperature,
                reading.DeviceId,
                reading.Timestamp,
                string.Create(CultureInfo.InvariantCulture, $"bearing temperature {reading.Temperature:F1} °C is above {limit:F1}")));
        }

        if (!device.FlowLow && reading.Flow < options.FlowLowThreshold)
        {
            device.FlowLow = true;
            alerts.Add(new Alert(
                AlertType.FlowLow,
                AlertSeverity.Critical,
                reading.DeviceId,
                reading.Timestamp,
                string.Create(CultureInfo.InvariantCulture, $"flow {reading.Flow:F0} gpm is below {options.FlowLowThreshold:F0}")));
        }
        else if (device.FlowLow && reading.Flow > options.FlowLowThreshold * (1.0 + options.ClearMargin))
        {
            device.FlowLow = false;
        }
    }

    private void CheckTrends(DeviceState device, TelemetryReading reading, TimeSpan? sincePrevious, List<Alert> alerts)
    {
        // A pump that is moving next to nothing is stopped, or about to be. Its trends start again from
        // its first running reading, so that a restart is not mistaken for a steep climb.
        if (device.FlowLow)
        {
            device.PressureTrend.Reset();
            device.VibrationTrend.Reset();
            device.TemperatureTrend.Reset();
            return;
        }

        var since = sincePrevious ?? TimeSpan.Zero;
        AddTrend(device.PressureTrend, "pressure", "psi", reading.Pressure, options.PressureThreshold);
        AddTrend(device.VibrationTrend, "vibration", "mm/s", reading.Vibration, options.VibrationCritical);
        AddTrend(device.TemperatureTrend, "bearing temperature", "°C", reading.Temperature, options.TemperatureCritical);

        void AddTrend(Trend trend, string name, string unit, double value, double limit)
        {
            if (trend.Update(value, since, limit, options.TrendHorizon, options.TrendSmoothing) is not { } projection)
            {
                return;
            }

            alerts.Add(new Alert(
                AlertType.TrendWarning,
                AlertSeverity.Warning,
                reading.DeviceId,
                reading.Timestamp,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"{name} rising {projection.RatePerSecond:F2} {unit} each second, on course to pass {limit:F1} in {projection.SecondsToLimit:F0} s")));
        }
    }

    private sealed class DeviceState
    {
        public long HighestSequence { get; set; }

        public long LastSeenTimestamp { get; set; }

        public bool SilenceAlerted { get; set; }

        public bool PressureHigh { get; set; }

        public bool FlowLow { get; set; }

        public LimitState Vibration { get; } = new();

        public LimitState Temperature { get; } = new();

        public Trend PressureTrend { get; } = new();

        public Trend VibrationTrend { get; } = new();

        public Trend TemperatureTrend { get; } = new();
    }
}
