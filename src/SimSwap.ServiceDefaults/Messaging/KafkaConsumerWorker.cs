using System.Diagnostics;
using System.Text;
using Confluent.Kafka;
using Confluent.Kafka.SyncOverAsync;
using Confluent.SchemaRegistry;
using Confluent.SchemaRegistry.Serdes;
using Google.Protobuf;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Polly;
using Polly.Retry;

namespace SimSwap.ServiceDefaults.Messaging;

/// <summary>
/// Consumes one topic with at-least-once delivery: an offset is committed only
/// after its message was handled or dead-lettered. Failed handling is retried
/// with exponential backoff; a message that still fails, or cannot be
/// deserialized, goes to the dead-letter topic with headers that say why.
/// Messages on one partition are handled one at a time, in order.
/// </summary>
public sealed partial class KafkaConsumerWorker<TMessage> : BackgroundService
    where TMessage : class, IMessage<TMessage>, new()
{
    private readonly KafkaOptions _kafka;
    private readonly KafkaConsumerOptions _options;
    private readonly IServiceScopeFactory _scopes;
    private readonly ISchemaRegistryClient _schemaRegistry;
    private readonly ILogger _logger;
    private readonly ResiliencePipeline _retry;

    public KafkaConsumerWorker(
        IOptions<KafkaOptions> kafka,
        IOptionsMonitor<KafkaConsumerOptions> options,
        IServiceScopeFactory scopes,
        ISchemaRegistryClient schemaRegistry,
        ILogger<KafkaConsumerWorker<TMessage>> logger)
    {
        _kafka = kafka.Value;
        _options = options.Get(typeof(TMessage).Name);
        _scopes = scopes;
        _schemaRegistry = schemaRegistry;
        _logger = logger;
        _retry = new ResiliencePipelineBuilder()
            .AddRetry(new RetryStrategyOptions
            {
                ShouldHandle = new PredicateBuilder()
                    .Handle<Exception>(e => e is not InvalidMessageException and not OperationCanceledException),
                MaxRetryAttempts = _options.MaxAttempts - 1,
                BackoffType = DelayBackoffType.Exponential,
                UseJitter = true,
                Delay = _options.InitialBackoff,
                MaxDelay = _options.MaxBackoff,
                OnRetry = args =>
                {
                    LogRetry(args.AttemptNumber + 1, args.RetryDelay, args.Outcome.Exception?.GetType().Name);
                    return ValueTask.CompletedTask;
                },
            })
            .Build();
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        // Consume() blocks, so the loop gets its own thread and startup is not held up.
        Task.Factory.StartNew(() => RunAsync(stoppingToken), stoppingToken, TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap();

    private async Task RunAsync(CancellationToken stoppingToken)
    {
        var deserializer = new ProtobufDeserializer<TMessage>(_schemaRegistry).AsSyncOverAsync();
        using var deadLetters = new ProducerBuilder<byte[]?, byte[]?>(
            _kafka.IdempotentProducerConfig($"{_options.GroupId}-dlt")).Build();
        using var consumer = new ConsumerBuilder<byte[]?, byte[]?>(_kafka.ConsumerConfig(_options.GroupId))
            .SetPartitionsAssignedHandler((_, partitions) => LogAssigned(partitions))
            .SetPartitionsRevokedHandler((_, partitions) => LogRevoked(partitions))
            .SetErrorHandler((_, error) => LogKafkaError(error.Code, error.Reason, error.IsFatal))
            .Build();

        consumer.Subscribe(_options.Topic);
        LogStarted(_options.Topic, _options.GroupId);
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                ConsumeResult<byte[]?, byte[]?> result;
                try
                {
                    result = consumer.Consume(stoppingToken);
                }
                catch (ConsumeException e) when (!e.Error.IsFatal)
                {
                    LogKafkaError(e.Error.Code, e.Error.Reason, false);
                    continue;
                }

                await ProcessAsync(result, deserializer, deadLetters, stoppingToken);
                consumer.Commit(result);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down: the current message was not committed and will be read again.
        }
        finally
        {
            consumer.Close(); // leave the group cleanly so partitions move at once
            deadLetters.Flush(TimeSpan.FromSeconds(5));
            LogStopped(_options.Topic);
        }
    }

    private async Task ProcessAsync(
        ConsumeResult<byte[]?, byte[]?> result,
        IDeserializer<TMessage> deserializer,
        IProducer<byte[]?, byte[]?> deadLetters,
        CancellationToken stoppingToken)
    {
        var parent = TraceContextPropagation.Extract(result.Message.Headers);
        using var activity = MessagingDiagnostics.ActivitySource.StartActivity(
            $"process {result.Topic}", ActivityKind.Consumer, parent.ActivityContext);
        activity?.SetTag("messaging.system", "kafka");
        activity?.SetTag("messaging.operation.type", "process");
        activity?.SetTag("messaging.destination.name", result.Topic);
        activity?.SetTag("messaging.consumer.group.name", _options.GroupId);
        activity?.SetTag("messaging.destination.partition.id", result.Partition.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
        activity?.SetTag("messaging.kafka.offset", result.Offset.Value);

        var started = Stopwatch.GetTimestamp();
        var context = new MessageContext(
            result.Topic,
            result.Partition.Value,
            result.Offset.Value,
            result.Message.Key is null ? null : Encoding.UTF8.GetString(result.Message.Key),
            result.Message.Timestamp.UtcDateTime);

        string outcome;
        try
        {
            if (result.Message.Value is null)
            {
                throw new InvalidMessageException("Record has no value.");
            }

            TMessage message;
            try
            {
                message = deserializer.Deserialize(
                    result.Message.Value,
                    isNull: false,
                    new SerializationContext(MessageComponentType.Value, result.Topic, result.Message.Headers));
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                throw new InvalidMessageException($"Record could not be deserialized: {e.GetType().Name}");
            }

            await _retry.ExecuteAsync(async token =>
            {
                await using var scope = _scopes.CreateAsyncScope();
                var handler = scope.ServiceProvider.GetRequiredService<IMessageHandler<TMessage>>();
                await handler.HandleAsync(message, context, token);
            }, stoppingToken);
            outcome = "handled";
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            outcome = "dead_lettered";
            activity?.SetStatus(ActivityStatusCode.Error, e.GetType().Name);
            await DeadLetterAsync(result, e, deadLetters, stoppingToken);
        }

        MessagingDiagnostics.Consumed.Add(1,
            new("messaging.destination.name", result.Topic),
            new("messaging.consumer.group.name", _options.GroupId),
            new("outcome", outcome));
        MessagingDiagnostics.HandlerDuration.Record(
            Stopwatch.GetElapsedTime(started).TotalSeconds,
            new KeyValuePair<string, object?>("messaging.destination.name", result.Topic));
    }

    private async Task DeadLetterAsync(
        ConsumeResult<byte[]?, byte[]?> result,
        Exception error,
        IProducer<byte[]?, byte[]?> deadLetters,
        CancellationToken stoppingToken)
    {
        var headers = new Headers();
        foreach (var header in result.Message.Headers ?? [])
        {
            headers.Add(header.Key, header.GetValueBytes());
        }

        static byte[] Utf8(string value) => Encoding.UTF8.GetBytes(value);
        headers.Add("dlt.original.topic", Utf8(result.Topic));
        headers.Add("dlt.original.partition", Utf8(result.Partition.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        headers.Add("dlt.original.offset", Utf8(result.Offset.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        headers.Add("dlt.consumer.group", Utf8(_options.GroupId));
        headers.Add("dlt.exception.type", Utf8(error.GetType().FullName ?? error.GetType().Name));
        // A database error can name the values it is about. That tells a reader of this topic nothing
        // new, because the record itself carries the phone number. Never log this message.
        headers.Add("dlt.exception.message", Utf8(error.Message.Length > 500 ? error.Message[..500] : error.Message));
        headers.Add("dlt.failed.at", Utf8(DateTimeOffset.UtcNow.ToString("O", System.Globalization.CultureInfo.InvariantCulture)));

        // If the dead-letter write fails the exception escapes, the offset is not
        // committed, and the host stops: losing a message silently is worse.
        await deadLetters.ProduceAsync(
            _options.DeadLetterTopic,
            new Message<byte[]?, byte[]?> { Key = result.Message.Key, Value = result.Message.Value, Headers = headers },
            stoppingToken);

        MessagingDiagnostics.DeadLettered.Add(1,
            new("messaging.destination.name", result.Topic),
            new("messaging.consumer.group.name", _options.GroupId));
        LogDeadLettered(result.Topic, result.Partition.Value, result.Offset.Value, error.GetType().Name, _options.DeadLetterTopic);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Consuming {Topic} as group {GroupId}")]
    private partial void LogStarted(string topic, string groupId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Stopped consuming {Topic}")]
    private partial void LogStopped(string topic);

    [LoggerMessage(Level = LogLevel.Information, Message = "Partitions assigned: {Partitions}")]
    private partial void LogAssigned(IEnumerable<TopicPartition> partitions);

    [LoggerMessage(Level = LogLevel.Information, Message = "Partitions revoked: {Partitions}")]
    private partial void LogRevoked(IEnumerable<TopicPartitionOffset> partitions);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Kafka error {Code}: {Reason} (fatal: {IsFatal})")]
    private partial void LogKafkaError(ErrorCode code, string reason, bool isFatal);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Handling failed, attempt {Attempt} in {Delay} ({ErrorType})")]
    private partial void LogRetry(int attempt, TimeSpan delay, string? errorType);

    [LoggerMessage(Level = LogLevel.Error, Message = "Dead-lettered {Topic}[{Partition}]@{Offset} after {ErrorType}, to {DeadLetterTopic}")]
    private partial void LogDeadLettered(string topic, int partition, long offset, string errorType, string deadLetterTopic);
}
