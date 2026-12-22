using System.Buffers;
using System.Text;
using PumpTelemetry.Models;
using PumpTelemetry.Mqtt;
using PumpTelemetry.Simulation;

namespace PumpTelemetry.Tests;

public class MqttContractTests
{
    private static ReadOnlySequence<byte> Payload(string text) => new(Encoding.UTF8.GetBytes(text));

    [Fact]
    public void A_reading_survives_the_trip_through_its_payload()
    {
        var reading = new TelemetryReading("pump-2", new DateTimeOffset(2026, 1, 1, 12, 0, 0, 123, TimeSpan.Zero), 74.25, 41.5, 398.5, 1.25, 41.75, 17);

        var parsed = MqttContract.ParseReading(new ReadOnlySequence<byte>(MqttContract.Serialize(reading)));

        Assert.Equal(reading, parsed);
    }

    [Fact]
    public void The_payload_is_json_with_camel_case_names()
    {
        var reading = new TelemetryReading("pump-2", new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero), 74.25, 41.5, 398.5, 1.25, 41.75, 17);

        var json = Encoding.UTF8.GetString(MqttContract.Serialize(reading));

        Assert.Equal(
            """{"deviceId":"pump-2","timestamp":"2026-01-01T12:00:00+00:00","pressure":74.25,"temperature":41.5,"flow":398.5,"vibration":1.25,"motorCurrent":41.75,"sequenceNumber":17}""",
            json);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("""{"deviceId":"","timestamp":"2026-01-01T12:00:00+00:00","pressure":70,"temperature":40,"sequenceNumber":1}""")]
    [InlineData("""{"deviceId":"pump-1","timestamp":"yesterday","pressure":70,"temperature":40,"sequenceNumber":1}""")]
    [InlineData("""{"deviceId":"pump-1","timestamp":"2026-01-01T12:00:00+00:00","pressure":"high","temperature":40,"sequenceNumber":1}""")]
    [InlineData("""{"deviceId":"pump-1","timestamp":"2026-01-01T12:00:00+00:00","pressure":70,"temperature":40,"flow":"fast","vibration":1,"motorCurrent":42,"sequenceNumber":1}""")]
    public void A_payload_that_is_not_a_usable_reading_is_rejected(string payload)
    {
        Assert.Null(MqttContract.ParseReading(Payload(payload)));
    }

    [Fact]
    public void Topics_are_named_after_the_device()
    {
        Assert.Equal("pumps/pump-3/readings", MqttContract.ReadingsTopic("pump-3"));
        Assert.Equal("pumps/pump-3/commands", MqttContract.CommandsTopic("pump-3"));
    }

    [Theory]
    [InlineData(DeviceFault.PressureSpike, "spike")]
    [InlineData(DeviceFault.SequenceSwap, "swap")]
    [InlineData(DeviceFault.Silence, "silence")]
    [InlineData(DeviceFault.BearingWear, "bearing-wear")]
    [InlineData(DeviceFault.Cavitation, "cavitation")]
    [InlineData(DeviceFault.BlockedDischarge, "blocked-discharge")]
    [InlineData(DeviceFault.DryRun, "dry-run")]
    public void Each_fault_has_a_command_that_parses_back_to_it(DeviceFault fault, string command)
    {
        Assert.Equal(command, MqttContract.CommandFor(fault));
        Assert.Equal(fault, MqttContract.ParseCommand(command));
    }

    [Fact]
    public void An_unknown_command_is_ignored()
    {
        Assert.Null(MqttContract.ParseCommand("explode"));
    }
}

public class MqttReadingSourceTests
{
    [Fact]
    public async Task A_fault_request_with_no_broker_connection_reports_that_nothing_was_sent()
    {
        await using var source = new MqttReadingSource(new MqttEndpoint("127.0.0.1", 1), TimeProvider.System);

        var sent = await source.RequestFaultAsync("pump-1", DeviceFault.PressureSpike);

        Assert.False(sent);
    }
}
