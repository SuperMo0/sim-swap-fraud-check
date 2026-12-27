using System.Text;
using Confluent.Kafka;
using Confluent.Kafka.SyncOverAsync;
using Confluent.SchemaRegistry;
using Confluent.SchemaRegistry.Serdes;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using SimEventsProducer.Data;
using SimEventsProducer.Network;
using SimEventsProducer.Outbox;
using SimSwap.Contracts;
using SimSwap.Contracts.Events.V1;
using SimSwap.Testing;

namespace SimEventsProducer.Tests;

/// <summary>The outbox relay against real SQL Server, Kafka and Schema Registry.</summary>
public sealed class OutboxRelayTests(SqlServerFixture sqlServer, KafkaFixture kafka) : IAsyncLifetime
{
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 18, 12, 0, 0, TimeSpan.Zero));
    private readonly string _number = $"+9999998{Random.Shared.Next(1000, 9999)}";
    private ProducerFactory _factory = null!;
    private string _connectionString = null!;

    public async ValueTask InitializeAsync()
    {
        _connectionString = sqlServer.NewDatabase();
        _factory = new ProducerFactory(_connectionString, kafka, _clock);
        _ = _factory.Server; // migrations, topic creation, schema compatibility
    }

    public async ValueTask DisposeAsync() => await _factory.DisposeAsync();

    private async Task ChangeAsync(ChangeReason reason)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var result = await scope.ServiceProvider.GetRequiredService<SimChangeService>()
            .ChangeSimAsync(_number, null, reason, null, TestContext.Current.CancellationToken);
        Assert.Equal(SimChangeOutcome.Changed, result.Outcome);
        _clock.Advance(TimeSpan.FromMinutes(1));
    }

    /// <summary>One relay pass with the production producer and serializer settings.</summary>
    private async Task<OutboxRelay.PassResult> RelayOnceAsync()
    {
        var relay = _factory.Services.GetRequiredService<OutboxRelay>();
        using var producer = relay.CreateProducer();
        return await relay.PublishBatchAsync(producer, relay.CreateSerializer(), TestContext.Current.CancellationToken);
    }

    private async Task<OutboxRelay.PassResult> RelayOnceToUnreachableKafkaAsync()
    {
        var relay = _factory.Services.GetRequiredService<OutboxRelay>();
        var config = new SimSwap.ServiceDefaults.Messaging.KafkaOptions { BootstrapServers = "localhost:1" }.IdempotentProducerConfig("test");
        config.MessageTimeoutMs = 2000;
        using var producer = new ProducerBuilder<string, byte[]>(config).Build();
        return await relay.PublishBatchAsync(producer, relay.CreateSerializer(), TestContext.Current.CancellationToken);
    }

    private async Task<List<OutboxMessage>> OutboxAsync()
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<NetworkDbContext>().Outbox.AsNoTracking()
            .OrderBy(m => m.Id).ToListAsync(TestContext.Current.CancellationToken);
    }

    private List<ConsumeResult<string, SimChanged>> ReadEventsFor(int expected)
    {
        using var consumer = new ConsumerBuilder<string, SimChanged>(new ConsumerConfig
        {
            BootstrapServers = kafka.BootstrapServers,
            GroupId = Guid.NewGuid().ToString(),
            AutoOffsetReset = AutoOffsetReset.Earliest,
        })
            .SetValueDeserializer(new ProtobufDeserializer<SimChanged>(
                _factory.Services.GetRequiredService<ISchemaRegistryClient>()).AsSyncOverAsync())
            .Build();
        consumer.Subscribe(Topics.SimChanges);
        var found = new List<ConsumeResult<string, SimChanged>>();
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (found.Count < expected && DateTime.UtcNow < deadline)
        {
            var result = consumer.Consume(TimeSpan.FromSeconds(1));
            if (result?.Message.Key == _number)
            {
                found.Add(result);
            }
        }

        consumer.Close();
        return found;
    }

    [Fact]
    public async Task Publishes_a_numbers_events_in_order_with_its_key_event_id_and_trace_context()
    {
        await ChangeAsync(ChangeReason.Activation);
        await ChangeAsync(ChangeReason.SimSwap);
        await ChangeAsync(ChangeReason.SimSwap);

        Assert.Equal(new OutboxRelay.PassResult(3, false), await RelayOnceAsync());

        var rows = await OutboxAsync();
        Assert.All(rows, r => Assert.NotNull(r.PublishedAt));
        var events = ReadEventsFor(3);
        Assert.Equal(rows.Select(r => r.EventId.ToString()), events.Select(e => e.Message.Value.EventId));
        Assert.Equal([ChangeReason.Activation, ChangeReason.SimSwap, ChangeReason.SimSwap], events.Select(e => e.Message.Value.Reason));
        Assert.Single(events.Select(e => e.Partition.Value).Distinct()); // one number, one partition
        Assert.Equal(events[1].Message.Value.NewSimId, events[2].Message.Value.OldSimId);
        Assert.All(events, e =>
        {
            Assert.Equal(e.Message.Value.EventId, Encoding.UTF8.GetString(e.Message.Headers.GetLastBytes("event-id")));
            var traceparent = Encoding.UTF8.GetString(e.Message.Headers.GetLastBytes("traceparent"));
            Assert.True(System.Diagnostics.ActivityContext.TryParse(traceparent, null, out _), traceparent);
            Assert.Equal(55, traceparent.Length);
        });
    }

    [Fact]
    public async Task Keeps_rows_unpublished_and_records_the_error_when_Kafka_is_unreachable()
    {
        await ChangeAsync(ChangeReason.Activation);

        Assert.Equal(new OutboxRelay.PassResult(0, true), await RelayOnceToUnreachableKafkaAsync());

        var row = Assert.Single(await OutboxAsync());
        Assert.Null(row.PublishedAt);
        Assert.Null(row.ParkedAt); // Kafka being down is temporary: the row waits, nothing is parked
        Assert.Equal(1, row.Attempts);
        Assert.Equal("ProduceException`2 Local_MsgTimedOut", row.LastError);
    }

    [Fact]
    public async Task Only_one_relay_publishes_at_a_time()
    {
        await ChangeAsync(ChangeReason.Activation);
        await using var otherInstance = new SqlConnection(_connectionString);
        await otherInstance.OpenAsync(TestContext.Current.CancellationToken);
        await using (var takeLock = new SqlCommand(
            "EXEC sp_getapplock @Resource = 'outbox-relay', @LockMode = 'Exclusive', @LockOwner = 'Session'", otherInstance))
        {
            await takeLock.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        Assert.Equal(OutboxRelay.PassResult.Idle, await RelayOnceAsync());
        Assert.Null(Assert.Single(await OutboxAsync()).PublishedAt);
    }

    [Fact]
    public async Task A_row_that_cannot_be_serialized_is_parked_and_does_not_block_the_rest()
    {
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<NetworkDbContext>();
            db.Outbox.Add(new OutboxMessage
            {
                EventId = Guid.NewGuid(),
                Topic = Topics.SimChanges,
                Key = _number,
                Payload = [0xFF, 0xFF, 0xFF], // not a SimChanged message
                TraceContext = [],
                CreatedAt = _clock.GetUtcNow(),
            });
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await ChangeAsync(ChangeReason.Activation);

        Assert.Equal(new OutboxRelay.PassResult(1, false), await RelayOnceAsync());
        var rows = await OutboxAsync();
        Assert.NotNull(rows[0].ParkedAt);
        Assert.Equal("InvalidProtocolBufferException", rows[0].LastError);
        Assert.NotNull(rows[1].PublishedAt);
    }

    [Fact]
    public async Task The_registry_refuses_a_schema_change_old_consumers_could_not_read()
    {
        await ChangeAsync(ChangeReason.Activation);
        await RelayOnceAsync(); // registers the current schema
        var registry = _factory.Services.GetRequiredService<ISchemaRegistryClient>();
        var current = await registry.GetLatestSchemaAsync(SchemaRegistryInitializer.Subject);

        // Changing a field's type breaks every reader of the old schema.
        var broken = new Schema(
            current.SchemaString.Replace("string msisdn = 2;", "int64 msisdn = 2;", StringComparison.Ordinal),
            current.References,
            SchemaType.Protobuf);

        Assert.Equal(Compatibility.Backward, await registry.GetCompatibilityAsync(SchemaRegistryInitializer.Subject));
        Assert.False(await registry.IsCompatibleAsync(SchemaRegistryInitializer.Subject, broken));
        await Assert.ThrowsAsync<SchemaRegistryException>(() => registry.RegisterSchemaAsync(SchemaRegistryInitializer.Subject, broken));
    }
}
