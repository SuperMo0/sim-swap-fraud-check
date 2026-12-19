using System.Diagnostics;
using System.Text;
using Confluent.Kafka;
using Confluent.SchemaRegistry;
using Confluent.SchemaRegistry.Serdes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SimEventsProducer.Data;
using SimSwap.Contracts.Events.V1;
using SimSwap.ServiceDefaults.Messaging;

namespace SimEventsProducer.Outbox;

/// <summary>
/// Publishes outbox rows to Kafka in insertion order, then marks them published.
/// One relay is active at a time across all instances (a Postgres advisory
/// lock), so events for one number can never overtake each other. If the
/// process dies after publishing and before marking, the row is published
/// again; consumers drop the duplicate by event id.
/// </summary>
public sealed partial class OutboxRelay(
    IServiceScopeFactory scopes,
    IOptions<KafkaOptions> kafka,
    IOptions<OutboxOptions> options,
    ISchemaRegistryClient schemaRegistry,
    TimeProvider clock,
    ILogger<OutboxRelay> logger) : BackgroundService
{
    /// <summary>Advisory lock id for "the outbox relay". Any constant shared by all instances.</summary>
    private const long RelayLockId = 7_301_001;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var producer = new ProducerBuilder<string, byte[]>(kafka.Value.IdempotentProducerConfig("sim-events-producer"))
            .SetErrorHandler((_, error) => LogKafkaError(error.Code, error.Reason))
            .Build();
        var serializer = new ProtobufSerializer<SimChanged>(schemaRegistry, new ProtobufSerializerConfig
        {
            AutoRegisterSchemas = options.Value.AutoRegisterSchemas,
            UseLatestVersion = !options.Value.AutoRegisterSchemas,
        });

        var nextCleanup = clock.GetUtcNow();
        while (!stoppingToken.IsCancellationRequested)
        {
            int published;
            try
            {
                published = await PublishBatchAsync(producer, serializer, stoppingToken);
                if (clock.GetUtcNow() >= nextCleanup)
                {
                    await DeleteOldRowsAsync(stoppingToken);
                    nextCleanup = clock.GetUtcNow().AddHours(1);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception e)
            {
                LogRelayFailed(e);
                published = 0;
            }

            if (published < options.Value.BatchSize)
            {
                await Task.Delay(options.Value.PollInterval, clock, stoppingToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }

        producer.Flush(TimeSpan.FromSeconds(10));
    }

    internal async Task<int> PublishBatchAsync(
        IProducer<string, byte[]> producer, IAsyncSerializer<SimChanged> serializer, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<NetworkDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        var leader = await db.Database
            .SqlQuery<bool>($"SELECT pg_try_advisory_xact_lock({RelayLockId}) AS \"Value\"")
            .SingleAsync(cancellationToken);
        if (!leader)
        {
            return 0; // another instance is relaying
        }

        var rows = await db.Outbox
            .Where(m => m.PublishedAt == null)
            .OrderBy(m => m.Id)
            .Take(options.Value.BatchSize)
            .ToListAsync(cancellationToken);

        var published = 0;
        foreach (var row in rows)
        {
            try
            {
                await PublishAsync(row, producer, serializer, cancellationToken);
                row.PublishedAt = clock.GetUtcNow();
                published++;
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                row.Attempts++;
                row.LastError = $"{e.GetType().Name}: {e.Message}"[..Math.Min(1000, e.GetType().Name.Length + 2 + e.Message.Length)];
                LogPublishFailed(row.EventId, row.Attempts, e.GetType().Name);
                break; // later rows may be for the same number; keep the order
            }
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        if (published > 0)
        {
            MessagingDiagnostics.Published.Add(published, new KeyValuePair<string, object?>("messaging.destination.name", rows[0].Topic));
        }

        return published;
    }

    private static async Task PublishAsync(
        OutboxMessage row, IProducer<string, byte[]> producer, IAsyncSerializer<SimChanged> serializer, CancellationToken cancellationToken)
    {
        var parent = TraceContextPropagation.Restore(row.TraceContext);
        using var activity = MessagingDiagnostics.ActivitySource.StartActivity(
            $"send {row.Topic}", ActivityKind.Producer, parent.ActivityContext);
        activity?.SetTag("messaging.system", "kafka");
        activity?.SetTag("messaging.operation.type", "send");
        activity?.SetTag("messaging.destination.name", row.Topic);
        activity?.SetTag("messaging.message.id", row.EventId.ToString());

        var headers = new Headers { { "event-id", Encoding.UTF8.GetBytes(row.EventId.ToString()) } };
        TraceContextPropagation.Inject(activity, headers);

        var value = await serializer.SerializeAsync(
            SimChanged.Parser.ParseFrom(row.Payload),
            new SerializationContext(MessageComponentType.Value, row.Topic, headers));
        var result = await producer.ProduceAsync(
            row.Topic, new Message<string, byte[]> { Key = row.Key, Value = value, Headers = headers }, cancellationToken);
        activity?.SetTag("messaging.destination.partition.id", result.Partition.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    private async Task DeleteOldRowsAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<NetworkDbContext>();
        var cutoff = clock.GetUtcNow() - options.Value.Retention;
        await db.Outbox.Where(m => m.PublishedAt != null && m.PublishedAt < cutoff).ExecuteDeleteAsync(cancellationToken);
        await db.IdempotencyRecords.Where(r => r.ExpiresAt < clock.GetUtcNow()).ExecuteDeleteAsync(cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Publishing {EventId} failed (attempt {Attempts}, {ErrorType}); will retry")]
    private partial void LogPublishFailed(Guid eventId, int attempts, string errorType);

    [LoggerMessage(Level = LogLevel.Error, Message = "Outbox relay pass failed")]
    private partial void LogRelayFailed(Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Kafka error {Code}: {Reason}")]
    private partial void LogKafkaError(ErrorCode code, string reason);
}
