using PumpTelemetry.Models;

namespace PumpTelemetry.Alerts;

/// <summary>
/// Whether one measurement on one device is past its warning or critical limit. It behaves the way a
/// plant alarm does: it reports the moment a level is entered, stays quiet while the value remains
/// there, and lets go only when the value has come back through the limit by a margin.
/// </summary>
internal sealed class LimitState
{
    /// <summary>The level the measurement is held at, or null when it is normal.</summary>
    public AlertSeverity? Level { get; private set; }

    /// <summary>Takes the next value and returns the level it has just entered, or null when nothing new began.</summary>
    public AlertSeverity? Update(double value, double warning, double critical, double clearMargin)
    {
        AlertSeverity? reached = value > critical ? AlertSeverity.Critical
            : value > warning ? AlertSeverity.Warning
            : null;

        if (reached is { } entered && (Level is null || entered > Level))
        {
            Level = entered;
            return entered;
        }

        // Nothing new. Work out which level, if any, the value is still close enough to keep.
        var keep = 1.0 - clearMargin;
        Level = Level switch
        {
            AlertSeverity.Critical when value > critical * keep => AlertSeverity.Critical,
            not null when value > warning * keep => AlertSeverity.Warning,
            _ => null,
        };

        return null;
    }
}
