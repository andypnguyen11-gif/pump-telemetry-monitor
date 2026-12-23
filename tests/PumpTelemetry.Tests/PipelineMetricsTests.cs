using System.Diagnostics.Metrics;
using Microsoft.Extensions.Time.Testing;
using PumpTelemetry.Dashboard.Metrics;
using PumpTelemetry.Dashboard.Storage;
using PumpTelemetry.Models;
using PumpTelemetry.Pipeline;

namespace PumpTelemetry.Tests;

public class PipelineMetricsTests : IDisposable
{
    private static readonly DateTimeOffset Start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    // Used purely as a source of timestamps: nothing here waits on it.
    private readonly FakeTimeProvider _clock = new(Start);
    private readonly MeterListener _listener = new();
    private readonly List<(string Name, double Value, string Tags)> _recorded = [];
    private PipelineMetrics? _metrics;

    /// <summary>Creates the metrics and starts collecting everything they record.</summary>
    private PipelineMetrics Metrics(StorageWriter? storage = null)
    {
        _metrics = new PipelineMetrics(_clock, storage);
        _listener.InstrumentPublished = (instrument, listener) =>
        {
            if (ReferenceEquals(instrument.Meter, _metrics.Meter))
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        _listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) => Record(instrument, value, tags));
        _listener.SetMeasurementEventCallback<int>((instrument, value, tags, _) => Record(instrument, value, tags));
        _listener.SetMeasurementEventCallback<double>((instrument, value, tags, _) => Record(instrument, value, tags));
        _listener.Start();
        return _metrics;
    }

    private void Record(Instrument instrument, double value, ReadOnlySpan<KeyValuePair<string, object?>> tags)
    {
        var text = new List<string>();
        foreach (var tag in tags)
        {
            text.Add($"{tag.Key}={tag.Value}");
        }

        _recorded.Add((instrument.Name, value, string.Join(",", text)));
    }

    private (string Name, double Value, string Tags)[] Named(string name) => _recorded.Where(r => r.Name == name).ToArray();

    private MessageHandled Reading(string deviceId, long stamp, int depth = 0, params Alert[] alerts) => new(
        new TelemetryMessage.Reading(new TelemetryReading(deviceId, Start, 70.0, 40.0, 400.0, 1.0, 42.0, 1), stamp),
        alerts,
        [],
        [],
        depth,
        new PipelineStats());

    public void Dispose()
    {
        _listener.Dispose();
        _metrics?.Dispose();
    }

    [Fact]
    public async Task A_handled_reading_is_counted_for_its_device()
    {
        var metrics = Metrics();

        await metrics.OnMessageHandledAsync(Reading("pump-2", _clock.GetTimestamp()));

        Assert.Equal([("pump.readings.processed", 1, "device=pump-2")], Named("pump.readings.processed"));
    }

    [Fact]
    public async Task A_tick_is_not_counted_as_a_reading()
    {
        var metrics = Metrics();

        await metrics.OnMessageHandledAsync(new MessageHandled(new TelemetryMessage.Tick(_clock.GetTimestamp()), [], [], [], 0, new PipelineStats()));

        Assert.Empty(Named("pump.readings.processed"));
        Assert.Single(Named("pump.channel.wait"));
    }

    [Fact]
    public async Task The_wait_is_the_time_from_the_stamp_on_the_message_to_now()
    {
        var metrics = Metrics();
        var stamp = _clock.GetTimestamp();
        _clock.Advance(TimeSpan.FromMilliseconds(250));

        await metrics.OnMessageHandledAsync(Reading("pump-1", stamp));

        Assert.Equal([("pump.channel.wait", 250, "")], Named("pump.channel.wait"));
    }

    [Fact]
    public async Task Each_alert_is_counted_by_type_severity_and_device()
    {
        var metrics = Metrics();
        var alert = new Alert(AlertType.PressureHigh, AlertSeverity.Critical, "pump-2", Start, "pressure 130.0 psi is above 100.0");

        await metrics.OnMessageHandledAsync(Reading("pump-2", _clock.GetTimestamp(), 0, alert));

        Assert.Equal([("pump.alerts.raised", 1, "type=PressureHigh,severity=Critical,device=pump-2")], Named("pump.alerts.raised"));
    }

    [Fact]
    public void A_dropped_reading_is_counted_for_its_device()
    {
        var metrics = Metrics();

        metrics.OnReadingDropped(new TelemetryReading("pump-3", Start, 70.0, 40.0, 400.0, 1.0, 42.0, 9));

        Assert.Equal([("pump.readings.dropped", 1, "device=pump-3")], Named("pump.readings.dropped"));
    }

    [Fact]
    public async Task The_depth_gauge_reports_the_depth_after_the_last_handled_message()
    {
        var metrics = Metrics();
        await metrics.OnMessageHandledAsync(Reading("pump-1", _clock.GetTimestamp(), depth: 12));
        await metrics.OnMessageHandledAsync(Reading("pump-1", _clock.GetTimestamp(), depth: 37));

        _listener.RecordObservableInstruments();

        Assert.Equal([("pump.channel.depth", 37, "")], Named("pump.channel.depth"));
    }

    [Fact]
    public async Task Storage_counters_report_what_the_writer_has_done()
    {
        var writer = new StorageWriter(
            (_, _, _) => Task.CompletedTask,
            TimeProvider.System,
            new StorageWriterOptions { Linger = TimeSpan.Zero, RetryDelay = TimeSpan.Zero });
        Metrics(writer);
        await writer.OnMessageHandledAsync(Reading("pump-1", 1));
        await writer.OnMessageHandledAsync(Reading("pump-1", 2));
        writer.Complete();
        await writer.RunAsync().WaitAsync(TimeSpan.FromSeconds(10));

        _listener.RecordObservableInstruments();

        Assert.Equal(
            [("pump.storage.rows.written", 2, "kind=reading"), ("pump.storage.rows.written", 0, "kind=alert")],
            Named("pump.storage.rows.written"));
        Assert.Equal([("pump.storage.rows.dropped", 0, "")], Named("pump.storage.rows.dropped"));
    }

    [Fact]
    public void Without_storage_there_are_no_storage_counters()
    {
        Metrics();

        _listener.RecordObservableInstruments();

        Assert.DoesNotContain(_recorded, r => r.Name.StartsWith("pump.storage.", StringComparison.Ordinal));
    }
}
