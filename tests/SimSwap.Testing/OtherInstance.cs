using Microsoft.EntityFrameworkCore;

namespace SimSwap.Testing;

/// <summary>
/// Another instance of the app, part way through its work: it has run one statement in a transaction
/// that is still open. Makes a race happen the same way every time.
/// </summary>
public sealed class OtherInstance : IAsyncDisposable
{
    private readonly DbContext _db;

    private OtherInstance(string connectionString) =>
        _db = new DbContext(new DbContextOptionsBuilder().UseSqlServer(connectionString).Options);

    /// <summary>Runs <paramref name="statement"/> and leaves its transaction open.</summary>
    public static async Task<OtherInstance> StartAsync(string connectionString, FormattableString statement, CancellationToken cancellationToken)
    {
        var other = new OtherInstance(connectionString);
        await other._db.Database.BeginTransactionAsync(cancellationToken);
        await other._db.Database.ExecuteSqlAsync(statement, cancellationToken);
        return other;
    }

    /// <summary>Commits once <paramref name="work"/> is waiting for this transaction, or has finished without waiting.</summary>
    public async Task CommitWhenBlockingAsync(Task work, CancellationToken cancellationToken)
    {
        await WaitUntilBlockedAsync(1, work, cancellationToken);
        await _db.Database.CommitTransactionAsync(cancellationToken);
    }

    /// <summary>
    /// Waits until this many requests to the database wait for a lock, whoever holds it, or
    /// <paramref name="work"/> has finished without waiting.
    /// </summary>
    public async Task WaitUntilBlockedAsync(int requests, Task work, CancellationToken cancellationToken)
    {
        while (!work.IsCompleted && await _db.Database
            .SqlQuery<int>($"SELECT COUNT(*) AS [Value] FROM sys.dm_exec_requests WHERE blocking_session_id <> 0 AND database_id = DB_ID()")
            .SingleAsync(cancellationToken) < requests)
        {
            await Task.Delay(20, cancellationToken);
        }

    }

    public ValueTask DisposeAsync() => _db.DisposeAsync();
}
