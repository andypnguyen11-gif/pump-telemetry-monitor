using Npgsql;
using PumpTelemetry.Dashboard.Storage;
using Testcontainers.PostgreSql;

namespace PumpTelemetry.IntegrationTests;

/// <summary>One Postgres container shared by every test in the collection. Each test empties the tables first.</summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("postgres:17-alpine").Build();

    public string ConnectionString => _container.GetConnectionString();

    public NpgsqlDataSource DataSource { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        await _container.StartAsync();
        DataSource = NpgsqlDataSource.Create(ConnectionString);
    }

    public async Task DisposeAsync()
    {
        await DataSource.DisposeAsync();
        await _container.DisposeAsync();
    }

    /// <summary>A store over empty tables.</summary>
    public async Task<TelemetryStore> EmptyStoreAsync()
    {
        var store = new TelemetryStore(DataSource);
        await store.EnsureSchemaAsync();
        await using var truncate = DataSource.CreateCommand("TRUNCATE readings, alerts RESTART IDENTITY");
        await truncate.ExecuteNonQueryAsync();
        return store;
    }
}

[CollectionDefinition(Name)]
public sealed class PostgresCollection : ICollectionFixture<PostgresFixture>
{
    public const string Name = "postgres";
}
