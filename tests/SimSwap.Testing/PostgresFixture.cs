using Testcontainers.PostgreSql;
using Xunit;

namespace SimSwap.Testing;

/// <summary>A real PostgreSQL server for one test assembly. Each test class gets its own database.</summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder(Images.Postgres).Build();
    private int _databases;

    public async ValueTask InitializeAsync() => await _container.StartAsync();

    public async ValueTask DisposeAsync() => await _container.DisposeAsync();

    /// <summary>A connection string to a fresh, empty database.</summary>
    public async Task<string> CreateDatabaseAsync()
    {
        var name = $"test_{Interlocked.Increment(ref _databases)}";
        var result = await _container.ExecScriptAsync($"CREATE DATABASE {name};");
        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException(result.Stderr);
        }

        return new Npgsql.NpgsqlConnectionStringBuilder(_container.GetConnectionString()) { Database = name }.ConnectionString;
    }
}
