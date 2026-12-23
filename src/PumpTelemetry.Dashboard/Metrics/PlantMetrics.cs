using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using PumpTelemetry.Alerts;
using PumpTelemetry.Models;
using PumpTelemetry.Pipeline;

namespace PumpTelemetry.Dashboard.Metrics;

/// <summary>
/// The pumps' own measurements as metrics: the last reading from each pump, and how far each value is
/// from its limit. <see cref="PipelineMetrics"/> says how the pipeline is doing; this says how the plant is.
/// </summary>
public sealed class PlantMetrics : IPipelineObserver, IDisposable
{
    // Written by the consumer and read by whichever thread collects the metrics, so it is a concurrent collection.
    private readonly ConcurrentDictionary<string, TelemetryReading> _latest = new();

    public PlantMetrics(AlertOptions options)
    {
        Meter = new Meter(PipelineMetrics.MeterName);

        Gauge("pump.pressure", "psi", "Discharge pressure in the last reading.", reading => reading.Pressure);
        Gauge("pump.temperature", "Cel", "Bearing temperature in the last reading.", reading => reading.Temperature);
        Gauge("pump.flow", "gal/min", "Flow in the last reading.", reading => reading.Flow);
        Gauge("pump.vibration", "mm/s", "Vibration at the bearing housing in the last reading.", reading => reading.Vibration);
        Gauge("pump.motor.current", "A", "Motor current in the last reading.", reading => reading.MotorCurrent);

        Meter.CreateObservableGauge(
            "pump.limit.headroom",
            () => _latest.Values.SelectMany(reading => (Measurement<double>[])
            [
                Measure(Headroom.Under(reading.Pressure, options.PressureThreshold), reading.DeviceId, "pressure"),
                Measure(Headroom.Under(reading.Vibration, options.VibrationCritical), reading.DeviceId, "vibration"),
                Measure(Headroom.Under(reading.Temperature, options.TemperatureCritical), reading.DeviceId, "temperature"),
                Measure(Headroom.Over(reading.Flow, options.FlowLowThreshold), reading.DeviceId, "flow"),
            ]),
            "%",
            "How far the last reading is from its critical limit, as a percentage of the limit. Zero is at the limit.");
    }

    public Meter Meter { get; }

    public ValueTask OnMessageHandledAsync(MessageHandled handled)
    {
        if (handled.Message is TelemetryMessage.Reading { Value: var reading })
        {
            _latest[reading.DeviceId] = reading;
        }

        return ValueTask.CompletedTask;
    }

    public void OnReadingDropped(TelemetryReading reading)
    {
    }

    public void OnShutdownStep(ShutdownStep step)
    {
        // A stopped pump has no current reading, and a gauge that kept its last value would say otherwise.
        if (step == ShutdownStep.ConsumerDrained)
        {
            _latest.Clear();
        }
    }

    public void Dispose() => Meter.Dispose();

    private void Gauge(string name, string unit, string description, Func<TelemetryReading, double> value) =>
        Meter.CreateObservableGauge(
            name,
            () => _latest.Values.Select(reading => new Measurement<double>(
                value(reading),
                new KeyValuePair<string, object?>("device", reading.DeviceId))),
            unit,
            description);

    private static Measurement<double> Measure(double percent, string deviceId, string measure) => new(
        percent,
        new KeyValuePair<string, object?>("device", deviceId),
        new KeyValuePair<string, object?>("measure", measure));
}
