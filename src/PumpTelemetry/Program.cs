using PumpTelemetry.Alerts;
using PumpTelemetry.Pipeline;
using PumpTelemetry.Simulation;

namespace PumpTelemetry;

public static class Program
{
    // The two intake pumps are a matched pair, so they share one design point.
    private static readonly PumpSpec Intake = new() { DesignPressure = 75.0, DesignFlow = 450.0, FullLoadCurrent = 46.0 };

    /// <summary>
    /// One healthy device and one for each kind of fault, so every alert type shows up within about 30 seconds.
    /// </summary>
    public static IReadOnlyList<DeviceProfile> DefaultDevices { get; } =
    [
        new() { DeviceId = "P-101A", Name = "Raw water intake A", Seed = 1, Spec = Intake },
        new() { DeviceId = "P-101B", Name = "Raw water intake B", Seed = 2, Spec = Intake, PressureSpikeEvery = 15 },
        new()
        {
            DeviceId = "P-201",
            Name = "Filter feed",
            Seed = 3,
            Spec = new() { DesignPressure = 72.0, DesignFlow = 380.0, FullLoadCurrent = 38.0 },
            SequenceSwapEvery = 20,
        },
        new()
        {
            DeviceId = "P-301",
            Name = "High service",
            Seed = 4,
            Spec = new() { DesignPressure = 78.0, DesignFlow = 520.0, FullLoadCurrent = 61.0 },
            SilenceEvery = 25,
            SilenceDuration = TimeSpan.FromSeconds(7),
        },
    ];

    private static async Task Main()
    {
        var devices = DefaultDevices;

        // Not disposed on purpose: the Ctrl+C handler below can still fire while the process is exiting.
        var shutdown = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            // Without this the runtime ends the process straight away and the drain never runs.
            e.Cancel = true;
            shutdown.Cancel();
        };

        Console.WriteLine($"Pump Telemetry Monitor: {devices.Count} devices running. Press Ctrl+C to stop.");

        var stats = await RunAsync(devices, new ConsoleAlertSink(), TimeProvider.System, shutdown);

        Console.WriteLine(
            $"Stopped. Readings processed: {stats.ReadingsProcessed}, alerts raised: {stats.AlertsRaised}, " +
            $"readings dropped: {stats.ReadingsDropped}, messages failed: {stats.MessagesFailed}.");
    }

    /// <summary>Runs the whole pipeline until <paramref name="shutdown"/> is cancelled, then drains it and returns the totals.</summary>
    public static Task<PipelineStats> RunAsync(
        IReadOnlyList<DeviceProfile> devices,
        IAlertSink sink,
        TimeProvider timeProvider,
        CancellationTokenSource shutdown) =>
        RunAsync(
            devices.Select(device => new DeviceSimulator(device, timeProvider)).ToList(),
            sink,
            timeProvider,
            shutdown);

    /// <summary>
    /// The same run, for a caller that builds the simulators itself so it can keep hold of them, and that
    /// may want to watch the pipeline through an observer or choose the channel's capacity.
    /// </summary>
    public static Task<PipelineStats> RunAsync(
        IReadOnlyList<DeviceSimulator> simulators,
        IAlertSink sink,
        TimeProvider timeProvider,
        CancellationTokenSource shutdown,
        IPipelineObserver? observer = null,
        int capacity = TelemetryPipeline.DefaultCapacity) =>
        RunAsync(
            simulators.Select(simulator => new TelemetryProducer(simulator.RunAsync)).ToList(),
            sink,
            timeProvider,
            shutdown,
            observer,
            capacity);

    /// <summary>
    /// The same run again, for readings that come from anywhere. Each producer is started with the
    /// channel's writer and the shutdown token, and the watchdog is added to them.
    /// </summary>
    public static async Task<PipelineStats> RunAsync(
        IReadOnlyList<TelemetryProducer> sources,
        IAlertSink sink,
        TimeProvider timeProvider,
        CancellationTokenSource shutdown,
        IPipelineObserver? observer = null,
        int capacity = TelemetryPipeline.DefaultCapacity)
    {
        var detector = new AlertDetector(new AlertOptions(), timeProvider);
        var pipeline = new TelemetryPipeline(detector, sink, capacity, observer);
        var watchdog = new SilenceWatchdog(TimeSpan.FromSeconds(1), timeProvider);

        // Start the consumer first so nothing waits in the channel longer than it has to.
        var consumer = pipeline.RunAsync();

        var producers = sources
            .Select(source => source(pipeline.Writer, shutdown.Token))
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
            observer?.OnShutdownStep(ShutdownStep.CancelRequested);

            try
            {
                // Rethrows a producer's failure, but only after every producer has stopped.
                await Task.WhenAll(producers);
            }
            finally
            {
                observer?.OnShutdownStep(ShutdownStep.ProducersStopped);
            }
        }
        finally
        {
            pipeline.Writer.Complete();
            observer?.OnShutdownStep(ShutdownStep.WriterCompleted);

            // Rethrows the consumer's failure, if that is what stopped the app.
            await consumer;
            observer?.OnShutdownStep(ShutdownStep.ConsumerDrained);
        }

        return pipeline.Stats;
    }
}
