using Microsoft.Extensions.Time.Testing;
using PumpTelemetry.Alerts;
using PumpTelemetry.Models;
using PumpTelemetry.Simulation;

namespace PumpTelemetry.Tests;

/// <summary>
/// Each machine fault, run from a seeded simulator through the detector. The fake clock only supplies
/// timestamps: it is moved on by the delay the simulator asks for, and nothing waits.
/// </summary>
public class MachineFaultAlertTests
{
    // A run of high pressure alerts is written once, because how many readings fall in it depends on the seed.
    private static List<(AlertType, AlertSeverity)> Run(int seed, DeviceFault? fault, int readings)
    {
        var clock = new FakeTimeProvider();
        var simulator = new DeviceSimulator(new DeviceProfile { DeviceId = "P-101A", Seed = seed }, clock);
        var detector = new AlertDetector(new AlertOptions(), clock);
        var raised = new List<(AlertType, AlertSeverity)>();

        for (var reading = 0; reading < readings; reading++)
        {
            // A few healthy readings first, so the fault begins on a pump the detector already knows.
            if (reading == 20 && fault is { } requested)
            {
                simulator.RequestFault(requested);
            }

            var message = simulator.NextMessage();
            foreach (var alert in detector.Process(message.Value, message.ReceivedTimestamp))
            {
                var entry = (alert.Type, alert.Severity);
                if (alert.Type != AlertType.PressureHigh || raised.Count == 0 || raised[^1] != entry)
                {
                    raised.Add(entry);
                }
            }

            clock.Advance(simulator.NextDelay());
        }

        return raised;
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void A_healthy_pump_raises_nothing_in_5000_readings(int seed)
    {
        Assert.Empty(Run(seed, fault: null, readings: 5_000));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Bearing_wear_is_warned_of_twice_before_either_critical_limit(int seed)
    {
        Assert.Equal(
            [
                (AlertType.VibrationHigh, AlertSeverity.Warning),
                (AlertType.TrendWarning, AlertSeverity.Warning),
                (AlertType.TrendWarning, AlertSeverity.Warning),
                (AlertType.TemperatureHigh, AlertSeverity.Warning),
                (AlertType.VibrationHigh, AlertSeverity.Critical),
                (AlertType.TemperatureHigh, AlertSeverity.Critical),
                (AlertType.FlowLow, AlertSeverity.Critical),
            ],
            Run(seed, DeviceFault.BearingWear, readings: 400));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Cavitation_raises_a_vibration_warning_and_a_trend_warning(int seed)
    {
        Assert.Equal(
            [
                (AlertType.VibrationHigh, AlertSeverity.Warning),
                (AlertType.TrendWarning, AlertSeverity.Warning),
            ],
            Run(seed, DeviceFault.Cavitation, readings: 400));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void A_blocked_discharge_is_warned_of_before_pressure_passes_the_threshold(int seed)
    {
        // Low flow arrives partway through the run of high pressure, which is why that run appears twice.
        Assert.Equal(
            [
                (AlertType.TrendWarning, AlertSeverity.Warning),
                (AlertType.PressureHigh, AlertSeverity.Critical),
                (AlertType.FlowLow, AlertSeverity.Critical),
                (AlertType.PressureHigh, AlertSeverity.Critical),
            ],
            Run(seed, DeviceFault.BlockedDischarge, readings: 400));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void A_dry_run_raises_low_flow_at_once_and_then_the_temperature_alerts(int seed)
    {
        Assert.Equal(
            [
                (AlertType.FlowLow, AlertSeverity.Critical),
                (AlertType.TemperatureHigh, AlertSeverity.Warning),
                (AlertType.TemperatureHigh, AlertSeverity.Critical),
            ],
            Run(seed, DeviceFault.DryRun, readings: 400));
    }
}
