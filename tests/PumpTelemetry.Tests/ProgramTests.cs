using System.Text;
using PumpTelemetry.Alerts;
using PumpTelemetry.Models;
using PumpTelemetry.Pipeline;
using PumpTelemetry.Simulation;

namespace PumpTelemetry.Tests;

public class ProgramTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task Cancelling_stops_everything_cleanly_and_returns_the_totals()
    {
        // Every reading spikes, so each reading that is processed raises exactly one alert.
        DeviceProfile[] devices =
        [
            new() { DeviceId = "pump-1", Seed = 1, PressureSpikeEvery = 1 },
            new() { DeviceId = "pump-2", Seed = 2, PressureSpikeEvery = 1 },
        ];
        var sink = new SignallingSink();
        using var shutdown = new CancellationTokenSource();

        var run = Program.RunAsync(devices, sink, TimeProvider.System, shutdown);
        await sink.FirstAlert.WaitAsync(Timeout);
        shutdown.Cancel();
        var stats = await run.WaitAsync(Timeout);

        Assert.Equal(sink.Count, stats.AlertsRaised);
        Assert.Equal(stats.ReadingsProcessed, stats.AlertsRaised);
        Assert.Equal(0, stats.ReadingsDropped);
        Assert.Equal(0, stats.MessagesFailed);
    }

    [Fact]
    public async Task A_producer_that_fails_shuts_everything_down_and_surfaces_the_error()
    {
        // A negative delay makes pump-2's loop throw right after its first reading.
        DeviceProfile[] devices =
        [
            new() { DeviceId = "pump-1", Seed = 1 },
            new() { DeviceId = "pump-2", Seed = 2, SilenceEvery = 1, SilenceDuration = TimeSpan.FromSeconds(-5) },
        ];
        using var shutdown = new CancellationTokenSource();

        try
        {
            var run = Program.RunAsync(devices, new SignallingSink(), TimeProvider.System, shutdown);

            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => run.WaitAsync(Timeout));
            Assert.True(shutdown.IsCancellationRequested);
        }
        finally
        {
            shutdown.Cancel();
        }
    }

    [Fact]
    public async Task A_consumer_that_fails_shuts_everything_down_and_surfaces_the_error()
    {
        // The consumer survives a sink that throws by reporting the failure to stderr. When that report
        // cannot be written either, the consumer has no way left to carry on and its loop ends.
        const string marker = "consumer-failure-test";
        DeviceProfile[] devices = [new() { DeviceId = "pump-1", Seed = 1, PressureSpikeEvery = 1 }];
        using var shutdown = new CancellationTokenSource();
        var originalError = Console.Error;
        Console.SetError(new FailingErrorWriter(originalError, marker));

        try
        {
            var run = Program.RunAsync(devices, new ThrowingSink(marker), TimeProvider.System, shutdown);

            await Assert.ThrowsAsync<IOException>(() => run.WaitAsync(Timeout));
            Assert.True(shutdown.IsCancellationRequested);
        }
        finally
        {
            shutdown.Cancel();
            Console.SetError(originalError);
        }
    }

    [Fact]
    public async Task Shutdown_steps_are_reported_in_order()
    {
        var (observer, _) = await RunOneSpikingDeviceUntilTheFirstAlert();

        Assert.Equal(
            [
                ShutdownStep.CancelRequested,
                ShutdownStep.ProducersStopped,
                ShutdownStep.WriterCompleted,
                ShutdownStep.ConsumerDrained,
            ],
            observer.Steps);
    }

    [Fact]
    public async Task The_observer_reaches_the_pipeline()
    {
        var (observer, stats) = await RunOneSpikingDeviceUntilTheFirstAlert();

        var ticks = observer.Handled.Count(h => h.Message is TelemetryMessage.Tick);
        Assert.Equal(stats.ReadingsProcessed + ticks, observer.Handled.Count);
    }

    [Fact]
    public async Task Readings_from_a_producer_the_caller_supplies_go_through_the_same_pipeline()
    {
        var sink = new SignallingSink();
        using var shutdown = new CancellationTokenSource();
        TelemetryProducer producer = async (writer, cancellationToken) =>
        {
            var reading = new TelemetryReading("pump-9", DateTimeOffset.UnixEpoch, 130.0, 40.0, 400.0, 1.0, 42.0, 1);
            await writer.WriteAsync(new TelemetryMessage.Reading(reading, TimeProvider.System.GetTimestamp()), cancellationToken);
            await Task.Delay(System.Threading.Timeout.Infinite, cancellationToken).ContinueWith(_ => { }, TaskScheduler.Default);
        };

        var run = Program.RunAsync([producer], sink, TimeProvider.System, shutdown);
        await sink.FirstAlert.WaitAsync(Timeout);
        shutdown.Cancel();
        var stats = await run.WaitAsync(Timeout);

        Assert.Equal(1, stats.ReadingsProcessed);
        Assert.Equal(1, stats.AlertsRaised);
    }

    [Fact]
    public void Default_devices_are_the_four_pumps()
    {
        Assert.Equal(
            [
                ("P-101A", "Raw water intake A"),
                ("P-101B", "Raw water intake B"),
                ("P-201", "Filter feed"),
                ("P-301", "High service"),
            ],
            Program.DefaultDevices.Select(d => (d.DeviceId, d.Name)));
    }

    private static async Task<(CollectingObserver Observer, PipelineStats Stats)> RunOneSpikingDeviceUntilTheFirstAlert()
    {
        var profile = new DeviceProfile { DeviceId = "pump-1", Seed = 1, PressureSpikeEvery = 1 };
        IReadOnlyList<DeviceSimulator> simulators = [new DeviceSimulator(profile, TimeProvider.System)];
        var sink = new SignallingSink();
        var observer = new CollectingObserver();
        using var shutdown = new CancellationTokenSource();

        var run = Program.RunAsync(simulators, sink, TimeProvider.System, shutdown, observer);
        await sink.FirstAlert.WaitAsync(Timeout);
        shutdown.Cancel();
        var stats = await run.WaitAsync(Timeout);

        return (observer, stats);
    }

    private sealed class ThrowingSink(string message) : IAlertSink
    {
        public void Write(Alert alert) => throw new InvalidOperationException(message);
    }

    /// <summary>
    /// Stands in for a stderr that can no longer be written to. Console.Error is shared by every test in
    /// the process, so it fails only for this test's own lines and passes everything else through.
    /// </summary>
    private sealed class FailingErrorWriter(TextWriter inner, string marker) : TextWriter
    {
        public override Encoding Encoding => inner.Encoding;

        public override void WriteLine(string? value)
        {
            if (value is not null && value.Contains(marker, StringComparison.Ordinal))
            {
                throw new IOException("stderr is closed");
            }

            inner.WriteLine(value);
        }
    }

    private sealed class SignallingSink : IAlertSink
    {
        private readonly TaskCompletionSource _firstAlert = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task FirstAlert => _firstAlert.Task;

        public int Count { get; private set; }

        public void Write(Alert alert)
        {
            Count++;
            _firstAlert.TrySetResult();
        }
    }
}
