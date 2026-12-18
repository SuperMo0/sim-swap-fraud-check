using System.ComponentModel.DataAnnotations;
using Confluent.Kafka;

namespace SimSwap.ServiceDefaults.Messaging;

/// <summary>Kafka settings, bound from the <c>Kafka</c> configuration section.</summary>
public sealed class KafkaOptions
{
    public const string SectionName = "Kafka";

    [Required]
    public string BootstrapServers { get; set; } = string.Empty;

    [Required]
    [Url]
    public string SchemaRegistryUrl { get; set; } = string.Empty;

    /// <summary>
    /// Extra librdkafka settings (for example <c>security.protocol</c>, <c>sasl.mechanism</c>),
    /// applied to every client. Secrets come from the environment, never from files in the repo.
    /// </summary>
    public Dictionary<string, string> Client { get; set; } = [];

    /// <summary>Create missing topics at startup. On for local runs; in production topics are provisioned.</summary>
    public bool CreateTopics { get; set; }

    [Range(1, 1000)]
    public int Partitions { get; set; } = 6;

    [Range(1, 10)]
    public short ReplicationFactor { get; set; } = 1;

    internal T Apply<T>(T config) where T : ClientConfig
    {
        config.BootstrapServers = BootstrapServers;
        foreach (var (key, value) in Client)
        {
            config.Set(key, value);
        }

        return config;
    }

    /// <summary>An idempotent producer: no duplicates or reordering from its own retries.</summary>
    public ProducerConfig IdempotentProducerConfig(string clientId) => Apply(new ProducerConfig
    {
        ClientId = clientId,
        EnableIdempotence = true,
        Acks = Acks.All,
        MaxInFlight = 5,
        CompressionType = CompressionType.Zstd,
        LingerMs = 5,
    });

    public ConsumerConfig ConsumerConfig(string groupId) => Apply(new ConsumerConfig
    {
        GroupId = groupId,
        ClientId = groupId,
        EnableAutoCommit = false,
        AutoOffsetReset = AutoOffsetReset.Earliest,
        IsolationLevel = IsolationLevel.ReadCommitted,
        PartitionAssignmentStrategy = PartitionAssignmentStrategy.CooperativeSticky,
    });
}
