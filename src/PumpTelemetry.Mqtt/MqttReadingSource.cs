using System.Text;
using System.Threading.Channels;
using MQTTnet;
using MQTTnet.Protocol;
using PumpTelemetry.Models;
using PumpTelemetry.Simulation;

namespace PumpTelemetry.Mqtt;

/// <summary>
/// The host's end of the broker. It subscribes to every device's readings and writes each one to the
/// pipeline's channel, stamped with the moment it arrived here. To the pipeline it is one more producer.
/// It also sends fault requests back to the devices.
/// </summary>
public sealed class MqttReadingSource(MqttEndpoint endpoint, TimeProvider timeProvider) : IAsyncDisposable
{
    private static readonly TimeSpan RetryEvery = TimeSpan.FromSeconds(2);

    private readonly IMqttClient _client = new MqttClientFactory().CreateMqttClient();
    private long _rejected;

    /// <summary>Payloads that were not usable readings, and were skipped.</summary>
    public long Rejected => Interlocked.Read(ref _rejected);

    public bool IsConnected => _client.IsConnected;

    /// <summary>
    /// Runs until cancelled. A broker that is down, or goes down, is retried every two seconds: a missing
    /// broker shows up as silent devices, which is exactly what the silence alert is for.
    /// </summary>
    public async Task RunAsync(ChannelWriter<TelemetryMessage> writer, CancellationToken cancellationToken)
    {
        _client.ApplicationMessageReceivedAsync += received =>
        {
            var reading = MqttContract.ParseReading(received.ApplicationMessage.Payload);
            if (reading is null)
            {
                Interlocked.Increment(ref _rejected);
            }
            else
            {
                // TryWrite never waits, and it quietly fails once the writer has been completed at shutdown.
                writer.TryWrite(new TelemetryMessage.Reading(reading, timeProvider.GetTimestamp()));
            }

            return Task.CompletedTask;
        };

        var options = new MqttClientOptionsBuilder()
            .WithTcpServer(endpoint.Host, endpoint.Port)
            .WithClientId($"pump-telemetry-host-{Guid.NewGuid():N}")
            .Build();

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                if (!_client.IsConnected)
                {
                    await TryConnectAsync(options, cancellationToken);
                }

                await Task.Delay(RetryEvery, timeProvider, cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
            // Cancellation is the normal way to stop.
        }
        finally
        {
            await DisconnectAsync();
        }
    }

    /// <summary>Asks a device for one fault. False when the broker is not connected, so nothing was sent.</summary>
    public async Task<bool> RequestFaultAsync(string deviceId, DeviceFault fault, CancellationToken cancellationToken = default)
    {
        if (!_client.IsConnected)
        {
            return false;
        }

        var message = new MqttApplicationMessageBuilder()
            .WithTopic(MqttContract.CommandsTopic(deviceId))
            .WithPayload(Encoding.UTF8.GetBytes(MqttContract.CommandFor(fault)))
            .WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce)
            .Build();
        try
        {
            await _client.PublishAsync(message, cancellationToken);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return false;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await DisconnectAsync();
        _client.Dispose();
    }

    private async Task TryConnectAsync(MqttClientOptions options, CancellationToken cancellationToken)
    {
        try
        {
            await _client.ConnectAsync(options, cancellationToken);

            // At least once: a reading is delivered again if its acknowledgement is lost. The detector
            // reports the duplicate as out of order, and storage keeps one copy.
            await _client.SubscribeAsync(
                new MqttClientSubscribeOptionsBuilder()
                    .WithTopicFilter(MqttContract.AllReadings, MqttQualityOfServiceLevel.AtLeastOnce)
                    .Build(),
                cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Console.Error.WriteLine($"MQTT broker {endpoint.Host}:{endpoint.Port} is not reachable: {ex.Message}");
        }
    }

    private async Task DisconnectAsync()
    {
        try
        {
            if (_client.IsConnected)
            {
                await _client.DisconnectAsync();
            }
        }
        catch (Exception)
        {
            // The connection is going away either way.
        }
    }
}
