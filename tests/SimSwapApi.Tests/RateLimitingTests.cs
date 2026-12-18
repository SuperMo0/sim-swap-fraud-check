using System.Net;
using System.Text;
using Microsoft.Extensions.Time.Testing;
using SimSwap.Testing;

namespace SimSwapApi.Tests;

public sealed class RateLimitingTests(PostgresFixture postgres) : IAsyncLifetime
{
    private static readonly CamaraSpec Spec = new(Path.Combine(AppContext.BaseDirectory, "spec", "sim-swap.yaml"));
    private SimSwapApiFactory _factory = null!;

    public async ValueTask InitializeAsync()
    {
        _factory = new SimSwapApiFactory(
            await postgres.CreateDatabaseAsync(),
            new FakeTimeProvider(DateTimeOffset.UtcNow),
            new Dictionary<string, string?> { ["RateLimiting:PermitLimit"] = "2", ["RateLimiting:WindowSeconds"] = "60" });
        await _factory.ApplyAsync("+99999990001", DateTimeOffset.UtcNow.AddDays(-1));
    }

    public async ValueTask DisposeAsync() => await _factory.DisposeAsync();

    private static async Task<HttpResponseMessage> CheckAsync(HttpClient client) =>
        await client.PostAsync(
            "/sim-swap/v2/check",
            new StringContent("""{"phoneNumber":"+99999990001"}""", Encoding.UTF8, "application/json"),
            TestContext.Current.CancellationToken);

    [Fact]
    public async Task Each_client_gets_its_quota_then_429_with_Retry_After_and_RateLimit_fields()
    {
        using var bankA = _factory.CreateClientWithToken(clientId: "bank-a");
        using var bankB = _factory.CreateClientWithToken(clientId: "bank-b");

        using var first = await CheckAsync(bankA);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal("\"per-client\";q=2;w=60", first.Headers.GetValues("RateLimit-Policy").Single());
        Assert.Equal("\"per-client\";r=1", first.Headers.GetValues("RateLimit").Single());

        using var second = await CheckAsync(bankA);
        Assert.Equal("\"per-client\";r=0", second.Headers.GetValues("RateLimit").Single());

        using var throttled = await CheckAsync(bankA);
        Assert.Equal(HttpStatusCode.TooManyRequests, throttled.StatusCode);
        Assert.InRange(int.Parse(throttled.Headers.GetValues("Retry-After").Single(), System.Globalization.CultureInfo.InvariantCulture), 1, 60);
        Assert.Equal("\"per-client\";r=0", throttled.Headers.GetValues("RateLimit").Single());
        var body = await throttled.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Empty(Spec.Validate("/check", 429, body));
        Assert.Contains("\"code\":\"TOO_MANY_REQUESTS\"", body, StringComparison.Ordinal);

        using var otherClient = await CheckAsync(bankB);
        Assert.Equal(HttpStatusCode.OK, otherClient.StatusCode);
    }

    [Fact]
    public async Task Health_checks_are_not_throttled()
    {
        using var client = _factory.CreateClient();
        for (var i = 0; i < 5; i++)
        {
            using var response = await client.GetAsync("/health/live", TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.False(response.Headers.Contains("RateLimit"));
        }
    }
}
