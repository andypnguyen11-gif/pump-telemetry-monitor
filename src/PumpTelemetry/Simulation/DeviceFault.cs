namespace PumpTelemetry.Simulation;

/// <summary>A fault that can be asked for once, on top of whatever the device's profile schedules.</summary>
public enum DeviceFault
{
    PressureSpike,
    SequenceSwap,
    Silence,
}
