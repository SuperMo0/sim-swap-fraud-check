using DotNet.Testcontainers.Containers;
using Microsoft.Data.SqlClient;
using Testcontainers.MsSql;
using Xunit;

namespace SimSwap.Testing;

/// <summary>A real SQL Server for one test assembly. Each test class gets its own database.</summary>
public sealed class SqlServerFixture : IAsyncLifetime
{
    private const int MaxStarts = 3;
    private MsSqlContainer _container = null!;
    private int _databases;

    public async ValueTask InitializeAsync()
    {
        for (var start = 1; ; start++)
        {
            // Without a limit each server may grow to 80% of the machine, and the test assemblies run side by side.
            _container = new MsSqlBuilder(Images.SqlServer).WithEnvironment("MSSQL_MEMORY_LIMIT_MB", "2048").Build();
            try
            {
                await _container.StartAsync();
                return;
            }
            catch (ContainerNotRunningException) when (start < MaxStarts)
            {
                // SQL Server 2025 before CU12 sometimes crashes while starting, more often when several
                // start at once: https://github.com/microsoft/mssql-docker/issues/974
                await _container.DisposeAsync();
            }
        }
    }

    public async ValueTask DisposeAsync() => await _container.DisposeAsync();

    /// <summary>
    /// A connection string to a database that does not exist yet: the app's migrations create it, as they
    /// do in docker-compose.yml.
    /// </summary>
    public string NewDatabase() => new SqlConnectionStringBuilder(_container.GetConnectionString())
    {
        InitialCatalog = $"test_{Interlocked.Increment(ref _databases)}",
    }.ConnectionString;
}
