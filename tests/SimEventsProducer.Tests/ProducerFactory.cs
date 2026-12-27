using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;
using SimEventsProducer.Network;
using SimEventsProducer.Outbox;
using SimSwap.ServiceDefaults.Messaging;
using SimSwap.Testing;

namespace SimEventsProducer.Tests;

/// <summary>The real producer host on a real database, with background workers off so tests drive them.</summary>
public sealed class ProducerFactory(string connectionString, KafkaFixture kafka, FakeTimeProvider clock) : WebApplicationFactory<Program>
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
        builder.ConfigureServices(services =>
        {
            services.TrustTestTokens();
            services.AddSingleton<TimeProvider>(clock);
            foreach (var worker in services.Where(d => d.ServiceType == typeof(IHostedService)
                         && (d.ImplementationType == typeof(OutboxRelay) || d.ImplementationType == typeof(NetworkSimulator)
                             || d.ImplementationType == typeof(Housekeeping))).ToList())
            {
                services.Remove(worker);
            }

            // Tests run the relay and the simulator themselves.
            services.AddSingleton<OutboxRelay>();
            services.AddSingleton<NetworkSimulator>();
        });
    }

    public HttpClient CreateClientWithToken(string scope = "sim-events:write", string clientId = "network-console")
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", TestTokens.Create(Audience, clientId, scope));
        return client;
    }
}
