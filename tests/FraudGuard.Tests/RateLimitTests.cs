using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.Time.Testing;
using SimSwap.Testing;

namespace FraudGuard.Tests;

public sealed class RateLimitTests(PostgresFixture postgres)
{
    [Fact]
    public async Task Too_many_sign_in_attempts_get_429_with_Retry_After()
    {
        await using var factory = new LimitedFactory(await postgres.CreateDatabaseAsync());
        using var browser = factory.CreateBrowser();

        for (var i = 0; i < 3; i++)
        {
            using var attempt = await browser.PostAsJsonAsync("/api/v1/login", new { phoneNumber = "+99999990001", password = "wrong" }, TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.Unauthorized, attempt.StatusCode);
        }

        using var throttled = await browser.PostAsJsonAsync("/api/v1/login", new { phoneNumber = "+99999990001", password = "wrong" }, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.TooManyRequests, throttled.StatusCode);
        Assert.InRange(int.Parse(throttled.Headers.GetValues("Retry-After").Single(), System.Globalization.CultureInfo.InvariantCulture), 1, 60);
        Assert.Equal("application/problem+json", throttled.Content.Headers.ContentType?.MediaType);
    }

    private sealed class LimitedFactory(string connectionString) : IAsyncDisposable
    {
        private readonly FraudGuardFactory _inner = new(connectionString, new FakeTimeProvider(DateTimeOffset.UtcNow));

        public HttpClient CreateBrowser() => _inner.WithWebHostBuilder(b => b.UseSetting("LoginRateLimit:PermitLimit", "3")).CreateClient(
            new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });

        public ValueTask DisposeAsync() => _inner.DisposeAsync();
    }
}
