namespace PumpTelemetry.Models;

/// <summary>
/// One set of measurements from one pump. SequenceNumber increases by one per reading on a healthy device.
/// Pressure is the discharge pressure in psi, Temperature the bearing temperature in °C, Flow in gallons
/// a minute, Vibration in mm/s RMS at the bearing housing, and MotorCurrent in amps.
/// </summary>
public sealed record TelemetryReading(
    string DeviceId,
    DateTimeOffset Timestamp,
    double Pressure,
    double Temperature,
    double Flow,
    double Vibration,
    double MotorCurrent,
    long SequenceNumber);
