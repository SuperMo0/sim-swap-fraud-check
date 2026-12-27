using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Google.Protobuf.WellKnownTypes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using SimSwap.Contracts.Events.V1;
using SimSwap.ServiceDefaults.Messaging;
using SimSwap.Testing;

namespace FraudGuard.Tests;

/// <summary>The SIM change consumer's handler, through the real host and database.</summary>
public sealed class SessionRevocationTests(SqlServerFixture sqlServer) : IAsyncLifetime
{
    private FraudGuardFactory _factory = null!;
    private string _connectionString = null!;
    private HttpClient _browser = null!;

    public async ValueTask InitializeAsync()
    {
        _connectionString = sqlServer.NewDatabase();
        _factory = new FraudGuardFactory(_connectionString, new FakeTimeProvider(DateTimeOffset.UtcNow));
        _factory.OperatorAnswers(200, new { swapped = false });
        _browser = _factory.CreateBrowser();
        using var login = await LogInAsync();
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
    }

    /// <summary>Signs in while the operator's API answers "not swapped", as it does until it has heard of a swap.</summary>
    private Task<HttpResponseMessage> LogInAsync() => _browser.PostAsJsonAsync("/api/v1/login",
        new { phoneNumber = FraudGuardFactory.Customer, password = FraudGuardFactory.Password }, TestContext.Current.CancellationToken);

    private static async Task AssertSimSwapDetectedAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonObject>(TestContext.Current.CancellationToken);
        Assert.EndsWith("#sim-swap-detected", problem!["type"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    public async ValueTask DisposeAsync()
    {
        _browser.Dispose();
        await _factory.DisposeAsync();
    }

    private async Task HandleAsync(
        ChangeReason reason, string? eventId = null, string msisdn = FraudGuardFactory.Customer, TimeSpan? occurredAgo = null)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IMessageHandler<SimChanged>>().HandleAsync(
            new SimChanged
            {
                EventId = eventId ?? Guid.NewGuid().ToString(),
                Msisdn = msisdn,
                NewSimId = "8999900010219830481",
                OccurredAt = Timestamp.FromDateTimeOffset(_factory.Clock.GetUtcNow() - (occurredAgo ?? TimeSpan.Zero)),
                Reason = reason,
            },
            new MessageContext("t", 0, 0, msisdn, _factory.Clock.GetUtcNow()),
            TestContext.Current.CancellationToken);
    }

    private async Task<HttpStatusCode> MeAsync()
    {
        using var response = await _browser.GetAsync("/api/v1/me", TestContext.Current.CancellationToken);
        return response.StatusCode;
    }

    [Theory]
    [InlineData(ChangeReason.SimSwap)]
    [InlineData(ChangeReason.PortIn)]
    public async Task A_SIM_change_signs_the_customer_out_everywhere(ChangeReason reason)
    {
        Assert.Equal(HttpStatusCode.OK, await MeAsync());

        await HandleAsync(reason);

        Assert.Equal(HttpStatusCode.Unauthorized, await MeAsync());
    }

    [Fact]
    public async Task A_session_opened_after_the_change_but_before_the_event_arrived_is_revoked_too()
    {
        // The sign-in check ran before simswap-api had heard of the swap.
        await HandleAsync(ChangeReason.SimSwap, occurredAgo: TimeSpan.FromMinutes(5));

        Assert.Equal(HttpStatusCode.Unauthorized, await MeAsync());
    }

    [Fact]
    public async Task An_activation_leaves_the_session_alone_and_does_not_block_sign_in()
    {
        await HandleAsync(ChangeReason.Activation);

        Assert.Equal(HttpStatusCode.OK, await MeAsync());
        using var login = await LogInAsync();
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
    }

    [Theory]
    [InlineData(ChangeReason.SimSwap)]
    [InlineData(ChangeReason.PortIn)]
    public async Task Sign_in_is_blocked_after_the_event_even_while_the_operator_still_answers_not_swapped(ChangeReason reason)
    {
        await HandleAsync(reason, occurredAgo: TimeSpan.FromHours(23));

        using var login = await LogInAsync();

        await AssertSimSwapDetectedAsync(login);
        Assert.Equal(HttpStatusCode.Unauthorized, await MeAsync());
    }

    [Fact]
    public async Task An_older_event_that_arrives_late_does_not_unblock_sign_in()
    {
        await HandleAsync(ChangeReason.SimSwap, occurredAgo: TimeSpan.FromHours(1));
        await HandleAsync(ChangeReason.SimSwap, occurredAgo: TimeSpan.FromHours(48));

        using var login = await LogInAsync();

        await AssertSimSwapDetectedAsync(login);
    }

    [Fact]
    public async Task An_event_dated_in_the_future_blocks_sign_in_for_24_hours_and_no_longer()
    {
        await HandleAsync(ChangeReason.SimSwap, occurredAgo: TimeSpan.FromDays(-30));

        using var now = await LogInAsync();
        _factory.Clock.Advance(TimeSpan.FromHours(24) + TimeSpan.FromMinutes(1));
        using var later = await LogInAsync();

        await AssertSimSwapDetectedAsync(now);
        Assert.Equal(HttpStatusCode.OK, later.StatusCode);
    }

    [Fact]
    public async Task A_sign_in_that_overlaps_the_event_is_blocked()
    {
        // The handler has recorded the change on the account, but not committed yet.
        await using var handler = await OtherInstance.StartAsync(
            _connectionString,
            $"UPDATE accounts SET sim_changed_at = {_factory.Clock.GetUtcNow()} WHERE phone_number = {FraudGuardFactory.Customer}",
            TestContext.Current.CancellationToken);

        var login = LogInAsync();
        await handler.CommitWhenBlockingAsync(login, TestContext.Current.CancellationToken);

        using var response = await login;
        await AssertSimSwapDetectedAsync(response);
    }

    [Fact]
    public async Task An_event_that_overlaps_a_sign_in_ends_its_session()
    {
        using var logout = await _browser.PostAsync("/api/v1/logout", null, TestContext.Current.CancellationToken);

        // Stop the sign-in between its check of the account and storing its session: no session can be
        // added while another transaction holds the whole range of them.
        await using var pause = await OtherInstance.StartAsync(
            _connectionString, $"DECLARE @n int; SELECT @n = COUNT(*) FROM sessions WITH (HOLDLOCK)", TestContext.Current.CancellationToken);
        var login = LogInAsync();
        await pause.WaitUntilBlockedAsync(1, login, TestContext.Current.CancellationToken);

        // The event arrives now. It has to wait for the sign-in, or it would miss the session.
        var delivery = HandleAsync(ChangeReason.SimSwap);
        await pause.WaitUntilBlockedAsync(2, delivery, TestContext.Current.CancellationToken);
        Assert.False(login.IsCompleted);
        await pause.CommitWhenBlockingAsync(login, TestContext.Current.CancellationToken);

        using var response = await login;
        await delivery;
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, await MeAsync());
    }

