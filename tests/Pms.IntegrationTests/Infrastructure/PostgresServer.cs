using Microsoft.Extensions.Configuration;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Pms.IntegrationTests.Infrastructure;

/// <summary>
/// A PostgreSQL server for the test run.
/// Default: a throwaway Testcontainers container (needs Docker).
/// Fallback: set PMS_TEST_POSTGRES (environment variable, or the key of the same name in this project's testsettings.json) to a server-level connection string (a role allowed to CREATE/DROP DATABASE);
/// every database the tests create is named pms_it_* and dropped at the end.
/// </summary>
public sealed class PostgresServer : IAsyncDisposable
{
    public const string EnvVar = "PMS_TEST_POSTGRES";

    private readonly PostgreSqlContainer? _container;
    private readonly string _serverConnectionString;
    private readonly List<string> _databases = [];

    private PostgresServer(PostgreSqlContainer? container, string serverConnectionString)
    {
        _container = container;
        _serverConnectionString = serverConnectionString;
    }

    public static async Task<PostgresServer> StartAsync()
    {
        // Environment variable wins; otherwise tests/Pms.IntegrationTests/testsettings.json (git-ignored, holds a password).
        var external = Environment.GetEnvironmentVariable(EnvVar)
                       ?? new ConfigurationBuilder()
                           .SetBasePath(AppContext.BaseDirectory)
                           .AddJsonFile("testsettings.json", optional: true)
                           .Build()[EnvVar];
        if (!string.IsNullOrWhiteSpace(external))
            return new PostgresServer(null, external);

        var container = new PostgreSqlBuilder("postgres:18-alpine").Build();
        await container.StartAsync();
        return new PostgresServer(container, container.GetConnectionString());
    }

    /// <summary>Creates an empty database and returns its connection string.</summary>
    public async Task<string> CreateDatabaseAsync(string purpose)
    {
        var name = $"pms_it_{purpose}_{Guid.NewGuid():N}"[..40];
        await using (var conn = new NpgsqlConnection(_serverConnectionString))
        {
            await conn.OpenAsync();
            await using var cmd = new NpgsqlCommand($"CREATE DATABASE \"{name}\"", conn);
            await cmd.ExecuteNonQueryAsync();
        }
        _databases.Add(name);
        return new NpgsqlConnectionStringBuilder(_serverConnectionString) { Database = name, Pooling = true }.ConnectionString;
    }

    public async ValueTask DisposeAsync()
    {
        if (_container is not null)
        {
            await _container.DisposeAsync();
            return;
        }

        if (_databases.Count == 0) return;
        NpgsqlConnection.ClearAllPools();
        await using var conn = new NpgsqlConnection(_serverConnectionString);
        await conn.OpenAsync();
        foreach (var db in _databases)
        {
            await using var cmd = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{db}\" WITH (FORCE)", conn);
            await cmd.ExecuteNonQueryAsync();
        }
    }
}
