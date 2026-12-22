using PumpTelemetry.Simulation;

namespace PumpTelemetry.Tests;

public class PumpModelTests
{
    private static readonly PumpSpec Spec = new() { DesignPressure = 75.0, DesignFlow = 400.0, FullLoadCurrent = 42.0 };

    private static PumpSignals At(DeviceFault scenario, double seconds) =>
        PumpModel.Signals(Spec, scenario, TimeSpan.FromSeconds(seconds));

    private static void AssertSignals(PumpSignals expected, PumpSignals actual)
    {
        Assert.Equal(expected.Pressure, actual.Pressure, precision: 3);
        Assert.Equal(expected.Temperature, actual.Temperature, precision: 3);
        Assert.Equal(expected.Flow, actual.Flow, precision: 3);
        Assert.Equal(expected.Vibration, actual.Vibration, precision: 3);
        Assert.Equal(expected.MotorCurrent, actual.MotorCurrent, precision: 3);
        Assert.Equal(expected.Roughness, actual.Roughness, precision: 3);
    }

    private static readonly PumpSignals DesignPoint = new(Pressure: 75.0, Temperature: 45.0, Flow: 400.0, Vibration: 1.0, MotorCurrent: 42.0);

    private static PumpSignals StoppedAt(double temperature) =>
        new(Pressure: 7.5, Temperature: temperature, Flow: 0.0, Vibration: 0.0, MotorCurrent: 0.0);

    [Fact]
    public void A_healthy_pump_runs_at_its_design_point()
    {
        AssertSignals(DesignPoint, PumpModel.Healthy(Spec));
    }

    [Fact]
    public void A_different_pump_runs_at_its_own_design_point()
    {
        var spec = new PumpSpec { DesignPressure = 78.0, DesignFlow = 520.0, FullLoadCurrent = 61.0 };

        AssertSignals(DesignPoint with { Pressure = 78.0, Flow = 520.0, MotorCurrent = 61.0 }, PumpModel.Healthy(spec));
    }

    [Theory]
    [InlineData(DeviceFault.BearingWear)]
    [InlineData(DeviceFault.Cavitation)]
    [InlineData(DeviceFault.BlockedDischarge)]
    [InlineData(DeviceFault.DryRun)]
    public void Every_machine_fault_starts_from_the_design_point(DeviceFault scenario)
    {
        AssertSignals(DesignPoint, At(scenario, 0.0));
    }

    [Theory]
    [InlineData(DeviceFault.BearingWear, 70)]
    [InlineData(DeviceFault.Cavitation, 45)]
    [InlineData(DeviceFault.BlockedDischarge, 35)]
    [InlineData(DeviceFault.DryRun, 45)]
    public void Every_machine_fault_ends_with_a_healthy_pump(DeviceFault scenario, int seconds)
    {
        Assert.Equal(TimeSpan.FromSeconds(seconds), PumpModel.Duration(scenario));
        AssertSignals(DesignPoint, At(scenario, seconds));
    }

    [Theory]
    [InlineData(DeviceFault.PressureSpike)]
    [InlineData(DeviceFault.SequenceSwap)]
    [InlineData(DeviceFault.Silence)]
    public void The_other_faults_have_no_duration_and_leave_the_pump_healthy(DeviceFault fault)
    {
        Assert.Null(PumpModel.Duration(fault));
        AssertSignals(DesignPoint, At(fault, 10.0));
    }

    [Fact]
    public void Halfway_through_bearing_wear_vibration_has_tripled_and_heat_has_barely_begun()
    {
        // Vibration is e^(2.2 x 0.5). Temperature has risen by 55 x 0.5³, and current by 15% x 0.5².
        AssertSignals(
            DesignPoint with { Vibration = 3.004166, Temperature = 51.875, MotorCurrent = 43.575 },
            At(DeviceFault.BearingWear, 27.5));
    }

    [Fact]
    public void Bearing_wear_trips_the_pump_at_100_degrees_after_55_seconds()
    {
        AssertSignals(StoppedAt(100.0), At(DeviceFault.BearingWear, 55.0));
    }

    [Fact]
    public void Full_cavitation_costs_a_fifth_of_the_flow_and_pressure_and_makes_both_erratic()
    {
        var expected = new PumpSignals(
            Pressure: 60.245902,
            Temperature: 50.0,
            Flow: 327.934439,
            Vibration: 6.0,
            MotorCurrent: 37.838286,
            Roughness: 7.0);

        AssertSignals(expected, At(DeviceFault.Cavitation, 15.0));
        AssertSignals(expected, At(DeviceFault.Cavitation, 34.0));
    }

    [Fact]
    public void Cavitation_is_half_as_bad_halfway_through_its_recovery()
    {
        var recovering = At(DeviceFault.Cavitation, 40.0);

        Assert.Equal(3.5, recovering.Vibration, precision: 3);
        Assert.Equal(4.0, recovering.Roughness, precision: 3);
    }

    [Fact]
    public void A_closing_discharge_valve_raises_pressure_and_cuts_flow_and_current()
    {
        // Valve 24% open. The pump has climbed its curve to 1.4065 of design pressure at 31% of design flow.
        AssertSignals(
            new PumpSignals(Pressure: 105.488957, Temperature: 51.4, Flow: 124.338531, Vibration: 2.033731, MotorCurrent: 26.080550),
            At(DeviceFault.BlockedDischarge, 20.0));
    }

    [Fact]
    public void A_blocked_discharge_trips_the_pump_after_22_seconds()
    {
        AssertSignals(StoppedAt(53.0), At(DeviceFault.BlockedDischarge, 22.0));
    }

    [Fact]
    public void A_dry_pump_moves_nothing_draws_little_and_heats_up()
    {
        // 16 seconds dry at 1.4 degrees a second. The motor draws 70% of its no flow current.
        AssertSignals(
            new PumpSignals(Pressure: 7.5, Temperature: 67.4, Flow: 0.0, Vibration: 3.5, MotorCurrent: 13.23),
            At(DeviceFault.DryRun, 20.0));
    }

    [Fact]
    public void A_dry_run_trips_the_pump_after_40_seconds()
    {
        AssertSignals(StoppedAt(95.4), At(DeviceFault.DryRun, 40.0));
    }
}
