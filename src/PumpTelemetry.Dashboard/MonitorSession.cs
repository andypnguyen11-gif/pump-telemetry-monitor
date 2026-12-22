using PumpTelemetry.Alerts;
using PumpTelemetry.Pipeline;
using PumpTelemetry.Simulation;

namespace PumpTelemetry.Dashboard;

public enum FaultResult
{
    Accepted,
    UnknownDevice,
    NotRunning,
}

public sealed record SessionState(
    bool Running,
    IReadOnlyList<string> Devices,
    double PressureThreshold,
    double SilenceTimeoutSeconds,
    int Capacity,
    int ConsumerDelayMs,
    bool ConsumerPaused);

/// <summary>
/// Owns one run of the pipeline at a time and the controls the browser can use on it. The run itself is
/// the core app's own Program.RunAsync, so what the browser shows is the real startup and shutdown.
/// </summary>
public sealed class MonitorSession(
    EventBroadcaster broadcaster,
    TimeProvider timeProvider,
    IReadOnlyList<DeviceProfile>? devices = null,
    IReadOnlyList<IPipelineObserver>? observers = null)
{
    // Small on purpose: with a slowed consumer the channel fills, and starts dropping, within seconds.
    public const int ChannelCapacity = 50;

    public const int MaxConsumerDelayMilliseconds = 2000;

    private readonly IReadOnlyList<DeviceProfile> _devices = devices ?? Program.DefaultDevices;
    private readonly AlertOptions _options = new();

    // The broadcaster goes last because it is the one that can hold the consumer. By then every other
    // observer has already been told about the message the consumer is held on.
    private readonly IPipelineObserver _observer =
        observers is { Count: > 0 } ? new CompositeObserver([.. observers, broadcaster]) : broadcaster;

    // Web requests arrive on several threads, so starting, stopping, and looking up the current run
    // happen under this lock. The pipeline inside the run still needs none.
    private readonly Lock _gate = new();
    private Run? _run;

    public bool Start()
    {
        lock (_gate)
        {
            if (_run is not null)
            {
                return false;
            }

            var simulators = _devices.Select(device => new DeviceSimulator(device, timeProvider)).ToList();
            var run = new Run(simulators, new CancellationTokenSource());
            _run = run;

            // A paused consumer never finishes, and every way a run ends waits for it: a stop, and a run
            // that fails by itself. Both cancel this token, so the pause is released from here.
            run.Shutdown.Token.Register(ReleaseConsumer);

            broadcaster.Publish(new RunStarted(
                _devices.Select(device => device.DeviceId).ToList(),
                _options.PressureThreshold,
                _options.SilenceTimeout.TotalSeconds,
                ChannelCapacity,
                broadcaster.ConsumerDelayMilliseconds));
            run.Completion = RunToEndAsync(run);

            return true;
        }
    }

    /// <summary>Runs the shutdown order and completes once the run has ended. False when nothing is running.</summary>
    public async Task<bool> StopAsync()
    {
        Run? run;
        lock (_gate)
        {
            run = _run;
            if (run is null)
            {
                return false;
            }

            // A full channel drained at two seconds a message would take over a minute to stop.
            if (broadcaster.ConsumerDelayMilliseconds != 0)
            {
                SetConsumerDelay(0);
            }

            run.Shutdown.Cancel();
        }

        await run.Completion;
        return true;
    }

    public FaultResult RequestFault(string deviceId, DeviceFault fault)
    {
        lock (_gate)
        {
            if (_run is null)
            {
                return FaultResult.NotRunning;
            }

            var simulator = _run.Simulators.FirstOrDefault(s => s.DeviceId == deviceId);
            if (simulator is null)
            {
                return FaultResult.UnknownDevice;
            }

            simulator.RequestFault(fault);
            broadcaster.Publish(new FaultRequested(deviceId, fault));
            return FaultResult.Accepted;
        }
    }

    /// <summary>False when the value is outside 0 to <see cref="MaxConsumerDelayMilliseconds"/>.</summary>
    public bool SetConsumerDelay(int milliseconds)
    {
        if (milliseconds is < 0 or > MaxConsumerDelayMilliseconds)
        {
            return false;
        }

        broadcaster.ConsumerDelayMilliseconds = milliseconds;
        broadcaster.Publish(new ConsumerDelayChanged(milliseconds));
        return true;
    }

    /// <summary>
    /// Holds the consumer after the message it is handling, or lets it carry on. False when nothing is
    /// running or the run is already stopping.
    /// </summary>
    public bool SetConsumerPaused(bool paused)
    {
        lock (_gate)
        {
            if (_run is null || _run.Shutdown.IsCancellationRequested)
            {
                return false;
            }

            broadcaster.SetConsumerPaused(paused);
            return true;
        }
    }

    public SessionState GetState()
    {
        lock (_gate)
        {
            return new SessionState(
                _run is not null,
                _devices.Select(device => device.DeviceId).ToList(),
                _options.PressureThreshold,
                _options.SilenceTimeout.TotalSeconds,
                ChannelCapacity,
                broadcaster.ConsumerDelayMilliseconds,
                broadcaster.ConsumerPaused);
        }
    }

    private void ReleaseConsumer()
    {
        // Under the lock, so a pause request cannot slip in after the release. A stop cancels the token
        // while it already holds this lock, which the same thread may take again.
        lock (_gate)
        {
            broadcaster.SetConsumerPaused(false);
        }
    }

    private async Task RunToEndAsync(Run run)
    {
        // Lets Start finish and release the lock before the pipeline begins.
        await Task.Yield();

        StatsDto? stats = null;
        string? failure = null;
        try
        {
            var totals = await Program.RunAsync(
                run.Simulators,
                new ConsoleAlertSink(),
                timeProvider,
                run.Shutdown,
                _observer,
                ChannelCapacity);
            stats = StatsDto.From(totals);
        }
        catch (Exception ex)
        {
            // A run that fails has already shut itself down. Report it, and leave the session ready to start again.
            failure = ex.Message;
        }

        // Cleared before the event goes out, so a browser that reacts to "run-stopped" finds the session stopped.
        lock (_gate)
        {
            _run = null;
        }

        run.Shutdown.Dispose();
        broadcaster.Publish(new RunStopped(stats, failure));
    }

    private sealed class Run(IReadOnlyList<DeviceSimulator> simulators, CancellationTokenSource shutdown)
    {
        public IReadOnlyList<DeviceSimulator> Simulators { get; } = simulators;

        public CancellationTokenSource Shutdown { get; } = shutdown;

        public Task Completion { get; set; } = Task.CompletedTask;
    }
}
