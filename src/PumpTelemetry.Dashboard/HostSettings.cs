using PumpTelemetry.Mqtt;

namespace PumpTelemetry.Dashboard;

/// <summary>
/// Everything the host reads from its environment. The core app has no settings outside its code; the
/// host needs a few, because where it listens and what it connects to differ between a laptop and a container.
/// </summary>
public sealed record HostSettings
{
    public const string LocalUrl = "http://localhost:5180";

    /// <summary>Where the web server listens. A container is given PORT and must accept traffic from outside itself.</summary>
    public string Url { get; init; } = LocalUrl;

    /// <summary>The Postgres database to store readings and alerts in. Null means nothing is stored.</summary>
    public string? DatabaseUrl { get; init; }

    /// <summary>Stored readings and alerts older than this are deleted.</summary>
    public TimeSpan Retention { get; init; } = TimeSpan.FromHours(24);

    /// <summary>
    /// Where to send metrics, as an OTLP over HTTP address. Null means the metrics are recorded but sent nowhere.
    /// </summary>
    public Uri? MetricsEndpoint { get; init; }

    /// <summary>
    /// The broker to take readings from. Null means the devices are simulated inside the host, which
    /// needs nothing else running.
    /// </summary>
    public MqttEndpoint? Mqtt { get; init; }

    /// <summary>
    /// True when the page is open to the public. The host then undoes a pause, a stop, or a slowed
    /// consumer after a short while, and limits how fast one address can press the controls.
    /// </summary>
    public bool DemoMode { get; init; }

    /// <summary>Reads the settings through <paramref name="get"/>, which returns null for a name that is not set.</summary>
    public static HostSettings From(Func<string, string?> get)
    {
        var settings = new HostSettings();

        if (get("PORT") is { Length: > 0 } port)
        {
            if (!int.TryParse(port, out var number) || number is < 1 or > 65535)
            {
                throw new InvalidOperationException($"PORT must be a number from 1 to 65535, but was '{port}'.");
            }

            settings = settings with { Url = $"http://0.0.0.0:{number}" };
        }

        if (get("DATABASE_URL") is { Length: > 0 } databaseUrl)
        {
            settings = settings with { DatabaseUrl = databaseUrl };
        }

        if (get("OTEL_EXPORTER_OTLP_METRICS_ENDPOINT") is { Length: > 0 } endpoint)
        {
            if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri))
            {
                throw new InvalidOperationException($"OTEL_EXPORTER_OTLP_METRICS_ENDPOINT must be a full address, but was '{endpoint}'.");
            }

            settings = settings with { MetricsEndpoint = uri };
        }

        switch (get("INGEST"))
        {
            case null or "" or "simulator":
                break;
            case "mqtt":
                var mqttPort = 1883;
                if (get("MQTT_PORT") is { Length: > 0 } text && (!int.TryParse(text, out mqttPort) || mqttPort is < 1 or > 65535))
                {
                    throw new InvalidOperationException($"MQTT_PORT must be a number from 1 to 65535, but was '{text}'.");
                }

                settings = settings with
                {
                    Mqtt = new MqttEndpoint(get("MQTT_HOST") is { Length: > 0 } mqttHost ? mqttHost : "localhost", mqttPort),
                };
                break;
            case var other:
                throw new InvalidOperationException($"INGEST must be 'simulator' or 'mqtt', but was '{other}'.");
        }

        switch (get("DEMO_MODE"))
        {
            case null or "" or "false":
                break;
            case "true":
                settings = settings with { DemoMode = true };
                break;
            case var other:
                throw new InvalidOperationException($"DEMO_MODE must be 'true' or 'false', but was '{other}'.");
        }

        if (get("RETENTION_HOURS") is { Length: > 0 } hours)
        {
            if (!int.TryParse(hours, out var number) || number < 1)
            {
                throw new InvalidOperationException($"RETENTION_HOURS must be a whole number of 1 or more, but was '{hours}'.");
            }

            settings = settings with { Retention = TimeSpan.FromHours(number) };
        }

        return settings;
    }
}
