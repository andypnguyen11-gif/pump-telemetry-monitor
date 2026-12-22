using System.Globalization;
using Microsoft.Extensions.Time.Testing;
using PumpTelemetry.Alerts;
using PumpTelemetry.Models;

namespace PumpTelemetry.Tests;

public class AlertDetectorTests
{
    private static readonly DateTimeOffset Start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private readonly FakeTimeProvider _clock = new(Start);
    private readonly AlertDetector _detector;

    public AlertDetectorTests()
    {
        _detector = new AlertDetector(new AlertOptions(), _clock);
    }

    private static TelemetryReading Reading(string deviceId, long sequence, double pressure = 50.0) =>
        new(deviceId, Start.AddSeconds(sequence), pressure, Temperature: 40.0, Flow: 400.0, Vibration: 1.0, MotorCurrent: 42.0, sequence);

    // Stamps the reading or the tick with the clock's current time, as a producer does when it writes
    // to the channel with a consumer that is keeping up.
    private IReadOnlyList<Alert> Process(TelemetryReading reading) => _detector.Process(reading, _clock.GetTimestamp());

    private IReadOnlyList<Alert> CheckSilence() => _detector.CheckSilence(_clock.GetTimestamp());

    [Fact]
    public void Pressure_above_threshold_raises_PressureHigh()
    {
        var alerts = Process(Reading("pump-1", sequence: 1, pressure: 100.1));

        var alert = Assert.Single(alerts);
        Assert.Equal(AlertType.PressureHigh, alert.Type);
        Assert.Equal("pump-1", alert.DeviceId);
        Assert.Equal(Start.AddSeconds(1), alert.Timestamp);
    }

    [Theory]
    [InlineData(100.0)]
    [InlineData(99.9)]
    public void Pressure_at_or_below_threshold_does_not_alert(double pressure)
    {
        var alerts = Process(Reading("pump-1", sequence: 1, pressure));

        Assert.Empty(alerts);
    }

    [Fact]
    public void Pressure_threshold_comes_from_options()
    {
        var detector = new AlertDetector(new AlertOptions { PressureThreshold = 60.0 }, _clock);

        var alerts = detector.Process(Reading("pump-1", sequence: 1, pressure: 60.5), _clock.GetTimestamp());

        Assert.Equal(AlertType.PressureHigh, Assert.Single(alerts).Type);
    }

    [Fact]
    public void In_order_readings_do_not_alert()
    {
        Assert.Empty(Process(Reading("pump-1", 1)));
        Assert.Empty(Process(Reading("pump-1", 2)));
        Assert.Empty(Process(Reading("pump-1", 3)));
    }

    [Fact]
    public void Lower_sequence_number_raises_OutOfOrder()
    {
        Process(Reading("pump-1", 1));
        Process(Reading("pump-1", 3));

        var alerts = Process(Reading("pump-1", 2));

        var alert = Assert.Single(alerts);
        Assert.Equal(AlertType.OutOfOrder, alert.Type);
        Assert.Equal("pump-1", alert.DeviceId);
    }

    [Fact]
    public void Duplicate_sequence_number_raises_OutOfOrder()
    {
        Process(Reading("pump-1", 1));

        var alerts = Process(Reading("pump-1", 1));

        Assert.Equal(AlertType.OutOfOrder, Assert.Single(alerts).Type);
    }

    [Fact]
    public void Gap_in_sequence_does_not_alert()
    {
        Process(Reading("pump-1", 5));

        var alerts = Process(Reading("pump-1", 8));

        Assert.Empty(alerts);
    }

    [Fact]
    public void Late_reading_does_not_lower_the_highest_sequence_seen()
    {
        Process(Reading("pump-1", 2));
        Process(Reading("pump-1", 10));
        Process(Reading("pump-1", 3));

        Assert.Equal(AlertType.OutOfOrder, Assert.Single(Process(Reading("pump-1", 4))).Type);
        Assert.Empty(Process(Reading("pump-1", 11)));
    }

    [Fact]
    public void Devices_keep_independent_sequence_state()
    {
        Process(Reading("pump-1", 5));

        var alerts = Process(Reading("pump-2", 1));

        Assert.Empty(alerts);
    }

    [Fact]
    public void One_reading_can_raise_both_alerts()
    {
        Process(Reading("pump-1", 2));

        var alerts = Process(Reading("pump-1", 1, pressure: 150.0));

        Assert.Equal([AlertType.PressureHigh, AlertType.OutOfOrder], alerts.Select(a => a.Type));
    }

