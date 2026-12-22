using Microsoft.Extensions.Time.Testing;
using PumpTelemetry.Alerts;
using PumpTelemetry.Models;

namespace PumpTelemetry.Tests;

/// <summary>The alerts that are states: vibration, bearing temperature, low flow, and the trend warning.</summary>
public class ConditionAlertTests
{
    private static readonly DateTimeOffset Start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private readonly FakeTimeProvider _clock = new(Start);
    private readonly AlertDetector _detector;
    private long _sequence;

    public ConditionAlertTests()
    {
        _detector = new AlertDetector(new AlertOptions(), _clock);
    }

    // Half a second after the last reading, with the next sequence number. Anything not given is healthy.
    private IReadOnlyList<Alert> Send(
        double pressure = 75.0,
        double temperature = 45.0,
        double flow = 400.0,
        double vibration = 1.0,
        string deviceId = "pump-1",
        long? sequence = null)
    {
        _clock.Advance(TimeSpan.FromMilliseconds(500));
        var reading = new TelemetryReading(
            deviceId, _clock.GetUtcNow(), pressure, temperature, flow, vibration, MotorCurrent: 42.0, sequence ?? ++_sequence);
        return _detector.Process(reading, _clock.GetTimestamp());
    }

    private static (AlertType, AlertSeverity, string) Summary(Alert alert) => (alert.Type, alert.Severity, alert.Detail);

    [Fact]
    public void Vibration_above_the_warning_limit_raises_a_warning()
    {
        var alert = Assert.Single(Send(vibration: 2.9));

        Assert.Equal(new Alert(AlertType.VibrationHigh, AlertSeverity.Warning, "pump-1", Start.AddSeconds(0.5), "vibration 2.9 mm/s is above 2.8"), alert);
    }

    [Fact]
    public void Vibration_exactly_at_the_warning_limit_does_not_alert()
    {
        Assert.Empty(Send(vibration: 2.8));
    }

    [Fact]
    public void Vibration_that_stays_above_the_limit_alerts_once()
    {
        Send(vibration: 2.9);

        Assert.Empty(Send(vibration: 3.0));
        Assert.Empty(Send(vibration: 3.1));
    }

    [Fact]
    public void Vibration_that_goes_on_past_the_critical_limit_raises_a_second_critical_alert()
    {
        Send(vibration: 2.9);

        var alert = Assert.Single(Send(vibration: 7.2));

        Assert.Equal((AlertType.VibrationHigh, AlertSeverity.Critical, "vibration 7.2 mm/s is above 7.1"), Summary(alert));
    }

    [Fact]
    public void Vibration_that_jumps_straight_past_both_limits_raises_only_the_critical_alert()
    {
        var alert = Assert.Single(Send(vibration: 9.0));

        Assert.Equal(AlertSeverity.Critical, alert.Severity);
    }

    [Fact]
    public void Vibration_exactly_at_the_critical_limit_is_still_a_warning()
    {
        Assert.Equal(AlertSeverity.Warning, Assert.Single(Send(vibration: 7.1)).Severity);
    }

    [Fact]
    public void A_dip_inside_the_clear_margin_does_not_clear_the_alert()
    {
        Send(vibration: 2.9);

        // The alert clears below 2.52, which is the limit less 10%. This dip stops short of that.
        Assert.Empty(Send(vibration: 2.6));
        Assert.Empty(Send(vibration: 2.9));
    }

    [Fact]
    public void Vibration_alerts_again_once_it_has_cleared_and_come_back()
    {
        Send(vibration: 2.9);
        Send(vibration: 2.5);

        Assert.Equal(AlertSeverity.Warning, Assert.Single(Send(vibration: 2.9)).Severity);
    }

    [Fact]
    public void A_critical_alert_that_eases_becomes_a_warning_without_a_new_alert_and_can_be_raised_again()
    {
        Send(vibration: 7.2);

        // Critical is held down to 6.39. Below that the pump is still above the warning limit.
        Assert.Empty(Send(vibration: 6.0));
        Assert.Equal([new ActiveAlert("pump-1", AlertType.VibrationHigh, AlertSeverity.Warning)], _detector.ActiveAlerts());
        Assert.Equal(AlertSeverity.Critical, Assert.Single(Send(vibration: 7.2)).Severity);
    }

