using PumpTelemetry.Alerts;
using PumpTelemetry.Pipeline;
using PumpTelemetry.Simulation;

namespace PumpTelemetry;

internal static class Program
{
    private static async Task Main()
    {
        var timeProvider = TimeProvider.System;

        // One healthy device and one for each kind of fault, so every alert type shows up within about 30 seconds.
        DeviceProfile[] devices =
        [
            new() { DeviceId = "pump-1", Seed = 1 },
            new() { DeviceId = "pump-2", Seed = 2, PressureSpikeEvery = 15 },
            new() { DeviceId = "pump-3", Seed = 3, SequenceSwapEvery = 20 },
            new() { DeviceId = "pump-4", Seed = 4, SilenceEvery = 25, SilenceDuration = TimeSpan.FromSeconds(7) },
        ];

        var detector = new AlertDetector(new AlertOptions(), timeProvider);
        var pipeline = new TelemetryPipeline(detector, new ConsoleAlertSink());
        var watchdog = new SilenceWatchdog(TimeSpan.FromSeconds(1), timeProvider);

        using var shutdown = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            // Without this the runtime ends the process straight away and the drain below never runs.
            e.Cancel = true;
            shutdown.Cancel();
        };

        Console.WriteLine($"Pump Telemetry Monitor: {devices.Length} devices running. Press Ctrl+C to stop.");

        // Start the consumer first so nothing waits in the channel longer than it has to.
        var consumer = pipeline.RunAsync();

        var producers = devices
            .Select(device => new DeviceSimulator(device, timeProvider).RunAsync(pipeline.Writer, shutdown.Token))
            .Append(watchdog.RunAsync(pipeline.Writer, shutdown.Token))
            .ToList();

        // Shutdown order matters:
        // 1. Ctrl+C cancels the token, and every producer and the watchdog stop.
        // 2. Only then is the writer completed. Completing it earlier would make a late write throw.
        // 3. The consumer reads whatever is still buffered and then ends on its own.
        try
        {
            await Task.WhenAll(producers);
        }
        finally
        {
            pipeline.Writer.Complete();
        }

        await consumer;

        var stats = pipeline.Stats;
        Console.WriteLine(
            $"Stopped. Readings processed: {stats.ReadingsProcessed}, alerts raised: {stats.AlertsRaised}, " +
            $"readings dropped: {stats.ReadingsDropped}, messages failed: {stats.MessagesFailed}.");
    }
}
