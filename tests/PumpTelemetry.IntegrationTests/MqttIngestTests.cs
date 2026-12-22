using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using MQTTnet;
using PumpTelemetry.Dashboard;
using PumpTelemetry.Models;
using PumpTelemetry.Mqtt;
using PumpTelemetry.Simulation;

namespace PumpTelemetry.IntegrationTests;

[Collection(MosquittoCollection.Name)]
public class MqttIngestTests(MosquittoFixture mosquitto)
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private static DeviceSimulator Simulator(string deviceId) =>
        new(new DeviceProfile { DeviceId = deviceId, Seed = 1 }, TimeProvider.System);

    /// <summary>Reads the channel until a reading matches, and returns it.</summary>
    private static async Task<TelemetryReading> ReadUntilAsync(ChannelReader<TelemetryMessage> reader, Func<TelemetryReading, bool> matches)
    {
        using var timeout = new CancellationTokenSource(Timeout);
        while (true)
        {
            if (await reader.ReadAsync(timeout.Token) is TelemetryMessage.Reading { Value: var reading } && matches(reading))
            {
                return reading;
            }
        }
    }

    [Fact]
    public async Task A_reading_a_device_publishes_reaches_the_channel()
    {
        using var stop = new CancellationTokenSource();
        var channel = Channel.CreateUnbounded<TelemetryMessage>();
        await using var source = new MqttReadingSource(mosquitto.Endpoint, TimeProvider.System);
        var ingest = source.RunAsync(channel.Writer, stop.Token);
        var device = new MqttDevicePublisher(Simulator("pump-a"), mosquitto.Endpoint, TimeProvider.System).RunAsync(stop.Token);

        var reading = await ReadUntilAsync(channel.Reader, r => r.DeviceId == "pump-a");
        await stop.CancelAsync();
        await Task.WhenAll(ingest, device).WaitAsync(Timeout);

        // The device's own range, which shows the values made the trip and were not defaulted.
        Assert.InRange(reading.Pressure, 60.0, 90.0);
        Assert.InRange(reading.Temperature, 35.0, 55.0);
        Assert.True(reading.SequenceNumber >= 1);
    }

    [Fact]
    public async Task A_fault_request_travels_back_to_the_device()
    {
        using var stop = new CancellationTokenSource();
        var channel = Channel.CreateUnbounded<TelemetryMessage>();
        await using var source = new MqttReadingSource(mosquitto.Endpoint, TimeProvider.System);
        var ingest = source.RunAsync(channel.Writer, stop.Token);
        var device = new MqttDevicePublisher(Simulator("pump-b"), mosquitto.Endpoint, TimeProvider.System).RunAsync(stop.Token);

        // A first reading shows both ends are connected, so the request has somewhere to go.
        await ReadUntilAsync(channel.Reader, r => r.DeviceId == "pump-b");
        var sent = await source.RequestFaultAsync("pump-b", DeviceFault.PressureSpike);
        var spike = await ReadUntilAsync(channel.Reader, r => r.DeviceId == "pump-b" && r.Pressure > 100.0);
        await stop.CancelAsync();
        await Task.WhenAll(ingest, device).WaitAsync(Timeout);

        Assert.True(sent);
        Assert.Equal(130.0, spike.Pressure);
    }

    [Fact]
    public async Task A_payload_that_is_not_a_reading_is_counted_and_skipped()
    {
        using var stop = new CancellationTokenSource();
        var channel = Channel.CreateUnbounded<TelemetryMessage>();
        await using var source = new MqttReadingSource(mosquitto.Endpoint, TimeProvider.System);
        var ingest = source.RunAsync(channel.Writer, stop.Token);
        var device = new MqttDevicePublisher(Simulator("pump-c"), mosquitto.Endpoint, TimeProvider.System).RunAsync(stop.Token);
        await ReadUntilAsync(channel.Reader, r => r.DeviceId == "pump-c");

        using var stranger = new MqttClientFactory().CreateMqttClient();
        await stranger.ConnectAsync(
            new MqttClientOptionsBuilder().WithTcpServer(mosquitto.Endpoint.Host, mosquitto.Endpoint.Port).Build());
        await stranger.PublishStringAsync(MqttContract.ReadingsTopic("pump-c"), "not a reading");
        var marker = new TelemetryReading("pump-marker", DateTimeOffset.UnixEpoch, 1.0, 1.0, 1.0, 1.0, 1.0, 1);
        await stranger.PublishBinaryAsync(MqttContract.ReadingsTopic("pump-marker"), MqttContract.Serialize(marker));

        // The broker keeps one client's messages in order, so once the marker is here the bad payload has been seen.
        var arrived = await ReadUntilAsync(channel.Reader, r => r.DeviceId == "pump-marker");
        await stop.CancelAsync();
        await Task.WhenAll(ingest, device).WaitAsync(Timeout);

        Assert.Equal(marker, arrived);
        Assert.Equal(1, source.Rejected);
    }

    [Fact]
    public async Task The_host_handles_readings_that_arrive_over_mqtt()
    {
        using var stop = new CancellationTokenSource();
        var app = DashboardHost.Build([], new HostSettings { Url = "http://127.0.0.1:0", Mqtt = mosquitto.Endpoint });
        await app.StartAsync().WaitAsync(Timeout);
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        using var client = new HttpClient { BaseAddress = new Uri(address), Timeout = Timeout };
        using var events = app.Services.GetRequiredService<EventBroadcaster>().Subscribe();
        var device = new MqttDevicePublisher(Simulator("P-101A"), mosquitto.Endpoint, TimeProvider.System).RunAsync(stop.Token);

        string? deviceId = null;
        using (var timeout = new CancellationTokenSource(Timeout))
        {
            while (deviceId is null)
            {
                var json = JsonDocument.Parse(await events.Reader.ReadAsync(timeout.Token)).RootElement;
                if (json.GetProperty("type").GetString() == "message-handled" && json.GetProperty("kind").GetString() == "reading")
                {
                    deviceId = json.GetProperty("reading").GetProperty("deviceId").GetString();
                }
            }
        }

        var state = JsonDocument.Parse(await client.GetStringAsync("/api/state")).RootElement;
        var fault = await client.PostAsync("/api/devices/P-101A/faults/spike", null);
        await stop.CancelAsync();
        await device.WaitAsync(Timeout);
        await app.StopAsync().WaitAsync(Timeout);
        await app.DisposeAsync();

        Assert.Equal("P-101A", deviceId);
        Assert.Equal("mqtt", state.GetProperty("ingest").GetString());
        Assert.Equal(System.Net.HttpStatusCode.Accepted, fault.StatusCode);
    }
}
