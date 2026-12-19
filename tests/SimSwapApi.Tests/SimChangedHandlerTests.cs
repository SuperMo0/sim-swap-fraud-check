using Google.Protobuf.WellKnownTypes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Time.Testing;
using SimSwap.Contracts.Events.V1;
using SimSwap.ServiceDefaults.Messaging;
using SimSwap.Testing;
using SimSwapApi.Data;

namespace SimSwapApi.Tests;

/// <summary>The event handler on a real database: idempotency, ordering and validation.</summary>
public sealed class SimChangedHandlerTests(PostgresFixture postgres) : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);
    private const string Number = "+99999990001";
    private SimSwapApiFactory _factory = null!;

    public async ValueTask InitializeAsync()
    {
        _factory = new SimSwapApiFactory(await postgres.CreateDatabaseAsync(), new FakeTimeProvider(Now));
        _ = _factory.Server; // starts the host and runs migrations
    }

    public async ValueTask DisposeAsync() => await _factory.DisposeAsync();

    private async Task<(SimCard? Card, int ProcessedEvents)> StateAsync()
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SimSwapDbContext>();
        return (await db.SimCards.AsNoTracking().SingleOrDefaultAsync(c => c.Msisdn == Number, TestContext.Current.CancellationToken),
            await db.ProcessedEvents.CountAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Logs_the_phone_number_masked()
    {
        await _factory.ApplyAsync(Number, Now.AddHours(-5));

        var applied = Assert.Single(_factory.Services.GetFakeLogCollector().GetSnapshot(), r => r.Message.StartsWith("Applied SIM change", StringComparison.Ordinal));
        Assert.Equal("+999******01", applied.GetStructuredStateValue("Msisdn"));
        Assert.DoesNotContain(Number, applied.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_redelivered_event_changes_nothing()
    {
        var eventId = Guid.NewGuid().ToString();
        await _factory.ApplyAsync(Number, Now.AddHours(-5), eventId, newSimId: "8999990000000000001");

        // Same event id, but with a newer date: only the first delivery may count.
        await _factory.ApplyAsync(Number, Now.AddHours(-1), eventId, newSimId: "8999990000000000002");

        var (card, processed) = await StateAsync();
        Assert.Equal((Now.AddHours(-5), "8999990000000000001"), (card!.LatestSimChange, card.CurrentSimId));
        Assert.Equal(1, processed);
    }

    [Fact]
    public async Task An_event_older_than_the_stored_change_does_not_overwrite_it()
    {
        await _factory.ApplyAsync(Number, Now.AddHours(-1), newSimId: "8999990000000000002");
        await _factory.ApplyAsync(Number, Now.AddHours(-5), newSimId: "8999990000000000001");

        var (card, processed) = await StateAsync();
        Assert.Equal((Now.AddHours(-1), "8999990000000000002"), (card!.LatestSimChange, card.CurrentSimId));
        Assert.Equal(2, processed);
    }

    public static TheoryData<string, SimChanged> InvalidEvents => new()
    {
        { "event id is not a UUID", Event(e => e.EventId = "42") },
        { "number is not E.164", Event(e => e.Msisdn = "0999990001") },
        { "new SIM is missing", Event(e => e.NewSimId = "") },
        { "no timestamp", Event(e => e.OccurredAt = null) },
        { "timestamp in the future", Event(e => e.OccurredAt = Timestamp.FromDateTimeOffset(Now.AddHours(1))) },
    };

    [Theory]
    [MemberData(nameof(InvalidEvents))]
    public async Task An_invalid_event_is_refused_as_a_poison_message(string _, SimChanged message)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var handler = scope.ServiceProvider.GetRequiredService<IMessageHandler<SimChanged>>();

        await Assert.ThrowsAsync<InvalidMessageException>(() =>
            handler.HandleAsync(message, new MessageContext("t", 0, 0, null, Now), TestContext.Current.CancellationToken));
        Assert.Equal((null, 0), await StateAsync());
    }

    private static SimChanged Event(Action<SimChanged> change)
    {
        var message = new SimChanged
        {
            EventId = Guid.NewGuid().ToString(),
            Msisdn = Number,
            OldSimId = "8999990000000000000",
            NewSimId = "8999990000000000001",
            OccurredAt = Timestamp.FromDateTimeOffset(Now.AddHours(-1)),
            Reason = ChangeReason.SimSwap,
        };
        change(message);
        return message;
    }
}