    [Fact]
    public void Device_quiet_for_exactly_the_timeout_does_not_alert()
    {
        Process(Reading("pump-1", 1));
        _clock.Advance(TimeSpan.FromSeconds(5));

        Assert.Empty(CheckSilence());
    }

    [Fact]
    public void Device_quiet_for_longer_than_the_timeout_raises_DeviceSilent()
    {
        Process(Reading("pump-1", 1));
        _clock.Advance(TimeSpan.FromSeconds(5.1));

        var alert = Assert.Single(CheckSilence());

        Assert.Equal(AlertType.DeviceSilent, alert.Type);
        Assert.Equal("pump-1", alert.DeviceId);
        Assert.Equal(_clock.GetUtcNow(), alert.Timestamp);
    }

    [Fact]
    public void Silent_device_alerts_only_once_per_outage()
    {
        Process(Reading("pump-1", 1));
        _clock.Advance(TimeSpan.FromSeconds(6));
        Assert.Single(CheckSilence());

        _clock.Advance(TimeSpan.FromSeconds(1));

        Assert.Empty(CheckSilence());
    }

    [Fact]
    public void Device_alerts_again_after_it_recovers_and_goes_quiet_a_second_time()
    {
        Process(Reading("pump-1", 1));
        _clock.Advance(TimeSpan.FromSeconds(6));
        Assert.Single(CheckSilence());

        Process(Reading("pump-1", 2));
        _clock.Advance(TimeSpan.FromSeconds(6));

        Assert.Equal(AlertType.DeviceSilent, Assert.Single(CheckSilence()).Type);
    }

    [Fact]
    public void Reading_before_the_timeout_restarts_the_silence_clock()
    {
        Process(Reading("pump-1", 1));
        _clock.Advance(TimeSpan.FromSeconds(4));
        Process(Reading("pump-1", 2));
        _clock.Advance(TimeSpan.FromSeconds(4));

        Assert.Empty(CheckSilence());
    }

    [Fact]
    public void Only_the_silent_device_alerts_when_others_are_still_sending()
    {
        Process(Reading("pump-1", 1));
        _clock.Advance(TimeSpan.FromSeconds(3));
        Process(Reading("pump-2", 1));
        _clock.Advance(TimeSpan.FromSeconds(3));

        var alert = Assert.Single(CheckSilence());

        Assert.Equal("pump-1", alert.DeviceId);
    }

    [Fact]
    public void Silence_is_measured_from_receive_time_not_the_device_timestamp()
    {
        var readingWithOldDeviceClock = Reading("pump-1", 1) with { Timestamp = Start.AddHours(-1) };
        Process(readingWithOldDeviceClock);
        _clock.Advance(TimeSpan.FromSeconds(1));

        Assert.Empty(CheckSilence());
    }

    [Fact]
    public void A_consumer_that_falls_behind_does_not_make_a_sending_device_look_silent()
    {
        Process(Reading("pump-1", 1));
        _clock.Advance(TimeSpan.FromSeconds(1));
        var tickTimestamp = _clock.GetTimestamp();

        // The tick waits in the channel for 6 seconds before the consumer reads it.
        _clock.Advance(TimeSpan.FromSeconds(6));

        Assert.Empty(_detector.CheckSilence(tickTimestamp));
    }

    [Fact]
    public void A_consumer_that_falls_behind_does_not_hide_a_silent_device()
    {
        var readingTimestamp = _clock.GetTimestamp();
        _clock.Advance(TimeSpan.FromSeconds(6));
        var tickTimestamp = _clock.GetTimestamp();

        // Both messages wait in the channel and are then read one straight after the other.
        _clock.Advance(TimeSpan.FromSeconds(10));
        _detector.Process(Reading("pump-1", 1), readingTimestamp);

        var alert = Assert.Single(_detector.CheckSilence(tickTimestamp));
        Assert.Equal("no reading for 6.0 s", alert.Detail);
    }

    [Fact]
    public void Device_that_has_never_sent_a_reading_is_not_tracked()
    {
        _clock.Advance(TimeSpan.FromSeconds(60));

        Assert.Empty(CheckSilence());
    }

    [Fact]
    public void Wall_clock_jumping_forward_does_not_make_a_sending_device_look_silent()
    {
        var clock = new JumpingClock(Start);
        var detector = new AlertDetector(new AlertOptions(), clock);
        detector.Process(Reading("pump-1", 1), clock.GetTimestamp());

        clock.StepWallClock(TimeSpan.FromSeconds(10));

        Assert.Empty(detector.CheckSilence(clock.GetTimestamp()));
    }

