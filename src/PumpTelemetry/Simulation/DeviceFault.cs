namespace PumpTelemetry.Simulation;

/// <summary>
/// A fault that can be asked for once, on top of whatever the device's profile schedules.
/// The first three change one reading or one delay. The last four are machine faults that unfold over
/// time: see <see cref="PumpModel"/> for what each one does to the pump.
/// </summary>
public enum DeviceFault
{
    PressureSpike,
    SequenceSwap,
    Silence,
    BearingWear,
    Cavitation,
    BlockedDischarge,
    DryRun,
}
