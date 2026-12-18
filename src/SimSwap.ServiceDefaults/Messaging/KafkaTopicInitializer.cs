using Confluent.Kafka;
using Confluent.Kafka.Admin;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace SimSwap.ServiceDefaults.Messaging;

/// <summary>Creates missing topics at startup when <see cref="KafkaOptions.CreateTopics"/> is on.</summary>
public sealed partial class KafkaTopicInitializer(
    IOptions<KafkaOptions> options,
    IEnumerable<KafkaTopic> topics,
    ILogger<KafkaTopicInitializer> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var kafka = options.Value;
        if (!kafka.CreateTopics)
        {
            return;
        }

        using var admin = new AdminClientBuilder(kafka.Apply(new AdminClientConfig())).Build();
        var names = topics.Select(t => t.Name).Distinct().ToList();
        var specs = names.ConvertAll(name => new TopicSpecification
        {
            Name = name,
            NumPartitions = kafka.Partitions,
            ReplicationFactor = kafka.ReplicationFactor,
        });

        try
        {
            await admin.CreateTopicsAsync(specs);
            LogCreated(names);
        }
        catch (CreateTopicsException e) when (e.Results.All(r => r.Error.Code is ErrorCode.NoError or ErrorCode.TopicAlreadyExists))
        {
            // Another instance created them first.
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    [LoggerMessage(Level = LogLevel.Information, Message = "Created topics {Topics}")]
    private partial void LogCreated(IEnumerable<string> topics);
}

/// <summary>A topic this service needs. Register one per topic for <see cref="KafkaTopicInitializer"/>.</summary>
public sealed record KafkaTopic(string Name);
