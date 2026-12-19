using PumpTelemetry.Alerts;
using PumpTelemetry.Pipeline;
using PumpTelemetry.Simulation;

namespace PumpTelemetry;

public static class Program
{
    private static async Task Main()
    {
        // One healthy device and one for each kind of fault, so every alert type shows up within about 30 seconds.
        DeviceProfile[] devices =
        [
            new() { DeviceId = "pump-1", Seed = 1 },
            new() { DeviceId = "pump-2", Seed = 2, PressureSpikeEvery = 15 },
            new() { DeviceId = "pump-3", Seed = 3, SequenceSwapEvery = 20 },
            new() { DeviceId = "pump-4", Seed = 4, SilenceEvery = 25, SilenceDuration = TimeSpan.FromSeconds(7) },
        ];

        // Not disposed on purpose: the Ctrl+C handler below can still fire while the process is exiting.
        var shutdown = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            // Without this the runtime ends the process straight away and the drain never runs.
            e.Cancel = true;
            shutdown.Cancel();
        };

        Console.WriteLine($"Pump Telemetry Monitor: {devices.Length} devices running. Press Ctrl+C to stop.");

        var stats = await RunAsync(devices, new ConsoleAlertSink(), TimeProvider.System, shutdown);

        Console.WriteLine(
            $"Stopped. Readings processed: {stats.ReadingsProcessed}, alerts raised: {stats.AlertsRaised}, " +
            $"readings dropped: {stats.ReadingsDropped}, messages failed: {stats.MessagesFailed}.");
    }

    /// <summary>Runs the whole pipeline until <paramref name="shutdown"/> is cancelled, then drains it and returns the totals.</summary>
    public static async Task<PipelineStats> RunAsync(
        IReadOnlyList<DeviceProfile> devices,
        IAlertSink sink,
        TimeProvider timeProvider,
        CancellationTokenSource shutdown)
    {
        var detector = new AlertDetector(new AlertOptions(), timeProvider);
        var pipeline = new TelemetryPipeline(detector, sink);
        var watchdog = new SilenceWatchdog(TimeSpan.FromSeconds(1), timeProvider);

        // Start the consumer first so nothing waits in the channel longer than it has to.
        var consumer = pipeline.RunAsync();

        var producers = devices
            .Select(device => new DeviceSimulator(device, timeProvider).RunAsync(pipeline.Writer, shutdown.Token))
            .Append(watchdog.RunAsync(pipeline.Writer, shutdown.Token))
            .ToList();

        // Shutdown order matters:
        // 1. The token is cancelled (Ctrl+C, or a producer or the consumer failing) and every producer and
        //    the watchdog stop.
        // 2. Only then is the writer completed. Completing it earlier would make a late write throw.
        // 3. The consumer reads whatever is still buffered and then ends on its own.
        try
        {
            // A producer only ends when it is cancelled or when it fails, and the consumer only ends early
            // when it fails. Without this, either failure would go unnoticed until Ctrl+C, so treat the
            // first task to end as a signal to stop them all.
            await Task.WhenAny(producers.Append(consumer));
            shutdown.Cancel();

            // Rethrows a producer's failure, but only after every producer has stopped.
            await Task.WhenAll(producers);
        }
        finally
        {
            pipeline.Writer.Complete();

            // Rethrows the consumer's failure, if that is what stopped the app.
            await consumer;
        }

        return pipeline.Stats;
    }
}
