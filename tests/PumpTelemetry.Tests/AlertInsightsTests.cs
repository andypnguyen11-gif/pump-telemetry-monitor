using Microsoft.Extensions.Time.Testing;
using PumpTelemetry.Alerts;
using PumpTelemetry.Dashboard.Metrics;
using PumpTelemetry.Models;
using PumpTelemetry.Pipeline;

namespace PumpTelemetry.Tests;

public class AlertInsightsTests : IDisposable
{
    private static readonly DateTimeOffset Start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    // Used purely as a source of timestamps: nothing here waits on it.
    private readonly FakeTimeProvider _clock = new(Start);
    private readonly AlertInsights _insights;
    private readonly MeterRecorder _recorder;

    public AlertInsightsTests()
    {
        _insights = new AlertInsights(_clock);
        _recorder = new MeterRecorder(_insights.Meter);
    }

    public void Dispose()
    {
        _recorder.Dispose();
        _insights.Dispose();
    }

    private static Alert Trend(string detail = "vibration rising 0.40 mm/s each second, on course to pass 7.1 in 9 s", string deviceId = "P-101") =>
        new(AlertType.TrendWarning, AlertSeverity.Warning, deviceId, Start, detail);

    private static Alert Vibration(AlertSeverity severity, string deviceId = "P-101") =>
        new(AlertType.VibrationHigh, severity, deviceId, Start, "vibration 7.2 mm/s is above 7.1");

    private static ActiveAlert Active(AlertType type, AlertSeverity severity = AlertSeverity.Critical, string deviceId = "P-101") =>
        new(deviceId, type, severity);

    /// <summary>A tick stamped now, carrying the given alerts and the conditions active after it.</summary>
    private ValueTask HandleAsync(IReadOnlyList<Alert>? alerts = null, IReadOnlyList<ActiveAlert>? active = null) =>
        _insights.OnMessageHandledAsync(new MessageHandled(
            new TelemetryMessage.Tick(_clock.GetTimestamp()),
            alerts ?? [],
            [],
            active ?? [],
            0,
            new PipelineStats()));

    [Fact]
    public void Nothing_has_happened_at_the_start()
    {
        Assert.Equal(new InsightsDto(0, 0, 0, null, null, 0, null, 0, 0, 0, null), _insights.Snapshot());
    }

    [Fact]
    public async Task A_trend_warning_followed_by_its_critical_alert_is_a_hit_with_the_time_between_them()
    {
        await HandleAsync([Trend()]);
        _clock.Advance(TimeSpan.FromSeconds(8));
        await HandleAsync([Vibration(AlertSeverity.Critical)]);

        var snapshot = _insights.Snapshot();
        Assert.Equal((1, 0, 0, 8.0, 8.0), (snapshot.TrendHits, snapshot.TrendMisses, snapshot.TrendPending, snapshot.AverageLeadSeconds, snapshot.LastLeadSeconds));
        Assert.Equal([(8.0, "")], _recorder.Named("pump.trend.lead"));
        Assert.Equal([(1.0, "outcome=hit")], _recorder.Named("pump.trend.warnings"));
    }

    [Fact]
    public async Task The_lead_time_is_averaged_over_the_hits_and_the_last_one_is_kept()
    {
        await HandleAsync([Trend()]);
        _clock.Advance(TimeSpan.FromSeconds(8));
        await HandleAsync([Vibration(AlertSeverity.Critical)]);
        await HandleAsync([Trend()]);
        _clock.Advance(TimeSpan.FromSeconds(12));
        await HandleAsync([Vibration(AlertSeverity.Critical)]);

        var snapshot = _insights.Snapshot();
        Assert.Equal((2, 10.0, 12.0), (snapshot.TrendHits, snapshot.AverageLeadSeconds, snapshot.LastLeadSeconds));
    }

    [Fact]
    public async Task A_warning_level_on_the_way_up_is_not_yet_the_outcome()
    {
        await HandleAsync([Trend()]);
        _clock.Advance(TimeSpan.FromSeconds(3));
        await HandleAsync([Vibration(AlertSeverity.Warning)]);

        var snapshot = _insights.Snapshot();
        Assert.Equal((0, 0, 1), (snapshot.TrendHits, snapshot.TrendMisses, snapshot.TrendPending));
    }