    [Fact]
    public void Bearing_temperature_alerts_at_its_warning_and_critical_limits()
    {
        Assert.Empty(Send(temperature: 80.0));

        var warning = Assert.Single(Send(temperature: 80.5));
        var critical = Assert.Single(Send(temperature: 95.5));

        Assert.Equal((AlertType.TemperatureHigh, AlertSeverity.Warning, "bearing temperature 80.5 °C is above 80.0"), Summary(warning));
        Assert.Equal((AlertType.TemperatureHigh, AlertSeverity.Critical, "bearing temperature 95.5 °C is above 95.0"), Summary(critical));
    }

    [Fact]
    public void Flow_below_the_threshold_raises_one_critical_alert()
    {
        Assert.Empty(Send(flow: 150.0));

        var alert = Assert.Single(Send(flow: 149.0));

        Assert.Equal((AlertType.FlowLow, AlertSeverity.Critical, "flow 149 gpm is below 150"), Summary(alert));
        Assert.Empty(Send(flow: 0.0));
    }

    [Fact]
    public void Low_flow_clears_only_once_flow_is_back_above_the_threshold_by_the_margin()
    {
        Send(flow: 149.0);

        // It clears above 165. A recovery to 160 is not enough, so the next low reading is the same outage.
        Send(flow: 160.0);
        Assert.Empty(Send(flow: 149.0));

        Send(flow: 166.0);
        Assert.Equal(AlertType.FlowLow, Assert.Single(Send(flow: 149.0)).Type);
    }

    [Fact]
    public void A_reading_that_arrives_out_of_order_does_not_change_any_state()
    {
        Send(sequence: 5);

        var alerts = Send(vibration: 9.0, temperature: 99.0, flow: 0.0, sequence: 3);

        Assert.Equal(AlertType.OutOfOrder, Assert.Single(alerts).Type);
        Assert.Empty(_detector.ActiveAlerts());
    }

    [Fact]
    public void Each_device_has_its_own_states()
    {
        Send(vibration: 2.9, deviceId: "pump-1", sequence: 1);

        var other = Send(vibration: 2.9, deviceId: "pump-2", sequence: 1);

        Assert.Equal("pump-2", Assert.Single(other).DeviceId);
    }

    [Fact]
    public void Limits_come_from_options()
    {
        var options = new AlertOptions
        {
            VibrationWarning = 1.5,
            VibrationCritical = 2.0,
            TemperatureWarning = 50.0,
            TemperatureCritical = 60.0,
            FlowLowThreshold = 300.0,
        };
        var detector = new AlertDetector(options, _clock);
        var reading = new TelemetryReading("pump-1", Start, 75.0, Temperature: 55.0, Flow: 250.0, Vibration: 2.5, MotorCurrent: 42.0, 1);

        var alerts = detector.Process(reading, _clock.GetTimestamp());

        Assert.Equal(
            [
                (AlertType.VibrationHigh, AlertSeverity.Critical, "vibration 2.5 mm/s is above 2.0"),
                (AlertType.TemperatureHigh, AlertSeverity.Warning, "bearing temperature 55.0 °C is above 50.0"),
                (AlertType.FlowLow, AlertSeverity.Critical, "flow 250 gpm is below 300"),
            ],
            alerts.Select(Summary));
    }

    [Fact]
    public void Nothing_is_active_for_a_healthy_pump()
    {
        Send();

        Assert.Empty(_detector.ActiveAlerts());
    }

    [Fact]
    public void Every_condition_that_holds_is_listed_as_active()
    {
        Send(pressure: 105.0, temperature: 96.0, flow: 100.0, vibration: 3.0);

        Assert.Equal(
            [
                new ActiveAlert("pump-1", AlertType.PressureHigh, AlertSeverity.Critical),
                new ActiveAlert("pump-1", AlertType.VibrationHigh, AlertSeverity.Warning),
                new ActiveAlert("pump-1", AlertType.TemperatureHigh, AlertSeverity.Critical),
                new ActiveAlert("pump-1", AlertType.FlowLow, AlertSeverity.Critical),
            ],
            _detector.ActiveAlerts());
    }

    [Fact]
    public void High_pressure_is_active_only_while_the_latest_reading_is_above_the_threshold()
    {
        Send(pressure: 130.0);
        Send(pressure: 75.0);

        Assert.Empty(_detector.ActiveAlerts());
    }

