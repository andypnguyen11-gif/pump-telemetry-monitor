using System.Diagnostics.Metrics;

namespace PumpTelemetry.Tests;

/// <summary>Collects everything one meter records, so a test can read back exact values and tags.</summary>
internal sealed class MeterRecorder : IDisposable
{
    private readonly MeterListener _listener = new();
    private readonly List<(string Name, double Value, string Tags)> _recorded = [];

    public MeterRecorder(Meter meter)
    {
        _listener.InstrumentPublished = (instrument, listener) =>
        {
            if (ReferenceEquals(instrument.Meter, meter))
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        _listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) => Record(instrument, value, tags));
        _listener.SetMeasurementEventCallback<int>((instrument, value, tags, _) => Record(instrument, value, tags));
        _listener.SetMeasurementEventCallback<double>((instrument, value, tags, _) => Record(instrument, value, tags));
        _listener.Start();
    }

    /// <summary>What an instrument has recorded so far, oldest first.</summary>
    public (double Value, string Tags)[] Named(string name) =>
        _recorded.Where(r => r.Name == name).Select(r => (r.Value, r.Tags)).ToArray();

    /// <summary>Reads every gauge now and returns only what that reading produced for one of them.</summary>
    public (double Value, string Tags)[] Observe(string name)
    {
        _recorded.Clear();
        _listener.RecordObservableInstruments();
        return Named(name);
    }

    public void Dispose() => _listener.Dispose();

    private void Record(Instrument instrument, double value, ReadOnlySpan<KeyValuePair<string, object?>> tags)
    {
        var text = new List<string>();
        foreach (var tag in tags)
        {
            text.Add($"{tag.Key}={tag.Value}");
        }

        _recorded.Add((instrument.Name, value, string.Join(",", text)));
    }
}
