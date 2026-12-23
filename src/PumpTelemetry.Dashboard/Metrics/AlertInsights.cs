using System.Diagnostics.Metrics;
using PumpTelemetry.Models;
using PumpTelemetry.Pipeline;

namespace PumpTelemetry.Dashboard.Metrics;

/// <summary>What GET /api/insights answers. An average is null until there is something to average.</summary>
public sealed record InsightsDto(
    int TrendHits,
    int TrendMisses,
    int TrendPending,
    double? AverageLeadSeconds,
    double? LastLeadSeconds,
    int Acknowledged,
    double? AverageAcknowledgeSeconds,
    int UnacknowledgedCritical,
    int UnacknowledgedWarning,
    int ConditionsEnded,
    double? AverageConditionSeconds);

/// <summary>
/// Measures how well the alerting works, where the other metrics measure how well the pipeline does.
/// Did a trend warning come true, and how much notice did it give? How long did an alert wait for an
/// operator? How long did a condition last? It only watches: the detector knows nothing of it.
/// The consumer, web requests, and the thread that collects metrics all call this, so it takes a lock.
/// </summary>
public sealed class AlertInsights : IPipelineObserver, IDisposable
{
    /// <summary>
    /// A trend warning says a limit will be passed within 15 seconds. One that has seen no limit alert
    /// after twice that long is counted as a miss.
    /// </summary>
    public static readonly TimeSpan TrendOutcomeWindow = TimeSpan.FromSeconds(30);

    private static readonly InstrumentAdvice<double> SecondsAdvice = new()
    {
        HistogramBucketBoundaries = [1, 2, 5, 10, 15, 20, 30, 60, 120, 300],
    };

    private readonly TimeProvider _timeProvider;
    private readonly Lock _gate = new();
    private readonly Dictionary<(string DeviceId, AlertType Predicted), long> _pendingTrends = [];
    private readonly Dictionary<(string DeviceId, AlertType Type), Condition> _active = [];

    private readonly Counter<long> _trendOutcomes;
    private readonly Histogram<double> _trendLead;
    private readonly Histogram<double> _acknowledgeTime;
    private readonly Histogram<double> _conditionDuration;

    private int _trendHits;
    private int _trendMisses;
    private double _leadSeconds;
    private double? _lastLeadSeconds;
    private int _acknowledged;
    private double _acknowledgeSeconds;
    private int _conditionsEnded;
    private double _conditionSeconds;

    public AlertInsights(TimeProvider timeProvider)
    {
        _timeProvider = timeProvider;
        Meter = new Meter(PipelineMetrics.MeterName);

        _trendOutcomes = Meter.CreateCounter<long>(
            "pump.trend.warnings",
            "{warning}",
            "Trend warnings by outcome: hit when the limit alert followed, miss when it did not.");
        _trendLead = Meter.CreateHistogram(
            "pump.trend.lead",
            "s",
            "How long before its limit alert a trend warning was raised.",
            advice: SecondsAdvice);
        _acknowledgeTime = Meter.CreateHistogram(
            "pump.alerts.acknowledge.time",
            "s",
            "How long an active alert waited before an operator acknowledged it.",
            advice: SecondsAdvice);
        _conditionDuration = Meter.CreateHistogram(
            "pump.alerts.duration",
            "s",
            "How long an alert's condition lasted before it cleared.",
            advice: SecondsAdvice);

        Meter.CreateObservableGauge(
            "pump.alerts.active",
            ActiveByTypeAndSeverity,
            "{alert}",
            "Conditions that hold right now.");
        Meter.CreateObservableGauge(
            "pump.alerts.unacknowledged",
            () =>
            {
                var now = Snapshot();
                return (Measurement<int>[])
                [
                    new(now.UnacknowledgedCritical, new KeyValuePair<string, object?>("severity", nameof(AlertSeverity.Critical))),
                    new(now.UnacknowledgedWarning, new KeyValuePair<string, object?>("severity", nameof(AlertSeverity.Warning))),
                ];
            },
            "{alert}",
            "Active alerts that no operator has acknowledged yet.");
    }

    public Meter Meter { get; }

    public ValueTask OnMessageHandledAsync(MessageHandled handled)
    {
        // Everything is timed between the stamps on the messages, like the detector's own silence check,
        // so a consumer that has fallen behind does not stretch a lead time or a duration.
        var stamp = handled.Message switch
        {
            TelemetryMessage.Reading reading => reading.ReceivedTimestamp,
            TelemetryMessage.Tick tick => tick.Timestamp,
            _ => throw new InvalidOperationException($"Unknown message type {handled.Message.GetType().Name}"),
        };

        lock (_gate)
        {
            foreach (var alert in handled.Alerts)
            {
                FollowTrend(alert, stamp);
            }

            foreach (var key in _pendingTrends
                .Where(pending => _timeProvider.GetElapsedTime(pending.Value, stamp) > TrendOutcomeWindow)
                .Select(pending => pending.Key)
                .ToList())
            {
                _pendingTrends.Remove(key);
                Miss();
            }

            FollowConditions(handled, stamp);
        }

        return ValueTask.CompletedTask;
    }

