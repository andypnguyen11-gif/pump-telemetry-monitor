using System.Text;
using MQTTnet;
using MQTTnet.Protocol;
using PumpTelemetry.Simulation;

namespace PumpTelemetry.Mqtt;

/// <summary>
/// The device's end of the broker: one simulated pump that publishes its readings instead of writing
/// them to a channel. It uses the same simulator as the in-process run, so the readings and the faults
/// are the same. Only the transport differs.
/// </summary>
public sealed class MqttDevicePublisher(DeviceSimulator simulator, MqttEndpoint endpoint, TimeProvider timeProvider)
{
    private static readonly TimeSpan RetryEvery = TimeSpan.FromSeconds(2);

    /// <summary>Publishes readings until cancelled, reconnecting whenever the broker goes away.</summary>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        using var client = new MqttClientFactory().CreateMqttClient();
        client.ApplicationMessageReceivedAsync += received =>
        {
            var command = Encoding.UTF8.GetString(received.ApplicationMessage.Payload);
            if (MqttContract.ParseCommand(command) is { } fault)
            {
                simulator.RequestFault(fault);
            }

            return Task.CompletedTask;
        };

        var options = new MqttClientOptionsBuilder()
            .WithTcpServer(endpoint.Host, endpoint.Port)
            .WithClientId($"{simulator.DeviceId}-{Guid.NewGuid():N}")
            .Build();

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                if (!client.IsConnected && !await TryConnectAsync(client, options, cancellationToken))
                {
                    await Task.Delay(RetryEvery, timeProvider, cancellationToken);
                    continue;
                }

                await TryPublishAsync(client, cancellationToken);
                await Task.Delay(simulator.NextDelay(), timeProvider, cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
            // Cancellation is the normal way to stop a device.
        }

        if (client.IsConnected)
        {
            await client.DisconnectAsync();
        }
    }

    private async Task<bool> TryConnectAsync(IMqttClient client, MqttClientOptions options, CancellationToken cancellationToken)
    {
        try
        {
            await client.ConnectAsync(options, cancellationToken);
            await client.SubscribeAsync(
                new MqttClientSubscribeOptionsBuilder()
                    .WithTopicFilter(MqttContract.CommandsTopic(simulator.DeviceId), MqttQualityOfServiceLevel.AtLeastOnce)
                    .Build(),
                cancellationToken);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Console.Error.WriteLine($"{simulator.DeviceId}: MQTT broker {endpoint.Host}:{endpoint.Port} is not reachable: {ex.Message}");
            return false;
        }
    }

    // A reading that cannot be published is lost, the way a real device with no buffer loses it. The
    // sequence number still moved on, so the gap is visible downstream.
    private async Task TryPublishAsync(IMqttClient client, CancellationToken cancellationToken)
    {
        var message = new MqttApplicationMessageBuilder()
            .WithTopic(MqttContract.ReadingsTopic(simulator.DeviceId))
            .WithPayload(MqttContract.Serialize(simulator.NextReading()))
            .WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce)
            .Build();
        try
        {
            await client.PublishAsync(message, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Console.Error.WriteLine($"{simulator.DeviceId}: could not publish a reading: {ex.Message}");
        }
    }
}
