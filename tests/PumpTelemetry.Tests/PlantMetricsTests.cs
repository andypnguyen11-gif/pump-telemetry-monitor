using PumpTelemetry.Alerts;
using PumpTelemetry.Dashboard.Metrics;
using PumpTelemetry.Models;
using PumpTelemetry.Pipeline;

namespace PumpTelemetry.Tests;

public class PlantMetricsTests : IDisposable
{
    private static readonly DateTimeOffset Start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private readonly PlantMetrics _metrics = new(new AlertOptions());
    private readonly MeterRecorder _recorder;

    public PlantMetricsTests() => _recorder = new MeterRecorder(_metrics.Meter);

    public void Dispose()
    {
        _recorder.Dispose();
        _metrics.Dispose();
    }

    private static MessageHandled Reading(string deviceId, double pressure, double temperature, double flow, double vibration, double current) => new(
        new TelemetryMessage.Reading(new TelemetryReading(deviceId, Start, pressure, temperature, flow, vibration, current, 1), 0),
        [],
        [],
        [],
        0,
        new PipelineStats());

    [Theory]
    [InlineData("pump.pressure", 75.0)]
    [InlineData("pump.temperature", 57.0)]
    [InlineData("pump.flow", 300.0)]
    [InlineData("pump.vibration", 1.42)]
    [InlineData("pump.motor.current", 42.0)]
    public async Task Each_measurement_of_the_last_reading_is_a_gauge_for_its_device(string name, double expected)
    {
        await _metrics.OnMessageHandledAsync(Reading("P-101", 75.0, 57.0, 300.0, 1.42, 42.0));

        Assert.Equal([(expected, "device=P-101")], _recorder.Observe(name));
    }

    [Fact]
    public async Task A_later_reading_replaces_the_earlier_one()
    {
        await _metrics.OnMessageHandledAsync(Reading("P-101", 75.0, 57.0, 300.0, 1.42, 42.0));
        await _metrics.OnMessageHandledAsync(Reading("P-101", 90.0, 57.0, 300.0, 1.42, 42.0));

        Assert.Equal([(90.0, "device=P-101")], _recorder.Observe("pump.pressure"));
    }

    [Fact]
    public async Task Headroom_is_the_distance_to_each_critical_limit_as_a_percentage_of_it()
    {
        // The limits are 100 psi, 7.1 mm/s, 95 °C, and 150 gpm.
        await _metrics.OnMessageHandledAsync(Reading("P-101", 75.0, 57.0, 300.0, 1.42, 42.0));

        var headroom = _recorder.Observe("pump.limit.headroom");

        Assert.Equal(
            [
                (25.0, "device=P-101,measure=pressure"),
                (80.0, "device=P-101,measure=vibration"),
                (40.0, "device=P-101,measure=temperature"),
                (100.0, "device=P-101,measure=flow"),
            ],
            headroom.Select(h => (Math.Round(h.Value, 9), h.Tags)).ToArray());
    }

    [Fact]
    public async Task A_tick_changes_nothing()
    {
        await _metrics.OnMessageHandledAsync(new MessageHandled(new TelemetryMessage.Tick(0), [], [], [], 0, new PipelineStats()));

        Assert.Empty(_recorder.Observe("pump.pressure"));
    }

    [Fact]
    public async Task The_gauges_are_empty_once_the_run_has_ended()
    {
        await _metrics.OnMessageHandledAsync(Reading("P-101", 75.0, 57.0, 300.0, 1.42, 42.0));

        _metrics.OnShutdownStep(ShutdownStep.ConsumerDrained);

        Assert.Empty(_recorder.Observe("pump.pressure"));
    }
}

public class HeadroomTests
{
    [Theory]
    [InlineData(75.0, 100.0, 25.0)]
    [InlineData(100.0, 100.0, 0.0)]
    [InlineData(130.0, 100.0, -30.0)]
    [InlineData(-500.0, 100.0, 100.0)]
    [InlineData(900.0, 100.0, -100.0)]
    public void Under_a_limit(double value, double limit, double expected) =>
        Assert.Equal(expected, Headroom.Under(value, limit));

    [Theory]
    [InlineData(180.0, 150.0, 20.0)]
    [InlineData(150.0, 150.0, 0.0)]
    [InlineData(75.0, 150.0, -50.0)]
    [InlineData(400.0, 150.0, 100.0)]
    public void Over_a_limit(double value, double limit, double expected) =>
        Assert.Equal(expected, Headroom.Over(value, limit));
}
