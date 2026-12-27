using Google.Protobuf.WellKnownTypes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;
using SimSwap.Contracts.Events.V1;
using SimSwap.ServiceDefaults.Messaging;
using SimSwap.Testing;
using SimSwapApi.Events;

namespace SimSwapApi.Tests;

/// <summary>
/// The real SimSwapApi host on a real SQL Server database, with a fake clock and
/// test-signed tokens. Kafka workers are off unless a broker is given.
/// </summary>
public sealed class SimSwapApiFactory(
    string connectionString,
    FakeTimeProvider clock,
    IReadOnlyDictionary<string, string?>? settings = null,
    KafkaFixture? kafka = null) : WebApplicationFactory<Program>
{
    public const string Audience = "simswap-api";

    public FakeTimeProvider Clock => clock;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:SimSwap", connectionString);
        builder.UseSetting("Database:MigrateOnStartup", "true");
        builder.UseSetting("Auth:Authority", TestTokens.Issuer);
        builder.UseSetting("Auth:Audience", Audience);
        builder.UseSetting("Kafka:BootstrapServers", kafka?.BootstrapServers ?? "localhost:1");
        builder.UseSetting("Kafka:SchemaRegistryUrl", kafka?.SchemaRegistryUrl ?? "http://localhost:1");
        builder.UseSetting("Kafka:CreateTopics", kafka is null ? "false" : "true");
        builder.UseSetting("Kafka:Partitions", "3");
        builder.UseSetting("Kafka:Consumers:SimChanged:InitialBackoff", "00:00:00.010");
        builder.UseSetting("Kafka:Consumers:SimChanged:MaxBackoff", "00:00:00.050");
        builder.UseSetting("OpenApi:Enabled", "true");
        foreach (var (key, value) in settings ?? new Dictionary<string, string?>())
        {
            builder.UseSetting(key, value);
        }

        builder.ConfigureServices(services =>
        {
            services.TrustTestTokens();
            services.AddFakeLogging(); // behind the same redaction as the real log providers
            services.AddSingleton<TimeProvider>(clock);
            if (kafka is null)
            {
                services.RemoveAll<IHostedService>(d => d.ImplementationType is { } t
                    && (t == typeof(KafkaTopicInitializer) || t.Name.StartsWith("KafkaConsumerWorker", StringComparison.Ordinal)));
            }
        });
    }

    public HttpClient CreateClientWithToken(string scope = "sim-swap:check sim-swap:retrieve-date", string clientId = "bank-a")
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", TestTokens.Create(Audience, clientId, scope));
        return client;
    }

    /// <summary>Applies an event through the real handler, as the consumer would.</summary>
    public async Task ApplyAsync(string msisdn, DateTimeOffset occurredAt, string? eventId = null, string newSimId = "8999990000000000001")
    {
        await using var scope = Services.CreateAsyncScope();
        var handler = scope.ServiceProvider.GetRequiredService<IMessageHandler<SimChanged>>();
        await handler.HandleAsync(
            new SimChanged
            {
                EventId = eventId ?? Guid.NewGuid().ToString(),
                Msisdn = msisdn,
                NewSimId = newSimId,
                OccurredAt = Timestamp.FromDateTimeOffset(occurredAt),
                Reason = ChangeReason.SimSwap,
            },
            new MessageContext("test", 0, 0, msisdn, occurredAt),
            CancellationToken.None);
    }
}

internal static class ServiceCollectionTestExtensions
{
    public static void RemoveAll<T>(this IServiceCollection services, Func<ServiceDescriptor, bool> predicate)
    {
        foreach (var descriptor in services.Where(d => d.ServiceType == typeof(T) && predicate(d)).ToList())
        {
            services.Remove(descriptor);
        }
    }
}
