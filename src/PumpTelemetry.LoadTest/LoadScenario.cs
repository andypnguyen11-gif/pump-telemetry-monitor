using System.Diagnostics;
using PumpTelemetry.Alerts;
using PumpTelemetry.Dashboard;
using PumpTelemetry.Dashboard.Storage;
using PumpTelemetry.Models;
using PumpTelemetry.Pipeline;

namespace PumpTelemetry.LoadTest;

/// <summary>One measured run: how hard the pipeline was pushed and how it coped.</summary>
public sealed record LoadResult(
    string Name,
    int Devices,
    double OfferedPerSecond,
    double HandledPerSecond,
    double DroppedPercent,
    double P50Milliseconds,
    double P99Milliseconds,
    double MaxMilliseconds,
    StorageStats? Storage);

/// <summary>
/// Drives the real pipeline with synthetic readings and measures it. The channel, the consumer and the
/// detector are the ones the app runs. Only the producers differ: they send as fast as they are told
/// to, where a simulated pump sends about three readings a second.
/// </summary>
public static class LoadScenario
{
    /// <param name="ratePerSecond">Readings per second across all devices. Null means as fast as the producers can write.</param>
    public static async Task<LoadResult> RunAsync(
        string name,
        int devices,
        double? ratePerSecond,
        TimeSpan duration,
        int capacity,
        TelemetryStore? store = null)
    {
        var latency = new LatencyRecorder();
        var writer = store is null ? null : new StorageWriter(store.WriteAsync, TimeProvider.System);
        IPipelineObserver observer = writer is null ? latency : new CompositeObserver([latency, writer]);

        var pipeline = new TelemetryPipeline(
            new AlertDetector(new AlertOptions(), TimeProvider.System),
            new CountingSink(),
            capacity,
            observer);
        var consumer = pipeline.RunAsync();
        var storing = writer?.RunAsync() ?? Task.CompletedTask;

        using var stop = new CancellationTokenSource();
        var started = Stopwatch.GetTimestamp();
        var producers = Enumerable.Range(1, devices)
            .Select(device => Task.Run(() => ProduceAsync(pipeline, $"pump-{device}", ratePerSecond / devices, stop.Token)))
            .ToList();

        await Task.Delay(duration);
        await stop.CancelAsync();
        var written = (await Task.WhenAll(producers)).Sum();
        var producing = Stopwatch.GetElapsedTime(started);

        pipeline.Writer.Complete();
        await consumer;
        writer?.Complete();
        await storing;

        var stats = pipeline.Stats;
        return new LoadResult(
            name,
            devices,
            written / producing.TotalSeconds,
            stats.ReadingsProcessed / producing.TotalSeconds,
            written == 0 ? 0 : 100.0 * stats.ReadingsDropped / written,
            latency.Percentile(50),
            latency.Percentile(99),
            latency.Percentile(100),
            writer?.Stats);
    }

    // Writes readings for one device and returns how many it wrote. Every reading is a normal one, so
    // the run measures the pipeline and not the cost of printing alerts.
    private static async Task<long> ProduceAsync(TelemetryPipeline pipeline, string deviceId, double? ratePerSecond, CancellationToken stop)
    {
        var started = Stopwatch.GetTimestamp();
        long sent = 0;
        while (!stop.IsCancellationRequested)
        {
            // Paced: send whatever is owed for the time that has passed, then yield for about a millisecond.
            // Unpaced: send in bursts and yield between them so the consumer gets a turn on a busy machine.
            var due = ratePerSecond is { } rate
                ? (long)(Stopwatch.GetElapsedTime(started).TotalSeconds * rate) - sent
                : 1_000;

            for (var i = 0; i < due; i++)
            {
                sent++;
                var reading = new TelemetryReading(deviceId, DateTimeOffset.UtcNow, 70.0 + (sent % 20), 40.0, 400.0, 1.0, 42.0, sent);
                pipeline.Writer.TryWrite(new TelemetryMessage.Reading(reading, Stopwatch.GetTimestamp()));
            }

            if (ratePerSecond is null)
            {
                await Task.Yield();
            }
            else
            {
                await Task.Delay(1, CancellationToken.None);
            }
        }

        return sent;
    }

    private sealed class CountingSink : IAlertSink
    {
        public void Write(Alert alert)
        {
        }
    }
}