    [Fact]
    public void Wall_clock_jumping_back_does_not_hide_a_silent_device()
    {
        var clock = new JumpingClock(Start);
        var detector = new AlertDetector(new AlertOptions(), clock);
        detector.Process(Reading("pump-1", 1), clock.GetTimestamp());

        clock.StepWallClock(TimeSpan.FromHours(-1));
        clock.Advance(TimeSpan.FromSeconds(6));

        var alert = Assert.Single(detector.CheckSilence(clock.GetTimestamp()));
        Assert.Equal(AlertType.DeviceSilent, alert.Type);
        Assert.Equal("no reading for 6.0 s", alert.Detail);
    }

    [Fact]
    public void Pressure_alert_text_does_not_depend_on_the_machine_culture()
    {
        var alerts = WithCulture("de-DE", () => Process(Reading("pump-1", sequence: 1, pressure: 130.5)));

        Assert.Equal("pressure 130.5 psi is above 100.0", Assert.Single(alerts).Detail);
    }

    [Fact]
    public void Silence_alert_text_does_not_depend_on_the_machine_culture()
    {
        Process(Reading("pump-1", 1));
        _clock.Advance(TimeSpan.FromSeconds(6));

        var alerts = WithCulture("de-DE", CheckSilence);

        Assert.Equal("no reading for 6.0 s", Assert.Single(alerts).Detail);
    }

    // German writes a decimal comma, so it shows up any number that is formatted with the current culture.
    [Fact]
    public void Snapshot_is_empty_before_any_reading()
    {
        Assert.Empty(_detector.Snapshot(_clock.GetTimestamp()));
    }

    [Fact]
    public void Snapshot_reports_each_devices_highest_sequence_and_quiet_time()
    {
        Process(Reading("pump-1", 5));
        _clock.Advance(TimeSpan.FromSeconds(2));
        Process(Reading("pump-2", 9));
        _clock.Advance(TimeSpan.FromSeconds(1));

        var snapshot = _detector.Snapshot(_clock.GetTimestamp());

        Assert.Equal(
            [
                new DeviceSnapshot("pump-1", 5, TimeSpan.FromSeconds(3), SilenceAlerted: false),
                new DeviceSnapshot("pump-2", 9, TimeSpan.FromSeconds(1), SilenceAlerted: false),
            ],
            snapshot);
    }

    [Fact]
    public void Snapshot_keeps_the_highest_sequence_after_a_late_reading()
    {
        Process(Reading("pump-1", 5));
        Process(Reading("pump-1", 3));

        Assert.Equal(5, Assert.Single(_detector.Snapshot(_clock.GetTimestamp())).HighestSequence);
    }

    [Fact]
    public void Snapshot_shows_the_silence_flag_after_the_alert_and_clears_it_on_the_next_reading()
    {
        Process(Reading("pump-1", 1));
        _clock.Advance(TimeSpan.FromSeconds(6));
        CheckSilence();

        Assert.Equal(
            new DeviceSnapshot("pump-1", 1, TimeSpan.FromSeconds(6), SilenceAlerted: true),
            Assert.Single(_detector.Snapshot(_clock.GetTimestamp())));

        Process(Reading("pump-1", 2));

        Assert.Equal(
            new DeviceSnapshot("pump-1", 2, TimeSpan.Zero, SilenceAlerted: false),
            Assert.Single(_detector.Snapshot(_clock.GetTimestamp())));
    }

    private static IReadOnlyList<Alert> WithCulture(string name, Func<IReadOnlyList<Alert>> act)
    {
        var original = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(name);
        try
        {
            return act();
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    /// <summary>
    /// A clock whose wall time can be stepped without any time passing, as happens when the system clock
    /// is corrected. FakeTimeProvider cannot do this: it moves the wall time and the elapsed time together.
    /// </summary>
    private sealed class JumpingClock(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _utcNow = start;
        private long _elapsedTicks;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override DateTimeOffset GetUtcNow() => _utcNow;

        public override long GetTimestamp() => _elapsedTicks;

        public void Advance(TimeSpan amount)
        {
            _utcNow += amount;
            _elapsedTicks += amount.Ticks;
        }

        public void StepWallClock(TimeSpan amount) => _utcNow += amount;
    }
}
