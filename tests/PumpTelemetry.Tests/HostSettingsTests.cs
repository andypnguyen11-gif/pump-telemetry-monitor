using PumpTelemetry.Dashboard;
using PumpTelemetry.Mqtt;

namespace PumpTelemetry.Tests;

public class HostSettingsTests
{
    private static Func<string, string?> Environment(params (string Name, string Value)[] variables) =>
        name => variables.FirstOrDefault(v => v.Name == name).Value;

    [Fact]
    public void With_nothing_set_the_host_listens_on_the_local_address()
    {
        var settings = HostSettings.From(Environment());

        Assert.Equal("http://localhost:5180", settings.Url);
    }

    [Fact]
    public void A_port_makes_the_host_listen_on_every_interface()
    {
        var settings = HostSettings.From(Environment(("PORT", "8080")));

        Assert.Equal("http://0.0.0.0:8080", settings.Url);
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("0")]
    [InlineData("70000")]
    public void A_port_that_is_not_a_valid_number_is_refused(string port)
    {
        var error = Assert.Throws<InvalidOperationException>(() => HostSettings.From(Environment(("PORT", port))));

        Assert.Equal($"PORT must be a number from 1 to 65535, but was '{port}'.", error.Message);
    }

    [Fact]
    public void With_nothing_set_nothing_is_stored_and_retention_is_a_day()
    {
        var settings = HostSettings.From(Environment());

        Assert.Null(settings.DatabaseUrl);
        Assert.Equal(TimeSpan.FromHours(24), settings.Retention);
    }

    [Fact]
    public void The_database_and_the_retention_period_come_from_the_environment()
    {
        var settings = HostSettings.From(Environment(
            ("DATABASE_URL", "postgresql://pump:pw@db:5432/telemetry"),
            ("RETENTION_HOURS", "6")));

        Assert.Equal("postgresql://pump:pw@db:5432/telemetry", settings.DatabaseUrl);
        Assert.Equal(TimeSpan.FromHours(6), settings.Retention);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("soon")]
    public void A_retention_period_that_is_not_a_positive_number_is_refused(string hours)
    {
        var error = Assert.Throws<InvalidOperationException>(() => HostSettings.From(Environment(("RETENTION_HOURS", hours))));

        Assert.Equal($"RETENTION_HOURS must be a whole number of 1 or more, but was '{hours}'.", error.Message);
    }

    [Fact]
    public void Metrics_are_sent_nowhere_unless_an_address_is_given()
    {
        var unset = HostSettings.From(Environment());
        var set = HostSettings.From(Environment(("OTEL_EXPORTER_OTLP_METRICS_ENDPOINT", "http://prometheus:9090/api/v1/otlp/v1/metrics")));

        Assert.Null(unset.MetricsEndpoint);
        Assert.Equal(new Uri("http://prometheus:9090/api/v1/otlp/v1/metrics"), set.MetricsEndpoint);
    }

    [Fact]
    public void A_metrics_address_that_is_not_a_full_address_is_refused()
    {
        var error = Assert.Throws<InvalidOperationException>(
            () => HostSettings.From(Environment(("OTEL_EXPORTER_OTLP_METRICS_ENDPOINT", "prometheus"))));

        Assert.Equal("OTEL_EXPORTER_OTLP_METRICS_ENDPOINT must be a full address, but was 'prometheus'.", error.Message);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("simulator")]
    public void Devices_are_simulated_inside_the_host_unless_mqtt_is_asked_for(string? ingest)
    {
        var settings = HostSettings.From(name => name == "INGEST" ? ingest : null);

        Assert.Null(settings.Mqtt);
    }

    [Fact]
    public void Mqtt_ingest_defaults_to_a_broker_on_this_machine()
    {
        var settings = HostSettings.From(Environment(("INGEST", "mqtt")));

        Assert.Equal(new MqttEndpoint("localhost", 1883), settings.Mqtt);
    }

    [Fact]
    public void The_broker_address_comes_from_the_environment()
    {
        var settings = HostSettings.From(Environment(("INGEST", "mqtt"), ("MQTT_HOST", "mosquitto"), ("MQTT_PORT", "1884")));

        Assert.Equal(new MqttEndpoint("mosquitto", 1884), settings.Mqtt);
    }

    [Fact]
    public void An_unknown_ingest_mode_is_refused()
    {
        var error = Assert.Throws<InvalidOperationException>(() => HostSettings.From(Environment(("INGEST", "kafka"))));

        Assert.Equal("INGEST must be 'simulator' or 'mqtt', but was 'kafka'.", error.Message);
    }

    [Fact]
    public void A_broker_port_that_is_not_a_valid_number_is_refused()
    {
        var error = Assert.Throws<InvalidOperationException>(
            () => HostSettings.From(Environment(("INGEST", "mqtt"), ("MQTT_PORT", "many"))));

        Assert.Equal("MQTT_PORT must be a number from 1 to 65535, but was 'many'.", error.Message);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("false", false)]
    [InlineData("true", true)]
    public void Demo_mode_is_off_unless_it_is_switched_on(string? value, bool expected)
    {
        var settings = HostSettings.From(name => name == "DEMO_MODE" ? value : null);

        Assert.Equal(expected, settings.DemoMode);
    }

    [Fact]
    public void A_demo_mode_that_is_neither_true_nor_false_is_refused()
    {
        var error = Assert.Throws<InvalidOperationException>(() => HostSettings.From(Environment(("DEMO_MODE", "yes"))));

        Assert.Equal("DEMO_MODE must be 'true' or 'false', but was 'yes'.", error.Message);
    }
}
