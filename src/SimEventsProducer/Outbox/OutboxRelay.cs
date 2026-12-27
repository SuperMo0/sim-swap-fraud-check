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
/// One relay is active at a time across all instances (a SQL Server
/// application lock), so events for one number cannot overtake each other. If
/// the process dies after publishing and before marking, the row is published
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
    /// <summary>Application lock name for "the outbox relay", shared by all instances on this database.</summary>
    internal const string RelayLock = "outbox-relay";

    /// <summary>Bounds how long one publish, and so the relay's transaction and lock, can take.</summary>
    private const int MessageTimeoutMs = 30_000;

    internal IProducer<string, byte[]> CreateProducer()
    {
        var config = kafka.Value.IdempotentProducerConfig("sim-events-producer");
        config.MessageTimeoutMs = MessageTimeoutMs;
        return new ProducerBuilder<string, byte[]>(config)
            .SetErrorHandler((_, error) => LogKafkaError(error.Code, error.Reason))
            .Build();
    }

    internal IAsyncSerializer<SimChanged> CreateSerializer() =>
        new ProtobufSerializer<SimChanged>(schemaRegistry, new ProtobufSerializerConfig
        {
            // Off in production: the registry must already hold this exact schema.
            AutoRegisterSchemas = options.Value.AutoRegisterSchemas,
        });

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var producer = CreateProducer();
        var serializer = CreateSerializer();
        var backoff = options.Value.PollInterval;

        while (!stoppingToken.IsCancellationRequested)
        {
            var pass = PassResult.Idle;
            try
            {
                pass = await PublishBatchAsync(producer, serializer, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception e)
            {
                LogRelayFailed(e);
                pass = PassResult.Broken;
            }

            // Poll when idle, go straight on with a full batch, back off while Kafka fails.
            backoff = pass.Failed
                ? TimeSpan.FromTicks(Math.Min(options.Value.MaxBackoff.Ticks, Math.Max(backoff.Ticks * 2, options.Value.PollInterval.Ticks)))
                : options.Value.PollInterval;
            if (pass.Failed || pass.Published < options.Value.BatchSize)
            {
                await Task.Delay(backoff, clock, stoppingToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }

        producer.Flush(TimeSpan.FromSeconds(10));
    }

    internal async Task<PassResult> PublishBatchAsync(
        IProducer<string, byte[]> producer, IAsyncSerializer<SimChanged> serializer, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<NetworkDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        // 0 or more: this transaction holds the lock until it ends. Less: another one does.
        var lockResult = await db.Database
            .SqlQuery<int>($"""
                DECLARE @result int;
                EXEC @result = sp_getapplock @Resource = {RelayLock}, @LockMode = 'Exclusive', @LockTimeout = 0;
                SELECT @result AS [Value];
                """)
            .ToListAsync(cancellationToken);
        if (lockResult.Single() < 0)
        {
            return PassResult.Idle; // another instance is relaying
        }

        var rows = await db.Outbox
            .Where(m => m.PublishedAt == null && m.ParkedAt == null)
            .OrderBy(m => m.Id)
            .Take(options.Value.BatchSize)
            .ToListAsync(cancellationToken);

        var published = 0;
        var failed = false;
        foreach (var row in rows)
        {
            byte[] value;
            var headers = new Headers { { "event-id", Encoding.UTF8.GetBytes(row.EventId.ToString()) } };
            using var activity = StartSendActivity(row, headers);
            try
            {
                value = await serializer.SerializeAsync(
                    SimChanged.Parser.ParseFrom(row.Payload),
                    new SerializationContext(MessageComponentType.Value, row.Topic, headers));
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // The payload itself is bad: retrying cannot help, and it must not block the rest.
                Fail(row, activity, e, null);
                row.ParkedAt = clock.GetUtcNow();
                LogParked(row.EventId, row.LastError!);
                continue;
            }

            try
            {
                var result = await producer.ProduceAsync(
                    row.Topic, new Message<string, byte[]> { Key = row.Key, Value = value, Headers = headers }, cancellationToken);
                activity?.SetTag("messaging.destination.partition.id", result.Partition.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
                row.PublishedAt = clock.GetUtcNow();
                published++;
            }
            catch (ProduceException<string, byte[]> e)
            {
                // Kafka is unavailable: stop, so later events for the same number keep their order.
                Fail(row, activity, e, e.Error.Code);
                LogPublishFailed(row.EventId, row.Attempts, e.Error.Code);
                failed = true;
                break;
            }
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        if (published > 0)
        {
            MessagingDiagnostics.Published.Add(published, new KeyValuePair<string, object?>("messaging.destination.name", rows[0].Topic));
        }

        return new PassResult(published, failed);
    }

    private static Activity? StartSendActivity(OutboxMessage row, Headers headers)
    {
        // Continue the trace of the request that made the change.
        var parent = TraceContextPropagation.Restore(row.TraceContext).ActivityContext;
        var activity = MessagingDiagnostics.ActivitySource.StartActivity($"send {row.Topic}", ActivityKind.Producer, parent);
        activity?.SetTag("messaging.system", "kafka");
        activity?.SetTag("messaging.operation.type", "send");
        activity?.SetTag("messaging.destination.name", row.Topic);
        activity?.SetTag("messaging.message.id", row.EventId.ToString());
        if (activity is not null)
        {
            TraceContextPropagation.Inject(activity, headers);
        }
        else
        {
            TraceContextPropagation.Inject(parent, headers); // tracing off: pass the stored context on unchanged
        }

        return activity;
    }

    private static void Fail(OutboxMessage row, Activity? activity, Exception error, ErrorCode? code)
    {
        row.Attempts++;
        row.LastError = code is null ? error.GetType().Name : $"{error.GetType().Name} {code}";
        activity?.SetStatus(ActivityStatusCode.Error, row.LastError);
    }

    /// <summary>What one relay pass did.</summary>
    internal readonly record struct PassResult(int Published, bool Failed)
    {
        public static PassResult Idle => new(0, false);

        public static PassResult Broken => new(0, true);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Publishing {EventId} failed (attempt {Attempts}, {ErrorCode}); retrying with backoff")]
    private partial void LogPublishFailed(Guid eventId, int attempts, ErrorCode errorCode);

    [LoggerMessage(Level = LogLevel.Error, Message = "Parked outbox event {EventId}: it cannot be serialized ({Error}). Later events continue.")]
    private partial void LogParked(Guid eventId, string error);

    [LoggerMessage(Level = LogLevel.Error, Message = "Outbox relay pass failed")]
    private partial void LogRelayFailed(Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Kafka error {Code}: {Reason}")]
    private partial void LogKafkaError(ErrorCode code, string reason);
}
