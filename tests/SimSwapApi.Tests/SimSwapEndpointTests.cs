using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using Microsoft.Extensions.Time.Testing;
using SimSwap.Testing;

namespace SimSwapApi.Tests;

/// <summary>
/// The CAMARA operations end to end over HTTP, on a real database. Every body
/// is validated against the official spec. Scenarios follow the spec's Gherkin
/// files in spec/*.feature.
/// </summary>
public sealed class SimSwapEndpointTests(PostgresFixture postgres) : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);
    private static readonly CamaraSpec Spec = new(Path.Combine(AppContext.BaseDirectory, "spec", "sim-swap.yaml"));

    private const string Swapped2HoursAgo = "+99999990001";
    private const string Swapped200HoursAgo = "+99999990002";
    private const string Swapped250HoursAgo = "+99999990003";
    private const string Activated2YearsAgo = "+99999990004";
    private const string Unknown = "+99999990099";

    private SimSwapApiFactory _factory = null!;
    private HttpClient _client = null!;

    public async ValueTask InitializeAsync()
    {
        _factory = new SimSwapApiFactory(
            await postgres.CreateDatabaseAsync(),
            new FakeTimeProvider(Now),
            new Dictionary<string, string?> { ["SimSwap:MonitoredPeriodHours"] = "720" });
        _client = _factory.CreateClientWithToken();
        await _factory.ApplyAsync(Swapped2HoursAgo, Now.AddHours(-2));
        await _factory.ApplyAsync(Swapped200HoursAgo, Now.AddHours(-200));
        await _factory.ApplyAsync(Swapped250HoursAgo, Now.AddHours(-250));
        await _factory.ApplyAsync(Activated2YearsAgo, Now.AddYears(-2));
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
    }

    private async Task<(HttpStatusCode Status, string Body, HttpResponseMessage Response)> PostAsync(
        string operation, string json, HttpClient? client = null, string? correlator = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/sim-swap/v2{operation}")
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };
        if (correlator is not null)
        {
            request.Headers.Add("x-correlator", correlator);
        }

        var response = await (client ?? _client).SendAsync(request, TestContext.Current.CancellationToken);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Empty(Spec.Validate(operation, (int)response.StatusCode, body));
        return (response.StatusCode, body, response);
    }

    private static void AssertError(HttpStatusCode expectedStatus, string expectedCode, (HttpStatusCode Status, string Body, HttpResponseMessage Response) actual)
    {
        Assert.Equal(expectedStatus, actual.Status);
        Assert.Contains($"\"code\":\"{expectedCode}\"", actual.Body, StringComparison.Ordinal);
        Assert.Equal("application/json", actual.Response.Content.Headers.ContentType?.MediaType);
    }

    [Theory]
    [InlineData(Swapped2HoursAgo, 24, true)]
    [InlineData(Swapped2HoursAgo, 1, false)]
    [InlineData(Swapped200HoursAgo, 24, false)]
    [InlineData(Swapped200HoursAgo, 200, true)]
    [InlineData(Swapped200HoursAgo, 199, false)]
    [InlineData(Activated2YearsAgo, 720, false)]
    public async Task Check_answers_whether_the_SIM_changed_within_maxAge(string phoneNumber, int maxAge, bool swapped)
    {
        var (status, body, _) = await PostAsync("/check", $$"""{"phoneNumber":"{{phoneNumber}}","maxAge":{{maxAge}}}""");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal($$"""{"swapped":{{(swapped ? "true" : "false")}}}""", body);
    }

    [Theory]
    [InlineData(Swapped200HoursAgo, true)]
    [InlineData(Swapped250HoursAgo, false)]
    public async Task Check_uses_the_default_maxAge_of_240_hours(string phoneNumber, bool swapped)
    {
        var (_, body, _) = await PostAsync("/check", $$"""{"phoneNumber":"{{phoneNumber}}"}""");

        Assert.Equal($$"""{"swapped":{{(swapped ? "true" : "false")}}}""", body);
    }

    [Fact]
    public async Task RetrieveDate_returns_the_latest_change_inside_the_monitored_period()
    {
        var (status, body, _) = await PostAsync("/retrieve-date", $$"""{"phoneNumber":"{{Swapped2HoursAgo}}"}""");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("""{"latestSimChange":"2026-12-18T10:00:00+00:00"}""", body);
    }

    [Fact]
    public async Task RetrieveDate_returns_null_and_the_monitored_period_for_an_older_change()
    {
        var (_, body, _) = await PostAsync("/retrieve-date", $$"""{"phoneNumber":"{{Activated2YearsAgo}}"}""");

        Assert.Equal("""{"latestSimChange":null,"monitoredPeriod":30}""", body);
    }

    [Theory]
    [InlineData("/check")]
    [InlineData("/retrieve-date")]
    public async Task An_unknown_number_is_IDENTIFIER_NOT_FOUND(string operation) =>
        AssertError(HttpStatusCode.NotFound, "IDENTIFIER_NOT_FOUND", await PostAsync(operation, $$"""{"phoneNumber":"{{Unknown}}"}"""));

    [Theory]
    [InlineData("/check")]
    [InlineData("/retrieve-date")]
    public async Task A_two_legged_call_without_a_number_is_MISSING_IDENTIFIER(string operation) =>
        AssertError(HttpStatusCode.UnprocessableEntity, "MISSING_IDENTIFIER", await PostAsync(operation, "{}"));

    [Fact]
    public async Task A_three_legged_call_with_a_number_in_the_body_is_UNNECESSARY_IDENTIFIER()
    {
        using var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", TestTokens.Create(
            SimSwapApiFactory.Audience, "bank-a", "sim-swap", extraClaims: [new Claim("phone_number", Swapped2HoursAgo)]));

        AssertError(HttpStatusCode.UnprocessableEntity, "UNNECESSARY_IDENTIFIER",
            await PostAsync("/check", $$"""{"phoneNumber":"{{Swapped2HoursAgo}}"}""", client));
        var (status, body, _) = await PostAsync("/check", """{"maxAge":24}""", client);
        Assert.Equal((HttpStatusCode.OK, """{"swapped":true}"""), (status, body));
    }

    [Theory]
    [InlineData("""{"phoneNumber":"+99999990001","maxAge":0}""")]
    [InlineData("""{"phoneNumber":"+99999990001","maxAge":"24"}""")]
    [InlineData("""{"phoneNumber":"99999990001"}""")]
    [InlineData("""{"phoneNumber":"+99999990001","extra":true}""")]
    [InlineData("""{""")]
    public async Task Check_rejects_invalid_bodies_with_INVALID_ARGUMENT(string json) =>
        AssertError(HttpStatusCode.BadRequest, "INVALID_ARGUMENT", await PostAsync("/check", json));

    [Theory]
    [InlineData(100000)]
    [InlineData(721)]
    public async Task Check_rejects_maxAge_out_of_range_with_OUT_OF_RANGE(int maxAge) =>
        AssertError(HttpStatusCode.BadRequest, "OUT_OF_RANGE",
            await PostAsync("/check", $$"""{"phoneNumber":"{{Swapped2HoursAgo}}","maxAge":{{maxAge}}}"""));

    [Fact]
    public async Task A_body_over_the_size_limit_is_INVALID_ARGUMENT() =>
        AssertError(HttpStatusCode.BadRequest, "INVALID_ARGUMENT",
            await PostAsync("/check", $$"""{"phoneNumber":"{{new string('1', 5000)}}"}"""));

    [Fact]
    public async Task The_x_correlator_header_is_echoed()
    {
        var (_, _, response) = await PostAsync("/check", $$"""{"phoneNumber":"{{Swapped2HoursAgo}}"}""", correlator: "b4333c46-49c0-4f62-80d7-f0ef930f1c46");

        Assert.Equal("b4333c46-49c0-4f62-80d7-f0ef930f1c46", response.Headers.GetValues("x-correlator").Single());
    }

    [Fact]
    public async Task An_invalid_x_correlator_is_INVALID_ARGUMENT() =>
        AssertError(HttpStatusCode.BadRequest, "INVALID_ARGUMENT",
            await PostAsync("/check", $$"""{"phoneNumber":"{{Swapped2HoursAgo}}"}""", correlator: "not valid!"));

    public static TheoryData<string, string?> RefusedTokens => new()
    {
        { "no token", null },
        { "expired", TestTokens.Create(SimSwapApiFactory.Audience, "bank-a", "sim-swap", lifetime: TimeSpan.FromMinutes(-10)) },
        { "wrong audience", TestTokens.Create("another-api", "bank-a", "sim-swap") },
        { "forged signature", TestTokens.Create(SimSwapApiFactory.Audience, "bank-a", "sim-swap", signingKey: TestTokens.UntrustedKey()) },
    };

    [Theory]
    [MemberData(nameof(RefusedTokens))]
    public async Task A_missing_or_invalid_token_is_UNAUTHENTICATED(string _, string? token)
    {
        using var client = _factory.CreateClient();
        if (token is not null)
        {
            client.DefaultRequestHeaders.Authorization = new("Bearer", token);
        }

        var result = await PostAsync("/check", $$"""{"phoneNumber":"{{Swapped2HoursAgo}}"}""", client);

        AssertError(HttpStatusCode.Unauthorized, "UNAUTHENTICATED", result);
        Assert.StartsWith("Bearer", result.Response.Headers.WwwAuthenticate.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/check", "sim-swap:retrieve-date")]
    [InlineData("/retrieve-date", "sim-swap:check")]
    [InlineData("/check", "openid profile")]
    public async Task A_token_without_the_operation_scope_is_PERMISSION_DENIED(string operation, string scope)
    {
        using var client = _factory.CreateClientWithToken(scope);

        AssertError(HttpStatusCode.Forbidden, "PERMISSION_DENIED",
            await PostAsync(operation, $$"""{"phoneNumber":"{{Swapped2HoursAgo}}"}""", client));
    }

    [Fact]
    public async Task The_API_wide_scope_allows_both_operations()
    {
        using var client = _factory.CreateClientWithToken("sim-swap");

        Assert.Equal(HttpStatusCode.OK, (await PostAsync("/check", $$"""{"phoneNumber":"{{Swapped2HoursAgo}}"}""", client)).Status);
        Assert.Equal(HttpStatusCode.OK, (await PostAsync("/retrieve-date", $$"""{"phoneNumber":"{{Swapped2HoursAgo}}"}""", client)).Status);
    }

    [Fact]
    public async Task Responses_report_the_supported_API_version()
    {
        var (_, _, response) = await PostAsync("/check", $$"""{"phoneNumber":"{{Swapped2HoursAgo}}"}""");

        Assert.Equal("2", response.Headers.GetValues("api-supported-versions").Single());
    }

    [Fact]
    public async Task An_unsupported_major_version_does_not_exist()
    {
        using var response = await _client.PostAsJsonAsync("/sim-swap/v1/check", new { phoneNumber = Swapped2HoursAgo }, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
