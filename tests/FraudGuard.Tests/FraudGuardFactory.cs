using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;
using SimSwap.ServiceDefaults.Messaging;
using SimSwap.Testing;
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
        TokenEndpointAnswers(200, new { access_token = "operator-token", token_type = "Bearer", expires_in = 3600 });

        // Like the real API, the fake operator answers only calls with its token.
        Operator.Given(Request.Create().WithPath("/sim-swap/v2/check").UsingPost()).AtPriority(10)
            .RespondWith(Response.Create().WithStatusCode(401).WithBodyAsJson(
                new { status = 401, code = "UNAUTHENTICATED", message = "Request not authenticated due to missing, invalid, or expired credentials." }));
    }

    private static readonly Guid TokenMapping = Guid.NewGuid();
    private static readonly Guid CheckMapping = Guid.NewGuid();

    /// <summary>Sets the operator's OAuth 2.0 token endpoint answer.</summary>
    public void TokenEndpointAnswers(int status, object body) =>
        Operator.Given(Request.Create().WithPath("/token").UsingPost()).WithGuid(TokenMapping)
            .RespondWith(Response.Create().WithStatusCode(status).WithBodyAsJson(body));

    /// <summary>A browser: HTTPS (so the Secure cookie is kept) with a cookie jar.</summary>
    public HttpClient CreateBrowser() =>
        CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), HandleCookies = true });

    private static readonly CamaraSpec Spec = new(Path.Combine(AppContext.BaseDirectory, "spec", "sim-swap.yaml"));

    /// <summary>
    /// Sets the operator's answer to <c>POST /check</c>. A status the spec declares must
    /// come with a body the spec allows, so the fake operator cannot drift from CAMARA.
    /// Other statuses (5xx from a gateway) are what an operator may send anyway.
    /// </summary>
    public void OperatorAnswers(int status, object? body = null, TimeSpan? delay = null)
    {
        var response = Response.Create().WithStatusCode(status);
        if (body is not null)
        {
            var json = JsonSerializer.Serialize(body);
            if (Spec.Declares("/check", status))
            {
                Assert.Empty(Spec.Validate("/check", status, json));
            }

            response = response.WithBody(json).WithHeader("Content-Type", "application/json");
        }

        if (delay is not null)
        {
            response = response.WithDelay(delay.Value);
        }

        Operator.Given(Request.Create().WithPath("/sim-swap/v2/check").UsingPost().WithHeader("Authorization", "Bearer operator-token"))
            .WithGuid(CheckMapping).AtPriority(1).RespondWith(response);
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
