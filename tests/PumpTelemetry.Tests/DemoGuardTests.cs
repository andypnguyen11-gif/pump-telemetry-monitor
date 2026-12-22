using Microsoft.Extensions.Time.Testing;
using PumpTelemetry.Dashboard;
using PumpTelemetry.Simulation;

namespace PumpTelemetry.Tests;

public class DemoGuardTests : IAsyncLifetime
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    // The guard reads this clock purely as a source of timestamps. Each test calls Check itself, so no
    // timer or delay is driven by it, and the session runs on the real clock.
    private readonly FakeTimeProvider _clock = new();
    private readonly MonitorSession _session;
    private readonly DemoGuard _guard;

    public DemoGuardTests()
    {
        _session = new MonitorSession(
            new EventBroadcaster(TimeProvider.System),
            TimeProvider.System,
            [new DeviceProfile { DeviceId = "pump-1", Seed = 1 }]);
        _guard = new DemoGuard(_session, _clock);
    }

    public Task InitializeAsync()
    {
        _session.Start();
        return Task.CompletedTask;
    }

    public async Task DisposeAsync() => await _session.StopAsync().WaitAsync(Timeout);

    /// <summary>Lets the given time pass, then has the guard look.</summary>
    private void CheckAfter(TimeSpan time)
    {
        _clock.Advance(time);
        _guard.Check();
    }

    [Fact]
    public void A_pause_is_left_alone_until_thirty_seconds_have_passed()
    {
        _session.SetConsumerPaused(true);
        _guard.Check();

        CheckAfter(TimeSpan.FromSeconds(29));

        Assert.True(_session.GetState().ConsumerPaused);
    }

    [Fact]
    public void A_pause_left_for_thirty_seconds_is_resumed()
    {
        _session.SetConsumerPaused(true);
        _guard.Check();

        CheckAfter(TimeSpan.FromSeconds(30));

        Assert.False(_session.GetState().ConsumerPaused);
    }

    [Fact]
    public void A_pause_that_was_lifted_and_set_again_gets_a_fresh_thirty_seconds()
    {
        _session.SetConsumerPaused(true);
        _guard.Check();
        _session.SetConsumerPaused(false);
        CheckAfter(TimeSpan.FromSeconds(20));
        _session.SetConsumerPaused(true);
        _guard.Check();

        CheckAfter(TimeSpan.FromSeconds(20));

        Assert.True(_session.GetState().ConsumerPaused);
    }

    [Fact]
    public async Task A_run_left_stopped_for_fifteen_seconds_is_started_again()
    {
        await _session.StopAsync().WaitAsync(Timeout);
        _guard.Check();
        CheckAfter(TimeSpan.FromSeconds(14));
        var afterFourteen = _session.GetState().Running;

        CheckAfter(TimeSpan.FromSeconds(1));

        Assert.False(afterFourteen);
        Assert.True(_session.GetState().Running);
    }

    [Fact]
    public void A_slowed_consumer_is_put_back_to_full_speed_after_a_minute()
    {
        _session.SetConsumerDelay(500);
        _guard.Check();
        CheckAfter(TimeSpan.FromSeconds(59));
        var afterFiftyNine = _session.GetState().ConsumerDelayMs;

        CheckAfter(TimeSpan.FromSeconds(1));

        Assert.Equal(500, afterFiftyNine);
        Assert.Equal(0, _session.GetState().ConsumerDelayMs);
    }

    [Fact]
    public void A_healthy_run_is_left_alone()
    {
        _guard.Check();

        CheckAfter(TimeSpan.FromMinutes(10));

        var state = _session.GetState();
        Assert.True(state.Running);
        Assert.False(state.ConsumerPaused);
        Assert.Equal(0, state.ConsumerDelayMs);
    }
}
