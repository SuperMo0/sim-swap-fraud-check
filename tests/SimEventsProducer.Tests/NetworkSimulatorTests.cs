using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using SimEventsProducer.Data;
using SimEventsProducer.Network;
using SimSwap.Contracts.Events.V1;
using SimSwap.Testing;

namespace SimEventsProducer.Tests;

public sealed class NetworkSimulatorTests(PostgresFixture postgres, KafkaFixture kafka)
{
    private static readonly DateTimeOffset Now = new(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Seeding_activates_every_number_once_and_gives_demo_numbers_a_fixed_history()
    {
        await using var factory = new ProducerFactory(await postgres.CreateDatabaseAsync(), kafka, new FakeTimeProvider(Now));
        var simulator = factory.Services.GetRequiredService<NetworkSimulator>();
        var settings = new SimulatorOptions { Subscribers = 5, DemoNumbers = ["+99999990001", "+99999990002", "+99999990003"] };

        await simulator.SeedAsync(settings, TestContext.Current.CancellationToken);
        await simulator.SeedAsync(settings, TestContext.Current.CancellationToken); // a restart seeds nothing

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<NetworkDbContext>();
        Assert.Equal(5, await db.Subscribers.CountAsync(TestContext.Current.CancellationToken));
        var events = (await db.Outbox.AsNoTracking().OrderBy(m => m.Id).ToListAsync(TestContext.Current.CancellationToken))
            .Select(m => SimChanged.Parser.ParseFrom(m.Payload)).ToList();
        Assert.Equal(5, events.Count(e => e.Reason == ChangeReason.Activation));
        Assert.All(events.Where(e => e.Reason == ChangeReason.Activation), e => Assert.True(e.OccurredAt.ToDateTimeOffset() <= Now.AddDays(-30)));

        var swaps = events.Where(e => e.Reason == ChangeReason.SimSwap).ToDictionary(e => e.Msisdn, e => e.OccurredAt.ToDateTimeOffset());
        Assert.Equal(new Dictionary<string, DateTimeOffset>
        {
            ["+99999990002"] = Now.AddHours(-2),
            ["+99999990003"] = Now.AddHours(-240),
        }, swaps);
    }
}