    [Fact]
    public async Task A_change_older_than_24_hours_that_arrives_late_does_not_block_sign_in()
    {
        await HandleAsync(ChangeReason.SimSwap, occurredAgo: TimeSpan.FromHours(25));

        using var login = await LogInAsync();

        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
    }

    [Fact]
    public async Task Another_number_changing_SIM_leaves_the_session_alone()
    {
        await HandleAsync(ChangeReason.SimSwap, msisdn: "+99999990002");

        Assert.Equal(HttpStatusCode.OK, await MeAsync());
    }

    [Fact]
    public async Task A_redelivered_event_is_ignored()
    {
        var eventId = Guid.NewGuid().ToString();
        await HandleAsync(ChangeReason.SimSwap, eventId);

        // A new sign-in once the change is old enough, then the same event again: it must not end the new session.
        _factory.Clock.Advance(TimeSpan.FromHours(24) + TimeSpan.FromMinutes(1));
        using var login = await LogInAsync();
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        await HandleAsync(ChangeReason.SimSwap, eventId);

        Assert.Equal(HttpStatusCode.OK, await MeAsync());
    }

    [Fact]
    public async Task An_event_another_instance_is_handling_right_now_is_skipped()
    {
        var eventId = Guid.NewGuid();
        await using var other = await OtherInstance.StartAsync(
            _connectionString,
            $"INSERT INTO processed_events VALUES ({eventId}, SYSDATETIMEOFFSET())",
            TestContext.Current.CancellationToken);

        var delivery = HandleAsync(ChangeReason.SimSwap, eventId.ToString());
        await other.CommitWhenBlockingAsync(delivery, TestContext.Current.CancellationToken);
        await delivery;

        Assert.Equal(HttpStatusCode.OK, await MeAsync()); // left to the other instance, which revoked nothing here
    }

    public static TheoryData<string, SimChanged> InvalidEvents => new()
    {
        { "no event id", new SimChanged { Msisdn = FraudGuardFactory.Customer, OccurredAt = Timestamp.FromDateTimeOffset(DateTimeOffset.UnixEpoch) } },
        { "a date that does not exist", new SimChanged { EventId = Guid.NewGuid().ToString(), Msisdn = FraudGuardFactory.Customer, OccurredAt = new Timestamp { Seconds = long.MaxValue } } },
    };

    [Theory]
    [MemberData(nameof(InvalidEvents))]
    public async Task An_invalid_event_is_a_poison_message(string _, SimChanged message)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var handler = scope.ServiceProvider.GetRequiredService<IMessageHandler<SimChanged>>();

        await Assert.ThrowsAsync<InvalidMessageException>(() => handler.HandleAsync(
            message, new MessageContext("t", 0, 0, null, DateTimeOffset.UtcNow), TestContext.Current.CancellationToken));
    }
}
