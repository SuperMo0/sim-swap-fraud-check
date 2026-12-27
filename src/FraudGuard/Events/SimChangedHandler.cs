using Microsoft.EntityFrameworkCore;
using SimSwap.Contracts.Events.V1;
using SimSwap.ServiceDefaults.Messaging;
using SimSwap.ServiceDefaults.Redaction;

namespace FraudGuard.Events;

/// <summary>
/// When a number moves to a new SIM, every open session of that number is
/// revoked: whoever holds the number now may not be the customer. That includes
/// sessions opened after the change but before this event arrived, because the
/// sign-in check may have run before simswap-api knew about the swap. The change
/// is also kept on the account, so that sign-in stays blocked while simswap-api is
/// still behind. Idempotent: the event id is recorded in the same transaction, so
/// a redelivered event does not end sessions opened since.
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

        DateTimeOffset occurredAt;
        try
        {
            occurredAt = message.OccurredAt.ToDateTimeOffset();
        }
        catch (InvalidOperationException)
        {
            throw new InvalidMessageException("occurred_at is not a valid date.");
        }

        var now = clock.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        // UPDLOCK and HOLDLOCK keep the "not there yet" answer true until the commit, so two
        // deliveries of one event at the same moment cannot both record it.
        var firstTime = await db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO processed_events (event_id, processed_at)
            SELECT {eventId}, {now}
            WHERE NOT EXISTS (SELECT 1 FROM processed_events WITH (UPDLOCK, HOLDLOCK) WHERE event_id = {eventId})
            """,
            cancellationToken);
        if (firstTime == 0)
        {
            return;
        }

        var revoked = 0;
        if (message.Reason is ChangeReason.SimSwap or ChangeReason.PortIn)
        {
            // A date in the future must not block sign-in for longer than the window.
            var changedAt = occurredAt < now ? occurredAt : now;

            // The account first, then its sessions. A sign-in locks the account until its session is
            // stored, so it either sees this change or has its session ended here.
            await db.Accounts
                .Where(a => a.PhoneNumber == message.Msisdn && (a.SimChangedAt == null || a.SimChangedAt < changedAt))
                .ExecuteUpdateAsync(a => a.SetProperty(x => x.SimChangedAt, changedAt), cancellationToken);
            revoked = await db.Sessions
                .Where(s => s.PhoneNumber == message.Msisdn && s.RevokedAt == null)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAt, now).SetProperty(x => x.RevokedReason, Session.RevokedBySimChange), cancellationToken);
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
