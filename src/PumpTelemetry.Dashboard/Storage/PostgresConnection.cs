using Npgsql;

namespace PumpTelemetry.Dashboard.Storage;

public static class PostgresConnection
{
    /// <summary>
    /// Hosting platforms hand out a database address as a URL (postgresql://user:password@host:port/name),
    /// while Npgsql wants "Host=...;Port=..." pairs. A value that is not a URL is taken as already in that form.
    /// </summary>
    public static string ToConnectionString(string databaseUrl)
    {
        if (!databaseUrl.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase) &&
            !databaseUrl.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase))
        {
            return WithoutGss(new NpgsqlConnectionStringBuilder(databaseUrl));
        }

        var uri = new Uri(databaseUrl);
        var userInfo = uri.UserInfo.Split(':', 2);

        var builder = new NpgsqlConnectionStringBuilder
        {
            Host = uri.Host,
            Port = uri.Port > 0 ? uri.Port : 5432,
            Database = Uri.UnescapeDataString(uri.AbsolutePath.TrimStart('/')),
            Username = Uri.UnescapeDataString(userInfo[0]),
        };
        if (userInfo.Length == 2)
        {
            builder.Password = Uri.UnescapeDataString(userInfo[1]);
        }

        return WithoutGss(builder);
    }

    // Npgsql otherwise tries Kerberos encryption first, which needs a system library the container image
    // does not have, and logs an error on every new connection before falling back.
    private static string WithoutGss(NpgsqlConnectionStringBuilder builder)
    {
        builder.GssEncryptionMode = GssEncryptionMode.Disable;
        return builder.ConnectionString;
    }
}
