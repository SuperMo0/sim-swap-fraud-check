using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;
using SimSwap.ServiceDefaults.Messaging;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;

namespace FraudGuard.Tests;

/// <summary>
/// The real FraudGuard host on a real database. The operator's SIM Swap API
/// and token endpoint are a WireMock server, so calls go over real HTTP
/// through the real token handler and resilience pipeline.
/// </summary>
/// <remarks>
/// Pass a <see cref="FakeTimeProvider"/> only for tests that move time. It replaces the
/// app's clock everywhere, Polly's included, so timeouts, retry delays and the circuit
/// breaker stop working under it.
/// </remarks>
public sealed class FraudGuardFactory(string connectionString, FakeTimeProvider? clock = null) : WebApplicationFactory<Program>
{
    public const string Password = "correct horse battery";
    public const string Customer = "+99999990001";

    public WireMockServer Operator { get; } = WireMockServer.Start();

    public FakeTimeProvider Clock => clock ?? throw new InvalidOperationException("This factory runs on the system clock.");

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:FraudGuard", connectionString);
        builder.UseSetting("Database:MigrateOnStartup", "true");
        builder.UseSetting("Logging:LogLevel:Default", "Warning");
        builder.UseSetting("Kafka:BootstrapServers", "localhost:1");
        builder.UseSetting("Kafka:SchemaRegistryUrl", "http://localhost:1");
        builder.UseSetting("SimSwapApi:BaseUrl", $"{Operator.Url}/sim-swap/v2");
        builder.UseSetting("SimSwapApi:TokenEndpoint", $"{Operator.Url}/token");
        builder.UseSetting("SimSwapApi:ClientId", "fraud-guard");
        builder.UseSetting("SimSwapApi:ClientSecret", "test-secret");
        builder.UseSetting("SimSwapApi:Resilience:TotalTimeout", "00:00:03");
        builder.UseSetting("SimSwapApi:Resilience:AttemptTimeout", "00:00:00.500");
        builder.UseSetting("SimSwapApi:Resilience:RetryDelay", "00:00:00.010");
        builder.UseSetting("SimSwapApi:Resilience:MinimumThroughput", "4");
        builder.UseSetting("SimSwapApi:Resilience:BreakDuration", "00:00:30");
        builder.UseSetting("LoginRateLimit:PermitLimit", "1000");
        builder.UseSetting("DemoAccounts:0:PhoneNumber", Customer);
        builder.UseSetting("DemoAccounts:0:DisplayName", "Rana");
        builder.UseSetting("DemoAccounts:0:Password", Password);
        builder.ConfigureServices(services =>
        {
            if (clock is not null)
            {
                services.AddSingleton<TimeProvider>(clock);
            }

            foreach (var worker in services.Where(d => d.ServiceType == typeof(IHostedService) && d.ImplementationType is { } t
                         && (t == typeof(KafkaTopicInitializer) || t.Name.StartsWith("KafkaConsumerWorker", StringComparison.Ordinal))).ToList())
            {
                services.Remove(worker);
            }
        });
        Operator.Given(Request.Create().WithPath("/token").UsingPost())
            .RespondWith(Response.Create().WithStatusCode(200).WithBodyAsJson(new
            {
                access_token = "operator-token",
                token_type = "Bearer",
                expires_in = 3600,
            }));
    }

    /// <summary>A browser: HTTPS (so the Secure cookie is kept) with a cookie jar.</summary>
    public HttpClient CreateBrowser() =>
        CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), HandleCookies = true });

    public void OperatorAnswers(int status, object? body = null, TimeSpan? delay = null)
    {
        var response = Response.Create().WithStatusCode(status);
        if (body is not null)
        {
            response = response.WithBodyAsJson(body);
        }

        if (delay is not null)
        {
            response = response.WithDelay(delay.Value);
        }

        Operator.Given(Request.Create().WithPath("/sim-swap/v2/check").UsingPost()).RespondWith(response);
    }

    public int CheckCalls => Operator.LogEntries.Count(e => e.RequestMessage?.Path == "/sim-swap/v2/check");

    public int TokenCalls => Operator.LogEntries.Count(e => e.RequestMessage?.Path == "/token");

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Operator.Stop();
            Operator.Dispose();
        }

        base.Dispose(disposing);
    }
}
