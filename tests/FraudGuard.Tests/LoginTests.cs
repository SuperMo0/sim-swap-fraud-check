using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using SimSwap.Testing;

namespace FraudGuard.Tests;

/// <summary>Sign-in over HTTP, against a real database and a fake operator over real HTTP.</summary>
public sealed class LoginTests(PostgresFixture postgres) : IAsyncLifetime
{
    private FraudGuardFactory _factory = null!;
    private HttpClient _browser = null!;

    public async ValueTask InitializeAsync()
    {
        _factory = new FraudGuardFactory(await postgres.CreateDatabaseAsync());
        _browser = _factory.CreateBrowser();
    }

    public async ValueTask DisposeAsync()
    {
        _browser.Dispose();
        await _factory.DisposeAsync();
    }

    private Task<HttpResponseMessage> LogInAsync(string phoneNumber = FraudGuardFactory.Customer, string password = FraudGuardFactory.Password) =>
        _browser.PostAsJsonAsync("/api/v1/login", new { phoneNumber, password }, TestContext.Current.CancellationToken);

    private static async Task<string?> ProblemTypeAsync(HttpResponseMessage response)
    {
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!;
        return body["type"]?.GetValue<string>().Split('#')[1];
    }

    [Fact]
    public async Task Signs_in_when_the_SIM_has_not_changed_in_24_hours()
    {
        _factory.OperatorAnswers(200, new { swapped = false });

        using var response = await LogInAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var cookie = response.Headers.GetValues("Set-Cookie").Single();
        Assert.StartsWith("__Host-fraudguard=", cookie, StringComparison.Ordinal);
        Assert.Contains("secure", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);

        var me = await _browser.GetFromJsonAsync<JsonObject>("/api/v1/me", TestContext.Current.CancellationToken);
        Assert.Equal("Rana", me!["displayName"]!.GetValue<string>());
        Assert.Equal("+999******01", me["phoneNumber"]!.GetValue<string>());
    }

