using Microsoft.Data.SqlClient;

namespace SimSwap.Testing;

/// <summary>
/// Another instance of the app, part way through its work: it has run one statement in a transaction
/// that is still open. Makes a race happen the same way every time.
/// </summary>
public sealed class OtherInstance : IAsyncDisposable
{
    private readonly SqlConnection _connection;
    private readonly SqlTransaction _transaction;

    private OtherInstance(SqlConnection connection, SqlTransaction transaction) =>
        (_connection, _transaction) = (connection, transaction);

    /// <summary>Runs <paramref name="statement"/> and leaves its transaction open.</summary>
    public static async Task<OtherInstance> StartAsync(string connectionString, FormattableString statement, CancellationToken cancellationToken)
    {
        var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        var other = new OtherInstance(connection, (SqlTransaction)await connection.BeginTransactionAsync(cancellationToken));
        await using var command = connection.CreateCommand();
        command.Transaction = other._transaction;
        var names = statement.GetArguments().Select((value, i) => command.Parameters.AddWithValue($"@p{i}", value).ParameterName);
        command.CommandText = string.Format(System.Globalization.CultureInfo.InvariantCulture, statement.Format, [.. names]);
        await command.ExecuteNonQueryAsync(cancellationToken);
        return other;
    }

    /// <summary>Commits once <paramref name="work"/> is waiting for this transaction, or has finished without waiting.</summary>
    public async Task CommitWhenBlockingAsync(Task work, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand(
            "SELECT COUNT(*) FROM sys.dm_exec_requests WHERE blocking_session_id = @@SPID", _connection, _transaction);
        while (!work.IsCompleted && (int)(await command.ExecuteScalarAsync(cancellationToken))! == 0)
        {
            await Task.Delay(20, cancellationToken);
        }

        await _transaction.CommitAsync(cancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        await _transaction.DisposeAsync();
        await _connection.DisposeAsync();
    }
}
