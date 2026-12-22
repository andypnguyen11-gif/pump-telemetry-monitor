using System.Text.Json;
using PumpTelemetry.Dashboard;
using PumpTelemetry.Simulation;

namespace PumpTelemetry.Tests;

public class MonitorSessionTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private readonly EventBroadcaster _broadcaster = new(TimeProvider.System);

    private MonitorSession Session(params DeviceProfile[] devices) =>
        new(_broadcaster, TimeProvider.System, devices.Length == 0 ? null : devices);

    private static DeviceProfile Healthy() => new() { DeviceId = "pump-1", Seed = 1 };

    // A negative delay makes the device's loop throw right after its first reading.
    private static DeviceProfile Failing() =>
        new() { DeviceId = "pump-1", Seed = 1, SilenceEvery = 1, SilenceDuration = TimeSpan.FromSeconds(-5) };

    private static string TypeOf(JsonElement json) => json.GetProperty("type").GetString()!;

    /// <summary>Reads events until one of the given type (and matching the condition, if any) arrives, keeping every event read.</summary>
    private static async Task<JsonElement> ReadUntil(
        Subscription subscription,
        string type,
        List<JsonElement>? seen = null,
        Func<JsonElement, bool>? where = null)
    {
        using var timeout = new CancellationTokenSource(Timeout);
        while (true)
        {
            var json = JsonDocument.Parse(await subscription.Reader.ReadAsync(timeout.Token)).RootElement;
            seen?.Add(json);
            if (TypeOf(json) == type && (where is null || where(json)))
            {
                return json;
            }
        }
    }

    [Fact]
    public async Task Starting_publishes_run_started_with_the_settings()
    {
        using var subscription = _broadcaster.Subscribe();
        var session = Session();

        session.Start();
        var first = JsonDocument.Parse(await subscription.Reader.ReadAsync().AsTask().WaitAsync(Timeout)).RootElement;
        await session.StopAsync().WaitAsync(Timeout);

        Assert.Equal("run-started", TypeOf(first));
        Assert.Equal(
            [
                ("P-101A", "Raw water intake A"),
                ("P-101B", "Raw water intake B"),
                ("P-201", "Filter feed"),
                ("P-301", "High service"),
            ],
            first.GetProperty("devices").EnumerateArray()
                .Select(d => (d.GetProperty("deviceId").GetString()!, d.GetProperty("name").GetString()!)));
        Assert.Equal(100, first.GetProperty("pressureThreshold").GetDouble());
        Assert.Equal(5, first.GetProperty("silenceTimeoutSeconds").GetDouble());
        Assert.Equal(50, first.GetProperty("capacity").GetInt32());
    }

    [Fact]
    public async Task Starting_twice_is_rejected()
    {
        var session = Session(Healthy());

        var first = session.Start();
        var second = session.Start();
        await session.StopAsync().WaitAsync(Timeout);

        Assert.True(first);
        Assert.False(second);
    }

    [Fact]
    public async Task Stopping_when_not_running_is_rejected()
    {
        Assert.False(await Session(Healthy()).StopAsync().WaitAsync(Timeout));
    }

    [Fact]
    public async Task Stopping_publishes_the_four_steps_then_run_stopped()
    {
        using var subscription = _broadcaster.Subscribe();
        var session = Session(Healthy());
        var seen = new List<JsonElement>();

        session.Start();
        await ReadUntil(subscription, "message-handled");
        var stopped = await session.StopAsync().WaitAsync(Timeout);
        var runStopped = await ReadUntil(subscription, "run-stopped", seen);

        Assert.True(stopped);
        Assert.Equal(
            ["cancelRequested", "producersStopped", "writerCompleted", "consumerDrained"],
            seen.Where(e => TypeOf(e) == "shutdown-step").Select(e => e.GetProperty("step").GetString()));
        Assert.Equal(JsonValueKind.Null, runStopped.GetProperty("failure").ValueKind);
        Assert.Equal(JsonValueKind.Object, runStopped.GetProperty("stats").ValueKind);
        Assert.False(session.GetState().Running);
    }

    [Fact]
    public async Task A_session_can_be_started_again_after_stopping()
    {
        var session = Session(Healthy());
        session.Start();
        await session.StopAsync().WaitAsync(Timeout);

        var startedAgain = session.Start();
        await session.StopAsync().WaitAsync(Timeout);

        Assert.True(startedAgain);
    }

    [Fact]
    public async Task A_fault_for_an_unknown_device_is_rejected()
    {
        var session = Session(Healthy());
        session.Start();

        var result = await session.RequestFaultAsync("pump-9", DeviceFault.PressureSpike);
        await session.StopAsync().WaitAsync(Timeout);

        Assert.Equal(FaultResult.UnknownDevice, result);
    }

    [Fact]
    public async Task A_fault_is_rejected_when_not_running()
    {
        Assert.Equal(FaultResult.NotRunning, await Session(Healthy()).RequestFaultAsync("pump-1", DeviceFault.PressureSpike));
    }

    [Fact]
    public async Task An_accepted_spike_shows_up_as_a_pressure_alert()
    {
        using var subscription = _broadcaster.Subscribe();
        var session = Session(Healthy());
        session.Start();

        var result = await session.RequestFaultAsync("pump-1", DeviceFault.PressureSpike);
        var handled = await ReadUntil(
            subscription,
            "message-handled",
            where: e => e.GetProperty("alerts").GetArrayLength() > 0);
        await session.StopAsync().WaitAsync(Timeout);

        Assert.Equal(FaultResult.Accepted, result);
        Assert.Equal("pressureHigh", handled.GetProperty("alerts")[0].GetProperty("type").GetString());
        Assert.Equal(130, handled.GetProperty("reading").GetProperty("pressure").GetDouble());
    }

    [Fact]
    public void A_delay_outside_the_range_is_rejected()
    {
        var session = Session(Healthy());

        Assert.False(session.SetConsumerDelay(-1));
        Assert.False(session.SetConsumerDelay(2001));
        Assert.True(session.SetConsumerDelay(2000));
        Assert.Equal(2000, session.GetState().ConsumerDelayMs);
    }

    [Fact]
    public async Task Stopping_resets_the_consumer_delay_to_zero()
    {
        using var subscription = _broadcaster.Subscribe();
        var session = Session(Healthy());
        var seen = new List<JsonElement>();
        session.Start();
        session.SetConsumerDelay(2000);

        await session.StopAsync().WaitAsync(Timeout);
        await ReadUntil(subscription, "run-stopped", seen);

        Assert.Equal(0, session.GetState().ConsumerDelayMs);
        Assert.Equal(
            [2000, 0],
            seen.Where(e => TypeOf(e) == "consumer-delay-changed").Select(e => e.GetProperty("milliseconds").GetInt32()));
    }

    [Fact]
    public async Task A_run_that_fails_reports_the_failure_and_can_be_started_again()
    {
        using var subscription = _broadcaster.Subscribe();
        var session = Session(Failing());

        session.Start();
        var runStopped = await ReadUntil(subscription, "run-stopped");
        var runningAfterFailure = session.GetState().Running;
        var startedAgain = session.Start();
        await ReadUntil(subscription, "run-stopped");

        Assert.False(string.IsNullOrEmpty(runStopped.GetProperty("failure").GetString()));
        Assert.False(runningAfterFailure);
        Assert.True(startedAgain);
    }

    private static bool Paused(JsonElement json) => json.GetProperty("paused").GetBoolean();

    [Fact]
    public async Task Pausing_publishes_the_change_and_shows_in_the_state()
    {
        using var subscription = _broadcaster.Subscribe();
        var session = Session(Healthy());
        session.Start();

        var accepted = session.SetConsumerPaused(true);
        var changed = await ReadUntil(subscription, "consumer-pause-changed");
        var pausedState = session.GetState().ConsumerPaused;
        await session.StopAsync().WaitAsync(Timeout);

        Assert.True(accepted);
        Assert.True(Paused(changed));
        Assert.True(pausedState);
    }

    [Fact]
    public async Task Resuming_lets_the_consumer_handle_messages_again()
    {
        using var subscription = _broadcaster.Subscribe();
        var session = Session(Healthy());
        session.Start();
        session.SetConsumerPaused(true);
        await ReadUntil(subscription, "consumer-pause-changed");
        // The first message handled after the pause is the one the consumer is held on.
        await ReadUntil(subscription, "message-handled");

        session.SetConsumerPaused(false);
        await ReadUntil(subscription, "consumer-pause-changed", where: e => !Paused(e));
        var handledAfterTheResume = await ReadUntil(subscription, "message-handled");
        await session.StopAsync().WaitAsync(Timeout);

        Assert.Equal("message-handled", TypeOf(handledAfterTheResume));
        Assert.False(session.GetState().ConsumerPaused);
    }

    [Fact]
    public async Task Pausing_twice_publishes_one_event()
    {
        using var subscription = _broadcaster.Subscribe();
        var session = Session(Healthy());
        var seen = new List<JsonElement>();
        session.Start();

        session.SetConsumerPaused(true);
        var second = session.SetConsumerPaused(true);
        await session.StopAsync().WaitAsync(Timeout);
        await ReadUntil(subscription, "run-stopped", seen);

        Assert.True(second);
        Assert.Equal([true, false], seen.Where(e => TypeOf(e) == "consumer-pause-changed").Select(Paused));
    }

    [Fact]
    public void Pausing_is_rejected_when_not_running()
    {
        var session = Session(Healthy());

        Assert.False(session.SetConsumerPaused(true));
        Assert.False(session.GetState().ConsumerPaused);
    }

    [Fact]
    public async Task Pausing_is_rejected_once_a_stop_has_begun()
    {
        var session = Session(Healthy());
        session.Start();

        // Not awaited yet: the stop has cancelled the run, and the run is still shutting down.
        var stopping = session.StopAsync();
        var accepted = session.SetConsumerPaused(true);
        await stopping.WaitAsync(Timeout);

        Assert.False(accepted);
        Assert.False(session.GetState().ConsumerPaused);
    }

    [Fact]
    public async Task Stopping_while_paused_resumes_and_stops()
    {
        using var subscription = _broadcaster.Subscribe();
        var session = Session(Healthy());
        session.Start();
        session.SetConsumerPaused(true);
        await ReadUntil(subscription, "consumer-pause-changed");
        // The first message handled after the pause is the one the consumer is held on.
        await ReadUntil(subscription, "message-handled");

        var stopped = await session.StopAsync().WaitAsync(Timeout);
        var runStopped = await ReadUntil(subscription, "run-stopped");

        Assert.True(stopped);
        Assert.Equal(JsonValueKind.Null, runStopped.GetProperty("failure").ValueKind);
        Assert.False(session.GetState().ConsumerPaused);
    }

    [Fact]
    public async Task A_new_run_starts_unpaused()
    {
        using var subscription = _broadcaster.Subscribe();
        var session = Session(Healthy());
        session.Start();
        session.SetConsumerPaused(true);
        await session.StopAsync().WaitAsync(Timeout);
        await ReadUntil(subscription, "run-stopped");

        session.Start();
        var handled = await ReadUntil(subscription, "message-handled");
        await session.StopAsync().WaitAsync(Timeout);

        Assert.Equal("message-handled", TypeOf(handled));
    }
}
