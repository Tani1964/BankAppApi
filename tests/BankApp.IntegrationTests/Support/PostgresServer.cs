using Npgsql;
using Testcontainers.PostgreSql;

namespace BankApp.IntegrationTests.Support;

/// <summary>
/// One real PostgreSQL server for the whole test run, with a separate database per test class.
/// Set BANKAPP_TEST_POSTGRES to use an existing server instead of starting a container.
/// </summary>
public static class PostgresServer
{
    private static readonly Lazy<Task<string>> Server = new(StartAsync);

    public static async Task<string> CreateDatabaseAsync()
    {
        var server = await Server.Value;
        var name = $"bank_{Guid.NewGuid():N}";
        await using var connection = new NpgsqlConnection(server);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand($"CREATE DATABASE {name}", connection);
        await command.ExecuteNonQueryAsync();
        return new NpgsqlConnectionStringBuilder(server) { Database = name, MaxPoolSize = 30 }.ConnectionString;
    }

    private static async Task<string> StartAsync()
    {
        if (Environment.GetEnvironmentVariable("BANKAPP_TEST_POSTGRES") is { Length: > 0 } existing) return existing;

        var container = new PostgreSqlBuilder("postgres:17-alpine")
            .WithCommand("-c", "fsync=off", "-c", "max_connections=300") // Faster; locking works the same.
            .Build();
        await container.StartAsync();
        return container.GetConnectionString();
    }
}
