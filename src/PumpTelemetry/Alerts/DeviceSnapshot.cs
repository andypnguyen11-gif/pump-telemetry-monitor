namespace PumpTelemetry.Alerts;

/// <summary>What the detector knows about one device at one moment. A copy, so reading it cannot change the detector.</summary>
public sealed record DeviceSnapshot(string DeviceId, long HighestSequence, TimeSpan QuietFor, bool SilenceAlerted);
