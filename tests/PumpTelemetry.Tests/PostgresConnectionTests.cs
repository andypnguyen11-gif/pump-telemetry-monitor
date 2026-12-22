using PumpTelemetry.Dashboard.Storage;

namespace PumpTelemetry.Tests;

public class PostgresConnectionTests
{
    [Fact]
    public void A_database_url_becomes_a_connection_string()
    {
        var connectionString = PostgresConnection.ToConnectionString("postgresql://pump:s3cr%40t@db.internal:6543/telemetry");

        Assert.Equal("Host=db.internal;Port=6543;Database=telemetry;Username=pump;Password=s3cr@t;GSS Encryption Mode=Disable", connectionString);
    }

    [Fact]
    public void A_url_with_no_port_uses_the_postgres_default()
    {
        var connectionString = PostgresConnection.ToConnectionString("postgres://pump:pw@localhost/telemetry");

        Assert.Equal("Host=localhost;Port=5432;Database=telemetry;Username=pump;Password=pw;GSS Encryption Mode=Disable", connectionString);
    }

    [Fact]
    public void A_connection_string_keeps_its_own_values()
    {
        var connectionString = PostgresConnection.ToConnectionString("Host=localhost;Database=telemetry");

        Assert.Equal("Host=localhost;Database=telemetry;GSS Encryption Mode=Disable", connectionString);
    }
}
