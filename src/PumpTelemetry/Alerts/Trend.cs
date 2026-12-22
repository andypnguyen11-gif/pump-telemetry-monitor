namespace PumpTelemetry.Alerts;

/// <summary>A value that is rising fast enough to pass its limit soon.</summary>
internal readonly record struct Projection(double RatePerSecond, double SecondsToLimit);

/// <summary>
/// Follows one measurement on one device and says when it is on course to pass its limit. It keeps a
/// smoothed value and a smoothed rate of change, each an exponential average, so one noisy reading
/// moves neither very far. A few arithmetic operations per reading, and nothing allocated.
/// </summary>
internal sealed class Trend
{
    private bool _started;
    private bool _warned;
    private double _value;
    private double _rate;

    /// <summary>
    /// Takes the next value and how long after the previous one it arrived. Returns a projection the
    /// first time the value is on course to pass <paramref name="limit"/> within <paramref name="horizon"/>,
    /// and not again until the value has stopped rising.
    /// </summary>
    public Projection? Update(double value, TimeSpan sincePrevious, double limit, TimeSpan horizon, TimeSpan smoothing)
    {
        // At or past the limit there is nothing left to predict, and the limit's own alert speaks for it.
        // Leaving such a reading out also stops one stray spike from looking like a steep climb.
        if (value >= limit)
        {
            return null;
        }

        if (!_started)
        {
            _value = value;
            _started = true;
            return null;
        }

        // Two readings with the same stamp have no rate of change between them.
        var seconds = sincePrevious.TotalSeconds;
        if (seconds <= 0.0)
        {
            return null;
        }

        // The weight a reading gets depends on how long it has been since the last one, so readings
        // that arrive at uneven intervals are smoothed over the same span of time.
        var weight = 1.0 - Math.Exp(-seconds / smoothing.TotalSeconds);
        var previous = _value;
        _value += weight * (value - _value);
        _rate += weight * (((_value - previous) / seconds) - _rate);

        if (_rate <= 0.0)
        {
            _warned = false;
            return null;
        }

        var secondsToLimit = (limit - _value) / _rate;
        if (_warned || secondsToLimit > horizon.TotalSeconds)
        {
            return null;
        }

        _warned = true;
        return new Projection(_rate, secondsToLimit);
    }

    /// <summary>Forgets everything, so the next value is taken as a fresh start.</summary>
    public void Reset()
    {
        _started = false;
        _warned = false;
        _rate = 0.0;
    }
}
