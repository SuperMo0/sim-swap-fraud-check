using Microsoft.AspNetCore.Mvc;

namespace SimEventsProducer.Api;

/// <summary>
/// RFC 9457 problem types of this service. Each <c>type</c> URI is a section of
/// docs/problems.md, which says what the client should do.
/// </summary>
public static class Problems
{
    private const string TypeBase = "https://github.com/SuperMo0/sim-swap-fraud-check/blob/main/docs/problems.md#";

    public static ProblemDetails IdempotencyKeyMissing => Create(
        StatusCodes.Status400BadRequest, "idempotency-key-missing", "A valid Idempotency-Key header is required",
        "Send a unique key (for example a UUID, as an RFC 9651 string) with every POST, and the same key when you retry it. Keys are kept for 24 hours.");

    public static ProblemDetails IdempotencyKeyReused => Create(
        StatusCodes.Status422UnprocessableEntity, "idempotency-key-reused", "Idempotency-Key was already used for a different request",
        "Use a new key for a new request.");

    public static ProblemDetails IdempotencyKeyInUse => Create(
        StatusCodes.Status409Conflict, "idempotency-key-in-use", "A request with this Idempotency-Key is still being processed",
        "Retry after the first request has finished.");

    public static ProblemDetails UnknownNumber => Create(
        StatusCodes.Status404NotFound, "unknown-number", "No subscriber has this number",
        "A SIM swap needs an active number. Use ACTIVATION or PORT_IN for a new one.");

    public static ProblemDetails NumberAlreadyActive => Create(
        StatusCodes.Status409Conflict, "number-already-active", "The number is already active",
        "Use SIM_SWAP to move an active number to a new SIM.");

    public static ProblemDetails SameSim => Create(
        StatusCodes.Status409Conflict, "same-sim", "The number is already on this SIM",
        "Give a different newSimId, or leave it out to get a new one.");

    public static ProblemDetails ConcurrentChange => Create(
        StatusCodes.Status409Conflict, "concurrent-change", "The number was changed by another request",
        "Read the current state and try again.");

    public static ProblemDetails UnknownSimChange => Create(
        StatusCodes.Status404NotFound, "unknown-sim-change", "No SIM change has this event id",
        "Use the Location header returned when the change was made.");

    public static IResult ToResult(this ProblemDetails problem) => Results.Problem(problem);

    private static ProblemDetails Create(int status, string slug, string title, string detail) =>
        new() { Type = TypeBase + slug, Status = status, Title = title, Detail = detail };
}
