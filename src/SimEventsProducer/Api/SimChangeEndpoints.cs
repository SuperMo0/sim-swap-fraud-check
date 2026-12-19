using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using SimEventsProducer.Data;
using SimEventsProducer.Network;
using SimSwap.Contracts.Events.V1;

namespace SimEventsProducer.Api;

/// <summary>Body of <c>POST /v1/sim-changes</c>.</summary>
public sealed record CreateSimChange(
    [property: Required, RegularExpression(@"^\+[1-9][0-9]{4,14}$", ErrorMessage = "msisdn must be an E.164 phone number, for example +99999990001.")]
    string Msisdn,
    [property: Required]
    SimChangeReason? Reason,
    [property: RegularExpression(@"^89[0-9]{17,18}$", ErrorMessage = "newSimId must be an ICCID: 19 or 20 digits starting with 89.")]
    string? NewSimId);

[JsonConverter(typeof(JsonStringEnumConverter<SimChangeReason>))]
public enum SimChangeReason
{
    [JsonStringEnumMemberName("SIM_SWAP")] SimSwap,
    [JsonStringEnumMemberName("ACTIVATION")] Activation,
    [JsonStringEnumMemberName("PORT_IN")] PortIn,
}

/// <summary>A recorded SIM change, and whether its event has reached Kafka yet.</summary>
public sealed record SimChangeResource(
    Guid EventId, string Msisdn, string? OldSimId, string NewSimId, DateTimeOffset OccurredAt, string Reason, string Status);

/// <summary>Operator console API: record a SIM change, as a network's provisioning system would.</summary>
public static class SimChangeEndpoints
{
    public const string WriteScope = "sim-events:write";

    public static IEndpointRouteBuilder MapSimChangeApi(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/v1/sim-changes").WithTags("SIM changes").RequireAuthorization(WriteScope);

        api.MapPost("/", CreateAsync)
            .WithName("createSimChange")
            .WithSummary("Record a SIM change and publish its event")
            .Accepts<CreateSimChange>("application/json")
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

    private static readonly JsonSerializerOptions StrictJson = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        NumberHandling = JsonNumberHandling.Strict,
    };

    private static async Task<IResult> CreateAsync(
        HttpContext context, IdempotencyKey idempotency, SimChangeService changes, CancellationToken cancellationToken)
    {
        var key = IdempotencyKey.Parse(context.Request.Headers[IdempotencyKey.HeaderName]);
        if (key is null)
        {
            return Problems.IdempotencyKeyMissing();
        }

        using var buffer = new MemoryStream();
        await context.Request.Body.CopyToAsync(buffer, cancellationToken);
        var body = buffer.ToArray();

        CreateSimChange? request;
        try
        {
            request = JsonSerializer.Deserialize<CreateSimChange>(body, StrictJson);
        }
        catch (JsonException e)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["body"] = [e.Message] });
        }

        var errors = Validate(request);
        if (errors.Count > 0)
        {
            return Results.ValidationProblem(errors);
        }

        var clientId = context.User.FindFirst("azp")?.Value ?? context.User.FindFirst("client_id")?.Value ?? "unknown";
        return await idempotency.ExecuteAsync(clientId, key, body, async token =>
        {
            var result = await changes.ChangeSimAsync(request!.Msisdn, request.NewSimId, ToReason(request.Reason!.Value), null, token);
            return result.Outcome switch
            {
                SimChangeOutcome.Changed => StoredResponse.Json(
                    StatusCodes.Status201Created,
                    ToResource(result.Event!, "pending"),
                    new() { ["Location"] = $"/v1/sim-changes/{result.Event!.EventId}" }),
                SimChangeOutcome.UnknownNumber => Problems.Problem(404, "unknown-number", "No subscriber has this number", "A SIM swap needs an active number. Use ACTIVATION or PORT_IN for a new one."),
                SimChangeOutcome.NumberAlreadyActive => Problems.Problem(409, "number-already-active", "The number is already active", "Use SIM_SWAP to move an active number to a new SIM."),
                SimChangeOutcome.SameSim => Problems.Problem(409, "same-sim", "The number is already on this SIM", "Give a different newSimId, or leave it out to get a new one."),
                _ => Problems.Problem(409, "concurrent-change", "The number was changed by another request", "Read the current state and try again."),
            };
        }, cancellationToken);
    }

    private static async Task<IResult> GetAsync(Guid eventId, NetworkDbContext db, CancellationToken cancellationToken)
    {
        var row = await db.Outbox.AsNoTracking().SingleOrDefaultAsync(m => m.EventId == eventId, cancellationToken);
        if (row is null)
        {
            return Results.Problem(statusCode: StatusCodes.Status404NotFound, title: "No SIM change with this event id");
        }

        return Results.Ok(ToResource(SimChanged.Parser.ParseFrom(row.Payload), row.PublishedAt is null ? "pending" : "published"));
    }

    private static Dictionary<string, string[]> Validate(CreateSimChange? request)
    {
        if (request is null)
        {
            return new() { ["body"] = ["A JSON object is required."] };
        }

        var results = new List<ValidationResult>();
        Validator.TryValidateObject(request, new ValidationContext(request), results, validateAllProperties: true);
        var errors = results
            .SelectMany(r => r.MemberNames.DefaultIfEmpty("body").Select(m => (Member: JsonNamingPolicy.CamelCase.ConvertName(m), r.ErrorMessage)))
            .GroupBy(e => e.Member)
            .ToDictionary(g => g.Key, g => g.Select(e => e.ErrorMessage ?? "Invalid.").ToArray());
        if (request.NewSimId is not null && !Iccid.IsValid(request.NewSimId) && !errors.ContainsKey("newSimId"))
        {
            errors["newSimId"] = ["newSimId has a wrong check digit."];
        }

        return errors;
    }

    private static ChangeReason ToReason(SimChangeReason reason) => reason switch
    {
        SimChangeReason.Activation => ChangeReason.Activation,
        SimChangeReason.PortIn => ChangeReason.PortIn,
        _ => ChangeReason.SimSwap,
    };

    private static SimChangeResource ToResource(SimChanged change, string status) => new(
        Guid.Parse(change.EventId),
        change.Msisdn,
        change.OldSimId.Length == 0 ? null : change.OldSimId,
        change.NewSimId,
        change.OccurredAt.ToDateTimeOffset(),
        change.Reason switch
        {
            ChangeReason.Activation => "ACTIVATION",
            ChangeReason.PortIn => "PORT_IN",
            _ => "SIM_SWAP",
        },
        status);
}
