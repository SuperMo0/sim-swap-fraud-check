using Microsoft.EntityFrameworkCore;
using SimSwap.Contracts.Events.V1;
using SimSwap.ServiceDefaults.Messaging;
using SimSwap.ServiceDefaults.Redaction;
using SimSwapApi.Data;

namespace SimSwapApi.Events;

/// <summary>
/// Applies a SIM change to the store. Idempotent: the event id is recorded in
/// the same transaction as the change, so a redelivered event is skipped. An
/// event older than what is stored (possible after a producer replay) does not
/// overwrite newer data.
/// </summary>
public sealed partial class SimChangedHandler(
    SimSwapDbContext db,
    TimeProvider clock,
    ILogger<SimChangedHandler> logger) : IMessageHandler<SimChanged>
{
    private static readonly TimeSpan MaxClockSkew = TimeSpan.FromMinutes(5);

    public async Task HandleAsync(SimChanged message, MessageContext context, CancellationToken cancellationToken)
    {
        var change = Validate(message);
        var now = clock.GetUtcNow();

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        // UPDLOCK and HOLDLOCK keep the "not there yet" answer true until the commit, so two
        // deliveries of one event at the same moment cannot both record it.
        var firstTime = await db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO processed_events (event_id, processed_at)
            SELECT {change.EventId}, {now}
            WHERE NOT EXISTS (SELECT 1 FROM processed_events WITH (UPDLOCK, HOLDLOCK) WHERE event_id = {change.EventId})
            """,
            cancellationToken);
        if (firstTime == 0)
        {
            LogDuplicate(change.EventId);
            return; // the transaction is rolled back on dispose; nothing changed
        }

        var applied = await db.Database.ExecuteSqlAsync(
            $"""
            MERGE sim_cards WITH (HOLDLOCK) AS stored
            USING (VALUES ({change.Msisdn}, {change.NewSimId}, {change.OccurredAt}, {change.EventId}, {now}))
                AS incoming (msisdn, current_sim_id, latest_sim_change, last_event_id, updated_at)
            ON stored.msisdn = incoming.msisdn
            WHEN MATCHED AND stored.latest_sim_change < incoming.latest_sim_change THEN UPDATE SET
                current_sim_id = incoming.current_sim_id,
                latest_sim_change = incoming.latest_sim_change,
                last_event_id = incoming.last_event_id,
                updated_at = incoming.updated_at
            WHEN NOT MATCHED THEN
                INSERT (msisdn, current_sim_id, latest_sim_change, last_event_id, updated_at)
                VALUES (incoming.msisdn, incoming.current_sim_id, incoming.latest_sim_change, incoming.last_event_id, incoming.updated_at);
            """,
            cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        if (applied == 0)
        {
            LogStale(change.EventId, change.Msisdn);
        }
        else
        {
            LogApplied(change.EventId, change.Msisdn, message.Reason);
        }
    }

    private Change Validate(SimChanged message)
    {
        if (!Guid.TryParse(message.EventId, out var eventId))
        {
            throw new InvalidMessageException("event_id is not a UUID.");
        }

        if (!Msisdn.IsValid(message.Msisdn))
        {
            throw new InvalidMessageException("msisdn is not in E.164 format.");
        }

        if (string.IsNullOrWhiteSpace(message.NewSimId) || message.NewSimId.Length > 32)
        {
            throw new InvalidMessageException("new_sim_id is missing or too long.");
        }

        if (message.OccurredAt is null)
        {
            throw new InvalidMessageException("occurred_at is missing.");
        }

        var occurredAt = message.OccurredAt.ToDateTimeOffset();
        if (occurredAt > clock.GetUtcNow() + MaxClockSkew)
        {
            throw new InvalidMessageException("occurred_at is in the future.");
        }

        return new Change(eventId, message.Msisdn, message.NewSimId, occurredAt);
    }

    private sealed record Change(Guid EventId, string Msisdn, string NewSimId, DateTimeOffset OccurredAt);

    [LoggerMessage(Level = LogLevel.Information, Message = "Applied SIM change {EventId} for {Msisdn} ({Reason})")]
    private partial void LogApplied(Guid eventId, [PhoneNumberData] string msisdn, ChangeReason reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "Skipped duplicate event {EventId}")]
    private partial void LogDuplicate(Guid eventId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Ignored event {EventId} for {Msisdn}: older than the stored change")]
    private partial void LogStale(Guid eventId, [PhoneNumberData] string msisdn);
}
