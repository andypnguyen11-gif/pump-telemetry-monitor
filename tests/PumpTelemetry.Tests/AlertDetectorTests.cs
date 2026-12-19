using PumpTelemetry.Alerts;
using PumpTelemetry.Models;

namespace PumpTelemetry.Tests;

public class AlertDetectorTests
{
    private static readonly DateTimeOffset Start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private readonly AlertDetector _detector = new(new AlertOptions());

    private static TelemetryReading Reading(string deviceId, long sequence, double pressure = 50.0) =>
        new(deviceId, Start.AddSeconds(sequence), pressure, Temperature: 40.0, sequence);

    [Fact]
    public void Pressure_above_threshold_raises_PressureHigh()
    {
        var alerts = _detector.Process(Reading("pump-1", sequence: 1, pressure: 100.1));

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
        var alerts = _detector.Process(Reading("pump-1", sequence: 1, pressure));

        Assert.Empty(alerts);
    }

    [Fact]
    public void Pressure_threshold_comes_from_options()
    {
        var detector = new AlertDetector(new AlertOptions { PressureThreshold = 60.0 });

        var alerts = detector.Process(Reading("pump-1", sequence: 1, pressure: 60.5));

        Assert.Equal(AlertType.PressureHigh, Assert.Single(alerts).Type);
    }

    [Fact]
    public void In_order_readings_do_not_alert()
    {
        Assert.Empty(_detector.Process(Reading("pump-1", 1)));
        Assert.Empty(_detector.Process(Reading("pump-1", 2)));
        Assert.Empty(_detector.Process(Reading("pump-1", 3)));
    }

    [Fact]
    public void Lower_sequence_number_raises_OutOfOrder()
    {
        _detector.Process(Reading("pump-1", 1));
        _detector.Process(Reading("pump-1", 3));

        var alerts = _detector.Process(Reading("pump-1", 2));

        var alert = Assert.Single(alerts);
        Assert.Equal(AlertType.OutOfOrder, alert.Type);
        Assert.Equal("pump-1", alert.DeviceId);
    }

    [Fact]
    public void Duplicate_sequence_number_raises_OutOfOrder()
    {
        _detector.Process(Reading("pump-1", 1));

        var alerts = _detector.Process(Reading("pump-1", 1));

        Assert.Equal(AlertType.OutOfOrder, Assert.Single(alerts).Type);
    }

    [Fact]
    public void Gap_in_sequence_does_not_alert()
    {
        _detector.Process(Reading("pump-1", 5));

        var alerts = _detector.Process(Reading("pump-1", 8));

        Assert.Empty(alerts);
    }

    [Fact]
    public void Late_reading_does_not_lower_the_highest_sequence_seen()
    {
        _detector.Process(Reading("pump-1", 2));
        _detector.Process(Reading("pump-1", 10));
        _detector.Process(Reading("pump-1", 3));

        Assert.Equal(AlertType.OutOfOrder, Assert.Single(_detector.Process(Reading("pump-1", 4))).Type);
        Assert.Empty(_detector.Process(Reading("pump-1", 11)));
    }

    [Fact]
    public void Devices_keep_independent_sequence_state()
    {
        _detector.Process(Reading("pump-1", 5));

        var alerts = _detector.Process(Reading("pump-2", 1));

        Assert.Empty(alerts);
    }

    [Fact]
    public void One_reading_can_raise_both_alerts()
    {
        _detector.Process(Reading("pump-1", 2));

        var alerts = _detector.Process(Reading("pump-1", 1, pressure: 150.0));

        Assert.Equal([AlertType.PressureHigh, AlertType.OutOfOrder], alerts.Select(a => a.Type));
    }
}
