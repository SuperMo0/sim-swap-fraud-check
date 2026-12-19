using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SimEventsProducer.Data;
using SimEventsProducer.Network;
using SimSwap.Contracts.Events.V1;
using SimSwap.ServiceDefaults.Security;

namespace SimEventsProducer.Api;

/// <summary>Operator console API: record a SIM change, as a network's provisioning system would.</summary>
public static class SimChangeEndpoints
{
    public const string WriteScope = "sim-events:write";
    private const int MaxBodyBytes = 4 * 1024;

    public static IEndpointRouteBuilder MapSimChangeApi(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/v1/sim-changes").WithTags("SIM changes").RequireAuthorization(WriteScope);

        api.MapPost("/", CreateAsync)
            .WithName("createSimChange")
            .WithSummary("Record a SIM change and publish its event")
            .WithDescription("Requires an Idempotency-Key header. A retry with the same key and body within 24 hours gets the first response back.")
            .WithMetadata(new RequestSizeLimitAttribute(MaxBodyBytes))
            .Produces<SimChangeResource>(StatusCodes.Status201Created)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        api.MapGet("/{eventId:guid}", GetAsync)
            .WithName("getSimChange")
            .WithSummary("Read a recorded SIM change and its publishing status")
            .Produces<SimChangeResource>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        return app;
    }

    private static async Task<IResult> CreateAsync(
        CreateSimChange request,
        [FromHeader(Name = IdempotencyKey.HeaderName)] string? idempotencyKey,
        HttpContext context,
        IdempotencyKey idempotency,
        SimChangeService changes,
        CancellationToken cancellationToken)
    {
        var key = IdempotencyKey.Parse(idempotencyKey);
        if (key is null)
        {
            return Problems.IdempotencyKeyMissing.ToResult();
        }

        // The authorization policy guarantees an authenticated client.
        var clientId = context.User.ClientId()!;
        return await idempotency.ExecuteAsync(clientId, key, IdempotencyKey.Fingerprint(request), async token =>
        {
            var result = await changes.ChangeSimAsync(
                request.Msisdn, request.NewSimId, SimChangeReasons.ToEvent(request.Reason!.Value), null, token);
            return result.Outcome switch
            {
                SimChangeOutcome.Changed => StoredResponse.Json(
                    StatusCodes.Status201Created,
                    SimChangeResource.From(result.Event!, PublishingStatus.Pending),
                    new() { ["Location"] = $"/v1/sim-changes/{result.Event!.EventId}" }),
                SimChangeOutcome.UnknownNumber => StoredResponse.Problem(Problems.UnknownNumber),
                SimChangeOutcome.NumberAlreadyActive => StoredResponse.Problem(Problems.NumberAlreadyActive),
                SimChangeOutcome.SameSim => StoredResponse.Problem(Problems.SameSim),
                _ => StoredResponse.Problem(Problems.ConcurrentChange),
            };
        }, cancellationToken);
    }

    private static async Task<IResult> GetAsync(Guid eventId, NetworkDbContext db, CancellationToken cancellationToken)
    {
        var row = await db.Outbox.AsNoTracking().SingleOrDefaultAsync(m => m.EventId == eventId, cancellationToken);
        return row is null
            ? Problems.UnknownSimChange.ToResult()
            : Results.Ok(SimChangeResource.From(
                SimChanged.Parser.ParseFrom(row.Payload),
                row.PublishedAt is null ? PublishingStatus.Pending : PublishingStatus.Published));
    }
}
