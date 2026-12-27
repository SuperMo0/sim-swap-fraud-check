using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SimEventsProducer.Data;

namespace SimEventsProducer.Outbox;

/// <summary>
/// Deletes published outbox rows past their retention and expired idempotency
/// keys, once an hour. Safe on every instance: the deletes are idempotent.
/// </summary>
public sealed partial class Housekeeping(
    IServiceScopeFactory scopes,
    IOptions<OutboxOptions> options,
    TimeProvider clock,
    ILogger<Housekeeping> logger) : BackgroundService
{
    /// <summary>
    /// Rows per DELETE. From about 5,000 row locks SQL Server locks the whole table instead,
    /// and every request and the relay would wait.
    /// </summary>
    internal const int BatchSize = 1000;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1), clock);
        do
        {
            try
            {
                await CleanUpAsync(stoppingToken);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                LogFailed(e);
            }
        }
        while (await WaitAsync(timer, stoppingToken));
    }

    internal async Task CleanUpAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<NetworkDbContext>();
        var now = clock.GetUtcNow();
        var cutoff = now - options.Value.Retention;
        await DeleteAsync(db.Outbox.Where(m => m.PublishedAt != null && m.PublishedAt < cutoff), cancellationToken);
        await DeleteAsync(db.IdempotencyRecords.Where(r => r.ExpiresAt < now), cancellationToken);
    }

    private static async Task DeleteAsync<T>(IQueryable<T> rows, CancellationToken cancellationToken)
    {
        while (await rows.Take(BatchSize).ExecuteDeleteAsync(cancellationToken) == BatchSize)
        {
            // A full batch: there may be more.
        }
    }

    private static async Task<bool> WaitAsync(PeriodicTimer timer, CancellationToken cancellationToken)
    {
        try
        {
            return await timer.WaitForNextTickAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Housekeeping failed")]
    private partial void LogFailed(Exception exception);
}
