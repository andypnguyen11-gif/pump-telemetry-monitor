using PumpTelemetry.Alerts;
using PumpTelemetry.Models;
using PumpTelemetry.Pipeline;
using PumpTelemetry.Simulation;

namespace PumpTelemetry.Dashboard;

public enum FaultResult
{
    Accepted,
    UnknownDevice,
    NotRunning,

    /// <summary>The devices cannot be reached right now, so the request went nowhere.</summary>
    Unavailable,
}

public sealed record SessionState(
    bool Running,
    IReadOnlyList<DeviceInfo> Devices,
    double PressureThreshold,
    double SilenceTimeoutSeconds,
    int Capacity,
    int ConsumerDelayMs,
    bool ConsumerPaused,
    string Ingest,
    bool Demo,
    IReadOnlyList<ActiveAlertDto> ActiveAlerts,
    LimitsDto Limits);

/// <summary>
/// Owns one run of the pipeline at a time and the controls the browser can use on it. The run itself is
/// the core app's own Program.RunAsync, so what the browser shows is the real startup and shutdown.
/// </summary>
public sealed class MonitorSession(
    EventBroadcaster broadcaster,
    TimeProvider timeProvider,
    IReadOnlyList<DeviceProfile>? devices = null,
    IReadOnlyList<IPipelineObserver>? observers = null,
    Func<IReadingSource>? createSource = null,
    bool demo = false)
{
    // Small on purpose: with a slowed consumer the channel fills, and starts dropping, within seconds.
    public const int ChannelCapacity = 50;

    public const int MaxConsumerDelayMilliseconds = 2000;

    private readonly IReadOnlyList<DeviceProfile> _devices = devices ?? Program.DefaultDevices;
    private readonly AlertOptions _options = new();

    // A new source for every run, because a source is used up once its producers have been cancelled.
    private readonly Func<IReadingSource> _createSource =
        createSource ?? (() => new SimulatorSource(devices ?? Program.DefaultDevices, timeProvider));

    // The broadcaster goes last because it is the one that can hold the consumer. By then every other
    // observer has already been told about the message the consumer is held on.
    private readonly IPipelineObserver _observer =
        observers is { Count: > 0 } ? new CompositeObserver([.. observers, broadcaster]) : broadcaster;

    // Web requests arrive on several threads, so starting, stopping, and looking up the current run
    // happen under this lock. The pipeline inside the run still needs none.
    private readonly string _ingest = createSource is null ? "simulator" : "mqtt";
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

            var run = new Run(_createSource(), new CancellationTokenSource());
            _run = run;

            // A paused consumer never finishes, and every way a run ends waits for it: a stop, and a run
            // that fails by itself. Both cancel this token, so the pause is released from here.
            run.Shutdown.Token.Register(ReleaseConsumer);

            broadcaster.Publish(new RunStarted(
                DeviceList(),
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

    public async Task<FaultResult> RequestFaultAsync(string deviceId, DeviceFault fault)
    {
        IReadingSource source;
        lock (_gate)
        {
            if (_run is null)
            {
                return FaultResult.NotRunning;
            }

            if (_devices.All(device => device.DeviceId != deviceId))
            {
                return FaultResult.UnknownDevice;
            }

            source = _run.Source;
        }

        // Outside the lock: a source that reaches its devices over a network takes a moment to answer.
        if (!await source.RequestFaultAsync(deviceId, fault))
        {
            return FaultResult.Unavailable;
        }

        broadcaster.Publish(new FaultRequested(deviceId, fault));
        return FaultResult.Accepted;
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

    /// <summary>Marks an active alert as seen by an operator. False when that alert is not active.</summary>
    public bool AcknowledgeAlert(string deviceId, AlertType type) => broadcaster.AcknowledgeAlert(deviceId, type);

    public SessionState GetState()
    {
        lock (_gate)
        {
            return new SessionState(
                _run is not null,
                DeviceList(),
                _options.PressureThreshold,
                _options.SilenceTimeout.TotalSeconds,
                ChannelCapacity,
                broadcaster.ConsumerDelayMilliseconds,
                broadcaster.ConsumerPaused,
                _ingest,
                demo,
                broadcaster.ActiveAlerts,
                LimitsDto.From(_options));
        }
    }

    private List<DeviceInfo> DeviceList() =>
        _devices.Select(device => new DeviceInfo(device.DeviceId, device.Name)).ToList();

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
                run.Source.Producers,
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
        await run.Source.DisposeAsync();
        broadcaster.Publish(new RunStopped(stats, failure));
    }

    private sealed class Run(IReadingSource source, CancellationTokenSource shutdown)
    {
        public IReadingSource Source { get; } = source;

        public CancellationTokenSource Shutdown { get; } = shutdown;

        public Task Completion { get; set; } = Task.CompletedTask;
    }
}
