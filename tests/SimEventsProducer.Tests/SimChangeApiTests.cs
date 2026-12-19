using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using SimEventsProducer.Data;
using SimSwap.Testing;

namespace SimEventsProducer.Tests;

/// <summary>The operator console API over HTTP, on a real database.</summary>
public sealed class SimChangeApiTests(PostgresFixture postgres, KafkaFixture kafka) : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);
    private const string Number = "+99999990001";
    private ProducerFactory _factory = null!;
    private HttpClient _client = null!;
    private string _connectionString = null!;

    public async ValueTask InitializeAsync()
    {
        _connectionString = await postgres.CreateDatabaseAsync();
        _factory = new ProducerFactory(_connectionString, kafka, new FakeTimeProvider(Now));
        _client = _factory.CreateClientWithToken();
        using var activation = await PostAsync("""{"msisdn":"+99999990001","reason":"ACTIVATION"}""", Guid.NewGuid().ToString());
        Assert.Equal(HttpStatusCode.Created, activation.StatusCode);
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
    }

    private async Task<HttpResponseMessage> PostAsync(string json, string? idempotencyKey, HttpClient? client = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/sim-changes")
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };
        if (idempotencyKey is not null)
        {
            request.Headers.TryAddWithoutValidation("Idempotency-Key", idempotencyKey);
        }

        return await (client ?? _client).SendAsync(request, TestContext.Current.CancellationToken);
    }

    private async Task<int> OutboxCountAsync()
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<NetworkDbContext>().Outbox.CountAsync(TestContext.Current.CancellationToken);
    }

    private static async Task<JsonNode> BodyAsync(HttpResponseMessage response) =>
        JsonNode.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!;

    [Fact]
    public async Task A_SIM_swap_is_recorded_with_its_outbox_event_and_returned_as_201_with_Location()
    {
        using var response = await PostAsync("""{"msisdn":"+99999990001","reason":"SIM_SWAP","newSimId":"89999000000000000007"}""", "\"key-1\"");

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await BodyAsync(response);
        Assert.Equal("+99999990001", body["msisdn"]!.GetValue<string>());
        Assert.Equal("89999000000000000007", body["newSimId"]!.GetValue<string>());
        Assert.Equal("SIM_SWAP", body["reason"]!.GetValue<string>());
        Assert.Equal("pending", body["status"]!.GetValue<string>());
        Assert.Equal($"/v1/sim-changes/{body["eventId"]}", response.Headers.Location!.ToString());
        Assert.Equal(2, await OutboxCountAsync()); // the activation and the swap

        using var read = await _client.GetAsync(response.Headers.Location, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        Assert.Equal(body["eventId"]!.ToString(), (await BodyAsync(read))["eventId"]!.ToString());
    }

    [Fact]
    public async Task A_retry_with_the_same_key_and_body_replays_the_response_without_a_second_change()
    {
        const string json = """{"msisdn":"+99999990001","reason":"SIM_SWAP"}""";
        using var first = await PostAsync(json, "retry-key");
        using var retry = await PostAsync(json, "retry-key");

        Assert.Equal(HttpStatusCode.Created, retry.StatusCode);
        Assert.Equal(
            await first.Content.ReadAsStringAsync(TestContext.Current.CancellationToken),
            await retry.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal(first.Headers.Location, retry.Headers.Location);
        Assert.Equal("true", retry.Headers.GetValues("Idempotent-Replayed").Single());
        Assert.False(first.Headers.Contains("Idempotent-Replayed"));
        Assert.Equal(2, await OutboxCountAsync());
    }

    [Fact]
    public async Task Concurrent_requests_with_one_key_make_one_change_and_the_others_get_its_response()
    {
        const string json = """{"msisdn":"+99999990001","reason":"SIM_SWAP"}""";

        var responses = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => PostAsync(json, "concurrent-key")));

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.Created, r.StatusCode));
        Assert.Single(responses, r => !r.Headers.Contains("Idempotent-Replayed"));
        Assert.Single(responses.Select(r => r.Headers.Location).Distinct());
        Assert.Equal(2, await OutboxCountAsync());
        foreach (var response in responses)
        {
            response.Dispose();
        }
    }

    [Fact]
    public async Task A_retry_while_the_first_request_is_still_running_is_409()
    {
        // Another request holds the key: its row is inserted in a transaction that has not finished.
        await using var firstRequest = new Npgsql.NpgsqlConnection(_connectionString);
        await firstRequest.OpenAsync(TestContext.Current.CancellationToken);
        await using var transaction = await firstRequest.BeginTransactionAsync(TestContext.Current.CancellationToken);
        await using (var claim = new Npgsql.NpgsqlCommand(
            "INSERT INTO idempotency_keys VALUES ('network-console', 'busy-key', 'x', 0, '', '{}', now(), now() + interval '1 day')",
            firstRequest, transaction))
        {
            await claim.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        using var retry = await PostAsync("""{"msisdn":"+99999990001","reason":"SIM_SWAP"}""", "busy-key");

        Assert.Equal(HttpStatusCode.Conflict, retry.StatusCode);
        Assert.EndsWith("#idempotency-key-in-use", (await BodyAsync(retry))["type"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_same_request_with_other_whitespace_or_property_order_is_a_retry()
    {
        using var first = await PostAsync("""{"msisdn":"+99999990001","reason":"SIM_SWAP"}""", "format-key");
        using var retry = await PostAsync("""{ "reason" : "SIM_SWAP",  "msisdn" : "+99999990001" }""", "format-key");

        Assert.Equal(HttpStatusCode.Created, retry.StatusCode);
        Assert.Equal("true", retry.Headers.GetValues("Idempotent-Replayed").Single());
    }

    [Fact]
    public async Task The_same_key_with_another_body_is_422()
    {
        using var first = await PostAsync("""{"msisdn":"+99999990001","reason":"SIM_SWAP"}""", "reused-key");
        using var reused = await PostAsync("""{"msisdn":"+99999990002","reason":"ACTIVATION"}""", "reused-key");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, reused.StatusCode);
        Assert.Equal("application/problem+json", reused.Content.Headers.ContentType?.MediaType);
        Assert.EndsWith("#idempotency-key-reused", (await BodyAsync(reused))["type"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_request_without_an_Idempotency_Key_is_400()
    {
        using var response = await PostAsync("""{"msisdn":"+99999990001","reason":"SIM_SWAP"}""", null);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.EndsWith("#idempotency-key-missing", (await BodyAsync(response))["type"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"msisdn":"0999990001","reason":"SIM_SWAP"}""", "msisdn")]
    [InlineData("""{"msisdn":"+99999990001"}""", "reason")]
    [InlineData("""{"msisdn":"+99999990001","reason":"SIM_SWAP","newSimId":"8999900010219830482"}""", "newSimId")]
    [InlineData("""{"msisdn":"+99999990001","reason":"SIM_SWAP","newSimId":"1234"}""", "newSimId")]
    public async Task Invalid_fields_are_400_validation_problems_naming_the_field(string json, string field)
    {
        using var response = await PostAsync(json, Guid.NewGuid().ToString());

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var errors = (await BodyAsync(response))["errors"]!.AsObject();
        Assert.Contains(errors, e => string.Equals(e.Key, field, StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("""{"msisdn":"+99999990001","reason":"STOLEN"}""")]
    [InlineData("""{"msisdn":"+99999990001","reason":"SIM_SWAP","extra":1}""")]
    [InlineData("""{"msisdn":""")]
    public async Task Bodies_that_do_not_match_the_contract_are_400_problems(string json)
    {
        using var response = await PostAsync(json, Guid.NewGuid().ToString());

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(1, await OutboxCountAsync());
    }

    [Theory]
    [InlineData("""{"msisdn":"+99999990077","reason":"SIM_SWAP"}""", HttpStatusCode.NotFound, "unknown-number")]
    [InlineData("""{"msisdn":"+99999990001","reason":"ACTIVATION"}""", HttpStatusCode.Conflict, "number-already-active")]
    public async Task Changes_the_network_cannot_make_are_problem_details(string json, HttpStatusCode status, string problem)
    {
        using var response = await PostAsync(json, Guid.NewGuid().ToString());

        Assert.Equal(status, response.StatusCode);
        Assert.EndsWith($"#{problem}", (await BodyAsync(response))["type"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Equal(1, await OutboxCountAsync());
    }

    [Fact]
    public async Task Writes_need_a_token_with_the_write_scope()
    {
        using var anonymous = _factory.CreateClient();
        using var readOnly = _factory.CreateClientWithToken(scope: "openid");

        using var noToken = await PostAsync("""{"msisdn":"+99999990001","reason":"SIM_SWAP"}""", "k1", anonymous);
        using var noScope = await PostAsync("""{"msisdn":"+99999990001","reason":"SIM_SWAP"}""", "k2", readOnly);

        Assert.Equal(HttpStatusCode.Unauthorized, noToken.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, noScope.StatusCode);
        Assert.Equal(1, await OutboxCountAsync());
    }

    [Fact]
    public async Task An_unknown_event_id_is_404()
    {
        using var response = await _client.GetAsync($"/v1/sim-changes/{Guid.NewGuid()}", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }
}
