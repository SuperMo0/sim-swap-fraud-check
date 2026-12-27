using System.Net;
using System.Net.Http.Json;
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
        using var login = await _browser.PostAsJsonAsync("/api/v1/login",
            new { phoneNumber = FraudGuardFactory.Customer, password = FraudGuardFactory.Password }, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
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
    public async Task An_activation_leaves_the_session_alone()
    {
        await HandleAsync(ChangeReason.Activation);

        Assert.Equal(HttpStatusCode.OK, await MeAsync());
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

        // A new sign-in after the change, then the same event again: it must not end the new session.
        _factory.Clock.Advance(TimeSpan.FromMinutes(1));
        using var login = await _browser.PostAsJsonAsync("/api/v1/login",
            new { phoneNumber = FraudGuardFactory.Customer, password = FraudGuardFactory.Password }, TestContext.Current.CancellationToken);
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

    [Fact]
    public async Task An_event_without_an_id_is_a_poison_message()
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var handler = scope.ServiceProvider.GetRequiredService<IMessageHandler<SimChanged>>();

        await Assert.ThrowsAsync<InvalidMessageException>(() => handler.HandleAsync(
            new SimChanged { Msisdn = FraudGuardFactory.Customer, OccurredAt = Timestamp.FromDateTimeOffset(DateTimeOffset.UtcNow) },
            new MessageContext("t", 0, 0, null, DateTimeOffset.UtcNow),
            TestContext.Current.CancellationToken));
    }
}