    [Fact]
    public void A_silent_device_is_active_until_it_sends_again()
    {
        Send();
        _clock.Advance(TimeSpan.FromSeconds(6));
        _detector.CheckSilence(_clock.GetTimestamp());

        Assert.Equal([new ActiveAlert("pump-1", AlertType.DeviceSilent, AlertSeverity.Critical)], _detector.ActiveAlerts());

        Send();

        Assert.Empty(_detector.ActiveAlerts());
    }

    [Fact]
    public void A_steady_rise_toward_the_pressure_threshold_raises_one_trend_warning_before_it_gets_there()
    {
        // Two psi a second from 75. It would pass 100 after 12.5 seconds, which is reading 25. The smoothed
        // value and rate lag the real ones, so by reading 10 they stand at 81.85 psi and 1.37 psi a second.
        var raised = new List<(int Reading, Alert Alert)>();
        for (var reading = 1; reading <= 24; reading++)
        {
            raised.AddRange(Send(pressure: 75.0 + reading).Select(alert => (reading, alert)));
        }

        var (at, warning) = Assert.Single(raised);
        Assert.Equal(10, at);
        Assert.Equal(
            (AlertType.TrendWarning, AlertSeverity.Warning, "pressure rising 1.37 psi each second, on course to pass 100.0 in 13 s"),
            Summary(warning));
    }

    [Fact]
    public void A_steady_value_never_raises_a_trend_warning()
    {
        var alerts = Enumerable.Range(0, 200).SelectMany(_ => Send(pressure: 99.0, temperature: 79.0, vibration: 2.0)).ToList();

        Assert.Empty(alerts);
    }

    [Fact]
    public void A_slow_rise_that_is_more_than_the_horizon_away_from_its_limit_does_not_warn()
    {
        // A tenth of a degree a second from 45 would take over eight minutes to reach 95.
        var alerts = Enumerable.Range(1, 100).SelectMany(n => Send(temperature: 45.0 + (0.05 * n))).ToList();

        Assert.Empty(alerts);
    }

    [Fact]
    public void A_single_spike_is_not_a_trend()
    {
        for (var reading = 0; reading < 10; reading++)
        {
            Send();
        }

        var spike = Send(pressure: 130.0);
        var after = Enumerable.Range(0, 20).SelectMany(_ => Send()).ToList();

        Assert.Equal(AlertType.PressureHigh, Assert.Single(spike).Type);
        Assert.Empty(after);
    }

    [Fact]
    public void A_rise_that_stops_and_starts_again_warns_a_second_time()
    {
        var types = new List<AlertType>();
        void Ramp(double from)
        {
            for (var reading = 1; reading <= 16; reading++)
            {
                types.AddRange(Send(vibration: from + (0.15 * reading)).Select(alert => alert.Type));
            }
        }

        // Up from 3.0 to 5.4, back down to 3.0 over the same time, then up again.
        types.AddRange(Send(vibration: 3.0).Select(alert => alert.Type));
        Ramp(3.0);
        for (var reading = 1; reading <= 16; reading++)
        {
            types.AddRange(Send(vibration: 5.4 - (0.15 * reading)).Select(alert => alert.Type));
        }

        Ramp(3.0);

        Assert.Equal([AlertType.VibrationHigh, AlertType.TrendWarning, AlertType.TrendWarning], types);
    }

    [Fact]
    public void A_pump_that_restarts_after_a_stop_is_not_mistaken_for_a_steep_climb()
    {
        for (var reading = 0; reading < 10; reading++)
        {
            Send(pressure: 7.5, flow: 0.0, vibration: 0.0);
        }

        var afterRestart = Enumerable.Range(0, 40).SelectMany(_ => Send()).ToList();

        Assert.Empty(afterRestart);
    }

    [Fact]
    public void Two_readings_with_the_same_stamp_do_not_feed_the_trend()
    {
        var stamp = _clock.GetTimestamp();
        var alerts = Enumerable.Range(1, 30)
            .SelectMany(n => _detector.Process(
                new TelemetryReading("pump-1", Start, 70.0 + n, 45.0, 400.0, 1.0, 42.0, n),
                stamp))
            .ToList();

        // Pressure climbs from 71 to 100 with no time passing, so there is no rate to speak of.
        Assert.Empty(alerts);
    }
}
