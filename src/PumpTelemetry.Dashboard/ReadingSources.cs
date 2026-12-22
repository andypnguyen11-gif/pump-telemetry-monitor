using PumpTelemetry.Mqtt;
using PumpTelemetry.Pipeline;
using PumpTelemetry.Simulation;

namespace PumpTelemetry.Dashboard;

/// <summary>
/// Where one run gets its readings: the producers to start, and a way to ask a device for a fault.
/// There are two, which is why this is an interface: simulators inside this process, and real
/// messages from an MQTT broker.
/// </summary>
public interface IReadingSource : IAsyncDisposable
{
    IReadOnlyList<TelemetryProducer> Producers { get; }

    /// <summary>False when the request could not be delivered.</summary>
    ValueTask<bool> RequestFaultAsync(string deviceId, DeviceFault fault);
}

/// <summary>The devices as tasks inside this process, one producer each. This is what the console app runs.</summary>
public sealed class SimulatorSource(IReadOnlyList<DeviceProfile> devices, TimeProvider timeProvider) : IReadingSource
{
    private readonly List<DeviceSimulator> _simulators =
        devices.Select(device => new DeviceSimulator(device, timeProvider)).ToList();

    public IReadOnlyList<TelemetryProducer> Producers =>
        _simulators.Select(simulator => new TelemetryProducer(simulator.RunAsync)).ToList();

    public ValueTask<bool> RequestFaultAsync(string deviceId, DeviceFault fault)
    {
        var simulator = _simulators.FirstOrDefault(s => s.DeviceId == deviceId);
        simulator?.RequestFault(fault);
        return ValueTask.FromResult(simulator is not null);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

/// <summary>The devices as a separate process. Their readings arrive through an MQTT broker, as one producer.</summary>
public sealed class MqttSource(MqttEndpoint endpoint, TimeProvider timeProvider) : IReadingSource
{
    private readonly MqttReadingSource _source = new(endpoint, timeProvider);

    public IReadOnlyList<TelemetryProducer> Producers => [_source.RunAsync];

    public async ValueTask<bool> RequestFaultAsync(string deviceId, DeviceFault fault) =>
        await _source.RequestFaultAsync(deviceId, fault);

    public ValueTask DisposeAsync() => _source.DisposeAsync();
}
