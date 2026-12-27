using System.Diagnostics;
using Google.Protobuf;
using Google.Protobuf.WellKnownTypes;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using SimEventsProducer.Data;
using SimSwap.Contracts;
using SimSwap.Contracts.Events.V1;
using SimSwap.ServiceDefaults.Messaging;

namespace SimEventsProducer.Network;

/// <summary>The outcome of a SIM change request.</summary>
public enum SimChangeOutcome
{
    Changed,
    UnknownNumber,
    NumberAlreadyActive,
    SameSim,
    ConcurrentChange,
}

public sealed record SimChangeResult(SimChangeOutcome Outcome, SimChanged? Event = null);

/// <summary>
/// Changes the SIM behind a number. The subscriber row and the event's outbox
/// row are written in one database transaction, so an event is published if
/// and only if the change was stored (transactional outbox).
/// </summary>
public sealed class SimChangeService(NetworkDbContext db, TimeProvider clock)
{
    public async Task<SimChangeResult> ChangeSimAsync(
        string msisdn,
        string? newSimId,
        ChangeReason reason,
        DateTimeOffset? occurredAt,
        CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var subscriber = await db.Subscribers.SingleOrDefaultAsync(s => s.Msisdn == msisdn, cancellationToken);
        var simId = newSimId ?? Iccid.New();
        string oldSimId;

        if (reason is ChangeReason.Activation or ChangeReason.PortIn)
        {
            if (subscriber is not null)
            {
                return new(SimChangeOutcome.NumberAlreadyActive);
            }

            oldSimId = string.Empty;
            db.Subscribers.Add(new Subscriber { Msisdn = msisdn, SimId = simId, UpdatedAt = now });
        }
        else
        {
            if (subscriber is null)
            {
                return new(SimChangeOutcome.UnknownNumber);
            }

            if (subscriber.SimId == simId)
            {
                return new(SimChangeOutcome.SameSim);
            }

            oldSimId = subscriber.SimId;
            subscriber.SimId = simId;
            subscriber.UpdatedAt = now;
            subscriber.Version++;
        }

        var change = new SimChanged
        {
            EventId = Guid.CreateVersion7(now).ToString(),
            Msisdn = msisdn,
            OldSimId = oldSimId,
            NewSimId = simId,
            OccurredAt = Timestamp.FromDateTimeOffset(occurredAt ?? now),
            Reason = reason,
        };
        db.Outbox.Add(new OutboxMessage
        {
            EventId = Guid.Parse(change.EventId),
            Topic = Topics.SimChanges,
            Key = msisdn, // one number, one partition: its events stay in order
            Payload = change.ToByteArray(),
            TraceContext = TraceContextPropagation.Capture(Activity.Current),
            CreatedAt = now,
        });

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException e) when (e is DbUpdateConcurrencyException || IsUniqueViolation(e))
        {
            db.ChangeTracker.Clear();
            return new(SimChangeOutcome.ConcurrentChange);
        }

        return new(SimChangeOutcome.Changed, change);
    }

    private static bool IsUniqueViolation(DbUpdateException e) =>
        e.InnerException is SqlException { Number: SqlErrors.DuplicateKey or SqlErrors.DuplicateIndexKey };
}
