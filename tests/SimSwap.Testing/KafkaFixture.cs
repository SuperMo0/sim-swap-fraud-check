using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using DotNet.Testcontainers.Networks;
using Testcontainers.Kafka;
using Xunit;

namespace SimSwap.Testing;

/// <summary>A real Kafka broker (KRaft) and Confluent Schema Registry on a shared container network.</summary>
public sealed class KafkaFixture : IAsyncLifetime
{
    private const string InternalListener = "kafka:19092";

    private readonly INetwork _network = new NetworkBuilder().Build();
    private readonly KafkaContainer _kafka;
    private readonly IContainer _schemaRegistry;

    public KafkaFixture()
    {
        _kafka = new KafkaBuilder(Images.Kafka)
            .WithNetwork(_network)
            .WithListener(InternalListener)
            .Build();
        _schemaRegistry = new ContainerBuilder(Images.SchemaRegistry)
            .WithNetwork(_network)
            .WithEnvironment("SCHEMA_REGISTRY_HOST_NAME", "schema-registry")
            .WithEnvironment("SCHEMA_REGISTRY_LISTENERS", "http://0.0.0.0:8081")
            .WithEnvironment("SCHEMA_REGISTRY_KAFKASTORE_BOOTSTRAP_SERVERS", $"PLAINTEXT://{InternalListener}")
            .WithPortBinding(8081, true)
            .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(r => r.ForPort(8081).ForPath("/subjects")))
            .Build();
    }

    public string BootstrapServers => _kafka.GetBootstrapAddress();

    public string SchemaRegistryUrl => $"http://{_schemaRegistry.Hostname}:{_schemaRegistry.GetMappedPublicPort(8081)}";

    public async ValueTask InitializeAsync()
    {
        await _network.CreateAsync();
        await _kafka.StartAsync();
        await _schemaRegistry.StartAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await _schemaRegistry.DisposeAsync();
        await _kafka.DisposeAsync();
        await _network.DisposeAsync();
    }
}
