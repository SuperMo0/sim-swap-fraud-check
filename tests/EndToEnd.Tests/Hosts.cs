using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using SimEventsProducer.Network;
using SimSwap.Testing;
using SimSwapApi.Data;

namespace EndToEnd.Tests;

// Both services run in this process, each on its own real database, joined by a real Kafka
// and Schema Registry. Every background worker is on: the producer's outbox relay and both
// apps' topic setup and consumers. Only tokens are test-signed.

/// <summary>The real sim-events-producer host (simulator off; the admin API makes the changes).</summary>
public sealed class ProducerHost(string connectionString, KafkaFixture kafka) : WebApplicationFactory<SimChangeService>
{
    public const string Audience = "sim-events-producer";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:Network", connectionString);
        builder.UseSetting("Database:MigrateOnStartup", "true");
        builder.UseSetting("Auth:Authority", TestTokens.Issuer);
        builder.UseSetting("Auth:Audience", Audience);
        builder.UseSetting("Kafka:BootstrapServers", kafka.BootstrapServers);
        builder.UseSetting("Kafka:SchemaRegistryUrl", kafka.SchemaRegistryUrl);
        builder.UseSetting("Kafka:CreateTopics", "true");
        builder.UseSetting("Kafka:Partitions", "3");
        builder.UseSetting("Outbox:AutoRegisterSchemas", "true");
        builder.UseSetting("Outbox:PollInterval", "00:00:00.100");
        builder.UseSetting("Logging:LogLevel:Default", "Warning");
        builder.ConfigureServices(services => services.TrustTestTokens());
    }

    public HttpClient CreateClientWithToken()
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", TestTokens.Create(Audience, "network-console", "sim-events:write"));
        return client;
    }
}

/// <summary>The real simswap-api host, consuming <c>sim-changes.v1</c>.</summary>
public sealed class SimSwapApiHost(string connectionString, KafkaFixture kafka) : WebApplicationFactory<SimSwapDbContext>
{
    public const string Audience = "simswap-api";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:SimSwap", connectionString);
        builder.UseSetting("Database:MigrateOnStartup", "true");
        builder.UseSetting("Auth:Authority", TestTokens.Issuer);
        builder.UseSetting("Auth:Audience", Audience);
        builder.UseSetting("Kafka:BootstrapServers", kafka.BootstrapServers);
        builder.UseSetting("Kafka:SchemaRegistryUrl", kafka.SchemaRegistryUrl);
        builder.UseSetting("Kafka:CreateTopics", "true");
        builder.UseSetting("Kafka:Partitions", "3");
        builder.UseSetting("Kafka:Consumers:SimChanged:InitialBackoff", "00:00:00.010");
        builder.UseSetting("Kafka:Consumers:SimChanged:MaxBackoff", "00:00:00.050");
        builder.UseSetting("Logging:LogLevel:Default", "Warning");
        builder.ConfigureServices(services => services.TrustTestTokens());
    }

    public HttpClient CreateClientWithToken()
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", TestTokens.Create(Audience, "bank-a", "sim-swap:retrieve-date"));
        return client;
    }
}
