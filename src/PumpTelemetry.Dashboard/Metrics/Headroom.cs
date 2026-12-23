namespace PumpTelemetry.Dashboard.Metrics;

/// <summary>
/// How far a value is from a limit, as a percentage of that limit. 100 is far away, 0 is at the limit,
/// and below zero is past it. The answer is kept within -100 to 100 so one wild reading cannot flatten a chart.
/// </summary>
public static class Headroom
{
    /// <summary>For a limit the value must stay under, such as pressure.</summary>
    public static double Under(double value, double limit) => Clamp((limit - value) / limit * 100.0);

    /// <summary>For a limit the value must stay over, such as flow.</summary>
    public static double Over(double value, double limit) => Clamp((value - limit) / limit * 100.0);

    private static double Clamp(double percent) => Math.Clamp(percent, -100.0, 100.0);
}
