namespace PumpTelemetry.Dashboard;

/// <summary>
/// Undoes what a visitor leaves behind on a shared, public page. The controls are the point of the page,
/// so they stay open to everyone, but one session is shared by all visitors: a consumer left paused or a
/// run left stopped would be what the next visitor finds. After a short while this puts each one back.
/// </summary>
public sealed class DemoGuard(MonitorSession session, TimeProvider timeProvider)
{
    public static readonly TimeSpan ResumeAfter = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan RestartAfter = TimeSpan.FromSeconds(15);
    public static readonly TimeSpan ResetDelayAfter = TimeSpan.FromSeconds(60);

    // When each condition was first seen, as a monotonic timestamp. Null while the condition does not hold.
    private long? _pausedSince;
    private long? _stoppedSince;
    private long? _slowedSince;

    /// <summary>Looks at the session once and puts back anything that has been left for too long.</summary>
    public void Check()
    {
        var state = session.GetState();

        if (HeldFor(ref _pausedSince, state.Running && state.ConsumerPaused, ResumeAfter))
        {
            session.SetConsumerPaused(false);
        }

        if (HeldFor(ref _slowedSince, state.ConsumerDelayMs > 0, ResetDelayAfter))
        {
            session.SetConsumerDelay(0);
        }

        if (HeldFor(ref _stoppedSince, !state.Running, RestartAfter))
        {
            session.Start();
        }
    }

    // True once the condition has held, without a break, for the given time. The clock then starts again.
    private bool HeldFor(ref long? since, bool holds, TimeSpan limit)
    {
        if (!holds)
        {
            since = null;
            return false;
        }

        since ??= timeProvider.GetTimestamp();
        if (timeProvider.GetElapsedTime(since.Value) < limit)
        {
            return false;
        }

        since = null;
        return true;
    }
}

/// <summary>Runs the guard's check once a second for as long as the host is up.</summary>
public sealed class DemoGuardService(DemoGuard guard, TimeProvider timeProvider) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1), timeProvider);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                guard.Check();
            }
        }
        catch (OperationCanceledException)
        {
            // The host is stopping.
        }
    }
}
