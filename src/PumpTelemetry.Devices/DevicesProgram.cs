using System.Runtime.InteropServices;
using PumpTelemetry.Mqtt;
using PumpTelemetry.Simulation;

namespace PumpTelemetry.Devices;

/// <summary>
/// The four pumps as their own process. Each publishes its readings to an MQTT broker, which is how
/// field devices usually report, instead of writing to a channel inside the monitor.
/// </summary>
public static class DevicesProgram
{
    public static async Task Main()
    {
        var endpoint = new MqttEndpoint(
            Environment.GetEnvironmentVariable("MQTT_HOST") is { Length: > 0 } host ? host : "localhost",
            int.TryParse(Environment.GetEnvironmentVariable("MQTT_PORT"), out var port) ? port : 1883);

        // Not disposed on purpose: the handlers below can still fire while the process is exiting.
        var shutdown = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            shutdown.Cancel();
        };

        // A container is stopped with SIGTERM, not Ctrl+C.
        using var sigterm = PosixSignalRegistration.Create(PosixSignal.SIGTERM, context =>
        {
            context.Cancel = true;
            shutdown.Cancel();
        });

        var devices = PumpTelemetry.Program.DefaultDevices;
        Console.WriteLine($"{devices.Count} devices publishing to {endpoint.Host}:{endpoint.Port}. Press Ctrl+C to stop.");

        await Task.WhenAll(devices.Select(device =>
            new MqttDevicePublisher(new DeviceSimulator(device, TimeProvider.System), endpoint, TimeProvider.System)
                .RunAsync(shutdown.Token)));

        Console.WriteLine("Stopped.");
    }
}