    [Fact]
    public async Task A_critical_alert_on_another_pump_is_not_the_outcome()
    {
        await HandleAsync([Trend()]);
        await HandleAsync([Vibration(AlertSeverity.Critical, "P-102")]);

        var snapshot = _insights.Snapshot();
        Assert.Equal((0, 1), (snapshot.TrendHits, snapshot.TrendPending));
    }

    [Fact]
    public async Task A_trend_warning_is_still_pending_at_exactly_thirty_seconds()
    {
        await HandleAsync([Trend()]);
        _clock.Advance(TimeSpan.FromSeconds(30));
        await HandleAsync();

        var snapshot = _insights.Snapshot();
        Assert.Equal((0, 1), (snapshot.TrendMisses, snapshot.TrendPending));
    }

    [Fact]
    public async Task A_trend_warning_with_no_limit_alert_after_thirty_seconds_is_a_miss()
    {
        await HandleAsync([Trend()]);
        _clock.Advance(TimeSpan.FromSeconds(30.5));
        await HandleAsync();

        var snapshot = _insights.Snapshot();
        Assert.Equal((0, 1, 0), (snapshot.TrendHits, snapshot.TrendMisses, snapshot.TrendPending));
        Assert.Equal([(1.0, "outcome=miss")], _recorder.Named("pump.trend.warnings"));
    }

    [Fact]
    public async Task A_second_warning_for_the_same_measurement_makes_the_first_a_miss()
    {
        await HandleAsync([Trend()]);
        _clock.Advance(TimeSpan.FromSeconds(10));
        await HandleAsync([Trend()]);

        var snapshot = _insights.Snapshot();
        Assert.Equal((1, 1), (snapshot.TrendMisses, snapshot.TrendPending));
    }

    [Theory]
    [InlineData("pressure rising 2.00 psi each second, on course to pass 100.0 in 5 s", AlertType.PressureHigh)]
    [InlineData("vibration rising 0.40 mm/s each second, on course to pass 7.1 in 9 s", AlertType.VibrationHigh)]
    [InlineData("bearing temperature rising 1.00 °C each second, on course to pass 95.0 in 9 s", AlertType.TemperatureHigh)]
    public void A_trend_warning_predicts_the_limit_alert_of_the_measurement_it_names(string detail, AlertType expected)
    {
        Assert.Equal(expected, AlertInsights.Predicted(Trend(detail)));
    }

    [Fact]
    public void An_alert_that_is_not_a_trend_warning_predicts_nothing()
    {
        Assert.Null(AlertInsights.Predicted(Vibration(AlertSeverity.Critical)));
    }

    [Fact]
    public async Task The_real_detector_s_pressure_warning_is_matched_to_its_pressure_alert()
    {
        // Pressure climbs 2 psi every half second from 70. The detector decides which readings alert, and
        // this checks the insights agree with it on the time between its warning and its first alert.
        var detector = new AlertDetector(new AlertOptions(), _clock);
        double? warnedAt = null;
        double? alertedAt = null;

        for (var i = 0; alertedAt is null && i < 40; i++)
        {
            var reading = new TelemetryReading("P-101", _clock.GetUtcNow(), 70.0 + 2.0 * i, 57.0, 300.0, 1.4, 42.0, i + 1);
            var stamp = _clock.GetTimestamp();
            var alerts = detector.Process(reading, stamp);
            await _insights.OnMessageHandledAsync(new MessageHandled(
                new TelemetryMessage.Reading(reading, stamp), alerts, [], detector.ActiveAlerts(), 0, new PipelineStats()));

            var seconds = i * 0.5;
            warnedAt ??= alerts.Any(a => a.Type == AlertType.TrendWarning) ? seconds : null;
            alertedAt ??= alerts.Any(a => a.Type == AlertType.PressureHigh) ? seconds : null;
            _clock.Advance(TimeSpan.FromSeconds(0.5));
        }

        Assert.NotNull(warnedAt);
        Assert.NotNull(alertedAt);
        var snapshot = _insights.Snapshot();
        Assert.Equal((1, 0, alertedAt - warnedAt), (snapshot.TrendHits, snapshot.TrendMisses, snapshot.LastLeadSeconds));
    }

