namespace SimEventsProducer.Api;

/// <summary>RFC 9457 problem types used by this service. Each <c>type</c> is documented in docs/problems.md.</summary>
public static class Problems
{
    private const string TypeBase = "https://github.com/SuperMo0/sim-swap-fraud-check/blob/main/docs/problems.md#";

    public static IResult IdempotencyKeyMissing() => Results.Problem(
        statusCode: StatusCodes.Status400BadRequest,
        type: TypeBase + "idempotency-key-missing",
        title: "Idempotency-Key header is required",
        detail: "Send a unique Idempotency-Key (for example a UUID) with every POST, and the same key when you retry it.");

    public static IResult IdempotencyKeyReused() => Results.Problem(
        statusCode: StatusCodes.Status422UnprocessableEntity,
        type: TypeBase + "idempotency-key-reused",
        title: "Idempotency-Key was already used for a different request",
        detail: "Use a new key for a new request.");

    public static IResult IdempotencyKeyInUse() => Results.Problem(
        statusCode: StatusCodes.Status409Conflict,
        type: TypeBase + "idempotency-key-in-use",
        title: "A request with this Idempotency-Key is still being processed",
        detail: "Retry after the first request has finished.");

    public static StoredResponse Problem(int status, string slug, string title, string detail) =>
        StoredResponse.Json(status, new
        {
            type = TypeBase + slug,
            title,
            status,
            detail,
        });
}
