using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using SimEventsProducer.Data;
using SimEventsProducer.Outbox;
using SimSwap.Testing;

namespace SimEventsProducer.Tests;

public sealed class HousekeepingTests(SqlServerFixture sqlServer, KafkaFixture kafka)
{
    private static readonly DateTimeOffset Now = new(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Deletes_published_rows_past_retention_and_expired_keys_only()
    {
        var clock = new FakeTimeProvider(Now);
        await using var factory = new ProducerFactory(sqlServer.NewDatabase(), kafka, clock);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<NetworkDbContext>();
            OutboxMessage Row(DateTimeOffset? publishedAt) => new()
            {
                EventId = Guid.NewGuid(),
                Topic = "t",
                Key = "k",
                Payload = [],
                TraceContext = [],
                CreatedAt = Now.AddDays(-30),
                PublishedAt = publishedAt,
            };
            db.Outbox.AddRange(Row(Now.AddDays(-8)), Row(Now.AddDays(-6)), Row(null));
            IdempotencyRecord Key(string key, DateTimeOffset expiresAt) => new()
            {
                ClientId = "c",
                Key = key,
                RequestHash = "h",
                CreatedAt = Now.AddDays(-2),
                ExpiresAt = expiresAt,
            };
            // More expired keys than one DELETE takes.
            db.IdempotencyRecords.AddRange(Enumerable.Range(0, Housekeeping.BatchSize + 1).Select(i => Key($"expired-{i}", Now.AddMinutes(-1))));
            db.IdempotencyRecords.Add(Key("live", Now.AddHours(1)));
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        var housekeeping = new Housekeeping(
            factory.Services.GetRequiredService<IServiceScopeFactory>(),
            Options.Create(new OutboxOptions { Retention = TimeSpan.FromDays(7) }),
            clock,
            NullLogger<Housekeeping>.Instance);
        await housekeeping.CleanUpAsync(TestContext.Current.CancellationToken);

        await using var check = factory.Services.CreateAsyncScope();
        var after = check.ServiceProvider.GetRequiredService<NetworkDbContext>();
        Assert.Equal(2, await after.Outbox.CountAsync(TestContext.Current.CancellationToken)); // the unpublished row and the 6-day-old one
        Assert.Equal(["live"], await after.IdempotencyRecords.Select(r => r.Key).ToListAsync(TestContext.Current.CancellationToken));
    }
}
