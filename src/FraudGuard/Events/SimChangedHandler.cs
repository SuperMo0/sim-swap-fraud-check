using Microsoft.EntityFrameworkCore;
using SimSwap.Contracts.Events.V1;
using SimSwap.ServiceDefaults.Messaging;
using SimSwap.ServiceDefaults.Redaction;

namespace FraudGuard.Events;

/// <summary>
/// When a number moves to a new SIM, sessions opened before the change are
/// revoked: whoever holds the number now may not be the customer. Idempotent:
/// the event id is recorded in the same transaction.
/// </summary>
public sealed partial class SimChangedHandler(
    FraudGuardDbContext db,
    TimeProvider clock,
    ILogger<SimChangedHandler> logger) : IMessageHandler<SimChanged>
{
    public async Task HandleAsync(SimChanged message, MessageContext context, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(message.EventId, out var eventId) || message.OccurredAt is null || string.IsNullOrEmpty(message.Msisdn))
        {
            throw new InvalidMessageException("SimChanged is missing event_id, msisdn or occurred_at.");
        }

        var now = clock.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var firstTime = await db.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO processed_events (event_id, processed_at) VALUES ({eventId}, {now}) ON CONFLICT (event_id) DO NOTHING",
            cancellationToken);
        if (firstTime == 0)
        {
            return;
        }

        var revoked = 0;
        if (message.Reason is ChangeReason.SimSwap or ChangeReason.PortIn)
        {
            var changedAt = message.OccurredAt.ToDateTimeOffset();
            revoked = await db.Sessions
                .Where(s => s.PhoneNumber == message.Msisdn && s.RevokedAt == null && s.CreatedAt < changedAt)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAt, now).SetProperty(x => x.RevokedReason, "sim-change"), cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        if (revoked > 0)
        {
            LogRevoked(revoked, message.Msisdn);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Revoked {Count} session(s) of {PhoneNumber} after a SIM change")]
    private partial void LogRevoked(int count, [PhoneNumberData] string phoneNumber);
}