    [Fact]
    public async Task An_active_alert_counts_as_unacknowledged_by_its_severity()
    {
        await HandleAsync(active:
        [
            Active(AlertType.FlowLow),
            Active(AlertType.VibrationHigh, AlertSeverity.Warning),
            Active(AlertType.PressureHigh, deviceId: "P-102"),
        ]);

        var snapshot = _insights.Snapshot();
        Assert.Equal((2, 1), (snapshot.UnacknowledgedCritical, snapshot.UnacknowledgedWarning));
        Assert.Equal(
            [(2.0, "severity=Critical"), (1.0, "severity=Warning")],
            _recorder.Observe("pump.alerts.unacknowledged"));
    }

    [Fact]
    public async Task The_active_gauge_counts_conditions_by_type_and_severity()
    {
        await HandleAsync(active: [Active(AlertType.FlowLow), Active(AlertType.FlowLow, deviceId: "P-102")]);

        Assert.Equal([(2.0, "type=FlowLow,severity=Critical")], _recorder.Observe("pump.alerts.active"));
    }

    [Fact]
    public async Task Acknowledging_records_how_long_the_alert_had_waited()
    {
        await HandleAsync(active: [Active(AlertType.FlowLow)]);
        _clock.Advance(TimeSpan.FromSeconds(6));

        _insights.Acknowledged("P-101", AlertType.FlowLow);

        var snapshot = _insights.Snapshot();
        Assert.Equal((1, 6.0, 0), (snapshot.Acknowledged, snapshot.AverageAcknowledgeSeconds, snapshot.UnacknowledgedCritical));
        Assert.Equal([(6.0, "severity=Critical")], _recorder.Named("pump.alerts.acknowledge.time"));
    }

    [Fact]
    public async Task Acknowledging_twice_counts_once()
    {
        await HandleAsync(active: [Active(AlertType.FlowLow)]);
        _clock.Advance(TimeSpan.FromSeconds(6));
        _insights.Acknowledged("P-101", AlertType.FlowLow);
        _clock.Advance(TimeSpan.FromSeconds(6));

        _insights.Acknowledged("P-101", AlertType.FlowLow);

        Assert.Equal(1, _insights.Snapshot().Acknowledged);
    }

    [Fact]
    public void Acknowledging_an_alert_that_is_not_active_counts_nothing()
    {
        _insights.Acknowledged("P-101", AlertType.FlowLow);

        Assert.Equal(0, _insights.Snapshot().Acknowledged);
    }

    [Fact]
    public async Task A_condition_that_clears_records_how_long_it_lasted()
    {
        await HandleAsync(active: [Active(AlertType.FlowLow)]);
        _clock.Advance(TimeSpan.FromSeconds(20));
        await HandleAsync(active: [Active(AlertType.FlowLow)]);
        _clock.Advance(TimeSpan.FromSeconds(5));
        await HandleAsync();

        var snapshot = _insights.Snapshot();
        Assert.Equal((1, 25.0, 0), (snapshot.ConditionsEnded, snapshot.AverageConditionSeconds, snapshot.UnacknowledgedCritical));
        Assert.Equal([(25.0, "type=FlowLow")], _recorder.Named("pump.alerts.duration"));
    }

    [Fact]
    public async Task A_condition_that_eases_to_a_warning_is_counted_as_a_warning_and_keeps_its_start()
    {
        await HandleAsync(active: [Active(AlertType.VibrationHigh)]);
        _clock.Advance(TimeSpan.FromSeconds(10));
        await HandleAsync(active: [Active(AlertType.VibrationHigh, AlertSeverity.Warning)]);
        _clock.Advance(TimeSpan.FromSeconds(10));
        var eased = _insights.Snapshot();
        await HandleAsync();

        Assert.Equal((0, 1), (eased.UnacknowledgedCritical, eased.UnacknowledgedWarning));
        Assert.Equal(20.0, _insights.Snapshot().AverageConditionSeconds);
    }

    [Fact]
    public async Task The_end_of_a_run_forgets_what_was_open_and_keeps_the_totals()
    {
        await HandleAsync([Trend()]);
        _clock.Advance(TimeSpan.FromSeconds(8));
        await HandleAsync([Vibration(AlertSeverity.Critical), Trend()], [Active(AlertType.VibrationHigh)]);

        _insights.OnShutdownStep(ShutdownStep.ConsumerDrained);

        Assert.Equal(new InsightsDto(1, 0, 0, 8.0, 8.0, 0, null, 0, 0, 0, null), _insights.Snapshot());
    }
}