    [Fact]
    public async Task Asks_the_operator_about_the_last_24_hours_with_a_client_credentials_token()
    {
        _factory.OperatorAnswers(200, new { swapped = false });

        using var _ = await LogInAsync();

        var check = Assert.Single(_factory.Operator.LogEntries, e => e.RequestMessage?.Path == "/sim-swap/v2/check").RequestMessage!;
        Assert.Equal("Bearer operator-token", check.Headers!["Authorization"].Single());
        Assert.Matches("^[0-9a-f-]{36}$", check.Headers["x-correlator"].Single());
        var body = JsonNode.Parse(check.Body!)!;
        Assert.Equal(FraudGuardFactory.Customer, body["phoneNumber"]!.GetValue<string>());
        Assert.Equal(24, body["maxAge"]!.GetValue<int>());

        var token = Assert.Single(_factory.Operator.LogEntries, e => e.RequestMessage?.Path == "/token").RequestMessage!;
        Assert.Contains("grant_type=client_credentials", token.Body, StringComparison.Ordinal);
        Assert.Contains("scope=sim-swap%3Acheck", token.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Reuses_the_operator_token_across_sign_ins()
    {
        _factory.OperatorAnswers(200, new { swapped = false });

        for (var i = 0; i < 3; i++)
        {
            using var response = await LogInAsync();
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        Assert.Equal(1, _factory.TokenCalls);
        Assert.Equal(3, _factory.CheckCalls);
    }

    [Fact]
    public async Task Gets_the_operator_token_at_start_up_when_warm_up_is_on()
    {
        await using var warm = _factory.WithWebHostBuilder(b => b.UseSetting("SimSwapApi:WarmUpOnStart", "true"));
        using var _ = warm.CreateClient();

        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (_factory.TokenCalls == 0 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }

        Assert.Equal(1, _factory.TokenCalls);
        Assert.Equal(0, _factory.CheckCalls);
    }

    [Fact]
    public async Task Blocks_sign_in_when_the_SIM_changed_in_the_last_24_hours()
    {
        _factory.OperatorAnswers(200, new { swapped = true });

        using var response = await LogInAsync();

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("sim-swap-detected", await ProblemTypeAsync(response));
        Assert.False(response.Headers.Contains("Set-Cookie"));
        using var me = await _browser.GetAsync("/api/v1/me", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, me.StatusCode);
    }

    [Theory]
    [InlineData(404, "IDENTIFIER_NOT_FOUND")]
    [InlineData(422, "SERVICE_NOT_APPLICABLE")]
    public async Task Blocks_sign_in_when_the_operator_cannot_vouch_for_the_number(int status, string code)
    {
        _factory.OperatorAnswers(status, new { status, code, message = "x" });

        using var response = await LogInAsync();

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("sim-swap-unverifiable", await ProblemTypeAsync(response));
        Assert.Equal(1, _factory.CheckCalls); // a definite answer is not retried
    }

    [Theory]
    [InlineData(1, "wrong password")]
    [InlineData(2, "unknown number")]
    public async Task Refuses_wrong_credentials_without_asking_the_operator(int @case, string _)
    {
        _factory.OperatorAnswers(200, new { swapped = false });

        using var response = @case == 1 ? await LogInAsync(password: "wrong") : await LogInAsync(phoneNumber: "+99999990077");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("invalid-credentials", await ProblemTypeAsync(response));
        Assert.Equal(0, _factory.CheckCalls);
    }

    [Fact]
    public async Task Retries_a_failing_operator_then_fails_closed_with_503_and_Retry_After()
    {
        _factory.OperatorAnswers(503, new { status = 503, code = "UNAVAILABLE", message = "x" });

        using var response = await LogInAsync();

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("sim-swap-check-unavailable", await ProblemTypeAsync(response));
        Assert.Equal("30", response.Headers.GetValues("Retry-After").Single());
        Assert.Equal(3, _factory.CheckCalls); // the first try and two retries
    }

    [Fact]
    public async Task Times_out_a_slow_operator_and_fails_closed()
    {
        _factory.OperatorAnswers(200, new { swapped = false }, delay: TimeSpan.FromSeconds(10));

        using var response = await LogInAsync();

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    [Fact]
    public async Task Fails_closed_when_the_operator_answers_with_something_that_is_not_JSON()
    {
        _factory.OperatorAnswers(200);

        using var response = await LogInAsync();

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("sim-swap-check-unavailable", await ProblemTypeAsync(response));
    }

    [Fact]
    public async Task Fails_closed_when_the_operator_refuses_our_credentials()
    {
        _factory.TokenEndpointAnswers(401, new { error = "invalid_client" });
        _factory.OperatorAnswers(200, new { swapped = false });

        using var response = await LogInAsync();

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("sim-swap-check-unavailable", await ProblemTypeAsync(response));
    }

    [Fact]
    public async Task Signing_out_ends_the_session_on_the_server()
    {
        _factory.OperatorAnswers(200, new { swapped = false });
        using var login = await LogInAsync();
        var cookie = login.Headers.GetValues("Set-Cookie").Single().Split(';')[0];

        using var logout = await _browser.PostAsync("/api/v1/logout", null, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);

        // A copy of the cookie, as a thief would hold it, no longer works.
        using var copy = _factory.CreateClient(new() { BaseAddress = new Uri("https://localhost"), HandleCookies = false });
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/me");
        request.Headers.Add("Cookie", cookie);
        using var me = await copy.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, me.StatusCode);
    }

    [Fact]
    public async Task Stops_calling_a_broken_operator_once_the_circuit_opens()
    {
        _factory.OperatorAnswers(500);
        for (var i = 0; i < 2; i++)
        {
            using var failed = await LogInAsync(); // 3 calls each: enough failures to open the circuit
            Assert.Equal(HttpStatusCode.ServiceUnavailable, failed.StatusCode);
        }

        var callsBefore = _factory.CheckCalls;
        using var response = await LogInAsync();

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(callsBefore, _factory.CheckCalls);
    }

    [Theory]
    [InlineData("""{"phoneNumber":"0999990001","password":"x"}""")]
    [InlineData("""{"phoneNumber":"+99999990001"}""")]
    [InlineData("""{"phoneNumber":"+99999990001","password":"x","otp":"1"}""")]
    public async Task Rejects_malformed_requests_with_400(string json)
    {
        using var response = await _browser.PostAsync("/api/v1/login",
            new StringContent(json, System.Text.Encoding.UTF8, "application/json"), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, _factory.CheckCalls);
    }

    [Fact]
    public async Task The_login_page_is_served_with_a_strict_content_security_policy()
    {
        using var response = await _browser.GetAsync("/", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var csp = response.Headers.GetValues("Content-Security-Policy").Single();
        Assert.Contains("default-src 'self'", csp, StringComparison.Ordinal);
        Assert.Contains("frame-ancestors 'none'", csp, StringComparison.Ordinal);
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
    }
}
