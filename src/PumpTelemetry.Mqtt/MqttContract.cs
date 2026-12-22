using System.Buffers;
using System.Text.Json;
using PumpTelemetry.Models;
using PumpTelemetry.Simulation;

namespace PumpTelemetry.Mqtt;

/// <summary>Where the broker is.</summary>
public sealed record MqttEndpoint(string Host, int Port = 1883);

/// <summary>
/// What the device process and the host agree on: the topic names and what a message on each one holds.
/// A device publishes its readings to pumps/{deviceId}/readings as JSON, and listens on
/// pumps/{deviceId}/commands for the name of a fault to apply.
/// </summary>
public static class MqttContract
{
    public const string AllReadings = "pumps/+/readings";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static string ReadingsTopic(string deviceId) => $"pumps/{deviceId}/readings";

    public static string CommandsTopic(string deviceId) => $"pumps/{deviceId}/commands";

    public static byte[] Serialize(TelemetryReading reading) => JsonSerializer.SerializeToUtf8Bytes(reading, Json);

    /// <summary>
    /// Null when the payload is not a usable reading. Anything can publish to a broker, so a payload is
    /// checked here instead of being trusted.
    /// </summary>
    public static TelemetryReading? ParseReading(ReadOnlySequence<byte> payload)
    {
        try
        {
            var reader = new Utf8JsonReader(payload);
            var reading = JsonSerializer.Deserialize<TelemetryReading>(ref reader, Json);
            return reading is { DeviceId.Length: > 0 } && double.IsFinite(reading.Pressure) && double.IsFinite(reading.Temperature)
                ? reading
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static string CommandFor(DeviceFault fault) => fault switch
    {
        DeviceFault.PressureSpike => "spike",
        DeviceFault.SequenceSwap => "swap",
        DeviceFault.Silence => "silence",
        _ => throw new ArgumentOutOfRangeException(nameof(fault), fault, "Unknown fault"),
    };

    /// <summary>Null when the text is not one of the three fault names.</summary>
    public static DeviceFault? ParseCommand(string command) => command switch
    {
        "spike" => DeviceFault.PressureSpike,
        "swap" => DeviceFault.SequenceSwap,
        "silence" => DeviceFault.Silence,
        _ => null,
    };
}
