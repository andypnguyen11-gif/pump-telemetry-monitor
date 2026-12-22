using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using PumpTelemetry.Mqtt;

namespace PumpTelemetry.IntegrationTests;

/// <summary>One Mosquitto broker shared by every test in the collection. It accepts anyone, like the one in Compose.</summary>
public sealed class MosquittoFixture : IAsyncLifetime
{
    private const int MqttPort = 1883;

    private readonly IContainer _container = new ContainerBuilder("eclipse-mosquitto:2")
        .WithCommand("mosquitto", "-c", "/mosquitto-no-auth.conf")
        .WithPortBinding(MqttPort, assignRandomHostPort: true)
        .WithWaitStrategy(Wait.ForUnixContainer().UntilInternalTcpPortIsAvailable(MqttPort))
        .Build();

    public MqttEndpoint Endpoint => new(_container.Hostname, _container.GetMappedPublicPort(MqttPort));

    public Task InitializeAsync() => _container.StartAsync();

    public Task DisposeAsync() => _container.DisposeAsync().AsTask();
}

[CollectionDefinition(Name)]
public sealed class MosquittoCollection : ICollectionFixture<MosquittoFixture>
{
    public const string Name = "mosquitto";
}