    /// <summary>Tells this that an operator has acknowledged an active alert. The first time is the one that counts.</summary>
    public void Acknowledged(string deviceId, AlertType type)
    {
        lock (_gate)
        {
            if (!_active.TryGetValue((deviceId, type), out var condition) || condition.Acknowledged)
            {
                return;
            }

            condition.Acknowledged = true;
            var seconds = _timeProvider.GetElapsedTime(condition.Since).TotalSeconds;
            _acknowledged++;
            _acknowledgeSeconds += seconds;
            _acknowledgeTime.Record(seconds, new KeyValuePair<string, object?>("severity", condition.Severity.ToString()));
        }
    }

    public InsightsDto Snapshot()
    {
        lock (_gate)
        {
            var waiting = _active.Values.Where(condition => !condition.Acknowledged).ToList();
            return new InsightsDto(
                _trendHits,
                _trendMisses,
                _pendingTrends.Count,
                Average(_leadSeconds, _trendHits),
                _lastLeadSeconds,
                _acknowledged,
                Average(_acknowledgeSeconds, _acknowledged),
                waiting.Count(condition => condition.Severity == AlertSeverity.Critical),
                waiting.Count(condition => condition.Severity == AlertSeverity.Warning),
                _conditionsEnded,
                Average(_conditionSeconds, _conditionsEnded));
        }
    }

    public void OnReadingDropped(TelemetryReading reading)
    {
    }

    public void OnShutdownStep(ShutdownStep step)
    {
        // The next run starts with a new detector and nothing active. What was still open when this run
        // ended has no outcome, so it is forgotten and not counted. The totals carry on across runs.
        if (step == ShutdownStep.ConsumerDrained)
        {
            lock (_gate)
            {
                _pendingTrends.Clear();
                _active.Clear();
            }
        }
    }

    public void Dispose() => Meter.Dispose();

    /// <summary>
    /// The limit alert a trend warning predicts. An alert carries its measurement only in its text, which
    /// starts with the measurement's name. Null for any other alert.
    /// </summary>
    public static AlertType? Predicted(Alert alert) => alert switch
    {
        { Type: not AlertType.TrendWarning } => null,
        _ when alert.Detail.StartsWith("pressure ", StringComparison.Ordinal) => AlertType.PressureHigh,
        _ when alert.Detail.StartsWith("vibration ", StringComparison.Ordinal) => AlertType.VibrationHigh,
        _ when alert.Detail.StartsWith("bearing temperature ", StringComparison.Ordinal) => AlertType.TemperatureHigh,
        _ => null,
    };

    private void FollowTrend(Alert alert, long stamp)
    {
        if (Predicted(alert) is { } predicted)
        {
            // A second warning means the first climb stopped short of its limit and the trend was armed again.
            if (_pendingTrends.ContainsKey((alert.DeviceId, predicted)))
            {
                Miss();
            }

            _pendingTrends[(alert.DeviceId, predicted)] = stamp;
            return;
        }

        // The trend aims at the critical limit, so a warning level on the way up is not yet the outcome.
        if (alert.Severity == AlertSeverity.Critical && _pendingTrends.Remove((alert.DeviceId, alert.Type), out var warned))
        {
            var seconds = _timeProvider.GetElapsedTime(warned, stamp).TotalSeconds;
            _trendHits++;
            _leadSeconds += seconds;
            _lastLeadSeconds = seconds;
            _trendOutcomes.Add(1, new KeyValuePair<string, object?>("outcome", "hit"));
            _trendLead.Record(seconds);
        }
    }

    private void Miss()
    {
        _trendMisses++;
        _trendOutcomes.Add(1, new KeyValuePair<string, object?>("outcome", "miss"));
    }

    private void FollowConditions(MessageHandled handled, long stamp)
    {
        foreach (var active in handled.ActiveAlerts)
        {
            if (_active.TryGetValue((active.DeviceId, active.Type), out var known))
            {
                known.Severity = active.Severity;
            }
            else
            {
                _active[(active.DeviceId, active.Type)] = new Condition(stamp, active.Severity);
            }
        }

        foreach (var (key, condition) in _active
            .Where(entry => !handled.ActiveAlerts.Any(a => a.DeviceId == entry.Key.DeviceId && a.Type == entry.Key.Type))
            .ToList())
        {
            _active.Remove(key);
            var seconds = _timeProvider.GetElapsedTime(condition.Since, stamp).TotalSeconds;
            _conditionsEnded++;
            _conditionSeconds += seconds;
            _conditionDuration.Record(seconds, new KeyValuePair<string, object?>("type", key.Type.ToString()));
        }
    }

    private IEnumerable<Measurement<int>> ActiveByTypeAndSeverity()
    {
        lock (_gate)
        {
            return _active
                .GroupBy(entry => (entry.Key.Type, entry.Value.Severity))
                .Select(group => new Measurement<int>(
                    group.Count(),
                    new KeyValuePair<string, object?>("type", group.Key.Type.ToString()),
                    new KeyValuePair<string, object?>("severity", group.Key.Severity.ToString())))
                .ToList();
        }
    }

    private static double? Average(double total, int count) => count == 0 ? null : total / count;

    private sealed class Condition(long since, AlertSeverity severity)
    {
        public long Since { get; } = since;

        public AlertSeverity Severity { get; set; } = severity;

        public bool Acknowledged { get; set; }
    }
}
