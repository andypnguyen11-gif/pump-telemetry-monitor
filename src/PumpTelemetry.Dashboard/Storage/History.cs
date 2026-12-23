using PumpTelemetry.Models;

namespace PumpTelemetry.Dashboard.Storage;

/// <summary>One device's worst values over one stretch of time. Time is the start of the stretch.</summary>
public sealed record HistoryPoint(
    string DeviceId,
    DateTimeOffset Time,
    double Pressure,
    double Temperature,
    double Flow,
    double Vibration);

/// <summary>A point as the browser receives it. T is milliseconds since 1970, which is what a chart's axis wants.</summary>
public sealed record HistoryPointDto(long T, double Pressure, double Temperature, double Flow, double Vibration);

public sealed record HistorySeriesDto(string DeviceId, IReadOnlyList<HistoryPointDto> Points);

/// <summary>
/// What GET /api/history answers. Stored is false when the host has no database, and then there is
/// nothing from before the page was opened. Alerts are newest first.
/// </summary>
public sealed record HistoryDto(
    bool Stored,
    int BucketSeconds,
    IReadOnlyList<HistorySeriesDto> Series,
    IReadOnlyList<AlertDto> Alerts)
{
    public const int MaxMinutes = 24 * 60;

    public const int MaxAlerts = 500;

    /// <summary>About this many points a pump, whatever the time span, so the answer stays small.</summary>
    public const int TargetPoints = 240;

    /// <summary>The stretch of time one point stands for: whole seconds, and at least one.</summary>
    public static TimeSpan BucketFor(TimeSpan span) =>
        TimeSpan.FromSeconds(Math.Max(1, Math.Ceiling(span.TotalSeconds / TargetPoints)));

    public static HistoryDto Empty(TimeSpan bucket) => new(false, (int)bucket.TotalSeconds, [], []);

    public static HistoryDto From(TimeSpan bucket, IReadOnlyList<HistoryPoint> points, IReadOnlyList<Alert> alerts) => new(
        true,
        (int)bucket.TotalSeconds,
        points
            .GroupBy(point => point.DeviceId)
            .Select(device => new HistorySeriesDto(
                device.Key,
                device
                    .Select(point => new HistoryPointDto(
                        point.Time.ToUnixTimeMilliseconds(),
                        Math.Round(point.Pressure, 2),
                        Math.Round(point.Temperature, 2),
                        Math.Round(point.Flow, 1),
                        Math.Round(point.Vibration, 2)))
                    .ToList()))
            .ToList(),
        alerts.Select(AlertDto.From).ToList());
}
