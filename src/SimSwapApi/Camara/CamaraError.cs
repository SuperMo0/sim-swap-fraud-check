using Microsoft.AspNetCore.WebUtilities;

namespace SimSwapApi.Camara;

/// <summary>
/// An error from the CAMARA error catalogue. Written as the spec's <c>ErrorInfo</c>
/// (<c>status</c>, <c>code</c>, <c>message</c>) plus the RFC 9457 members <c>title</c>
/// and <c>instance</c>, so one body satisfies both. See README, "Errors".
/// </summary>
public sealed record CamaraError(int Status, string Code, string Message)
{
    public static CamaraError InvalidArgument(string? message = null) =>
        new(StatusCodes.Status400BadRequest, "INVALID_ARGUMENT", message ?? "Client specified an invalid argument, request body or query param.");

    public static CamaraError OutOfRange(string? message = null) =>
        new(StatusCodes.Status400BadRequest, "OUT_OF_RANGE", message ?? "Client specified an invalid range.");

    public static CamaraError Unauthenticated() =>
        new(StatusCodes.Status401Unauthorized, "UNAUTHENTICATED", "Request not authenticated due to missing, invalid, or expired credentials. A new authentication is required.");

    public static CamaraError PermissionDenied() =>
        new(StatusCodes.Status403Forbidden, "PERMISSION_DENIED", "Client does not have sufficient permissions to perform this action.");

    public static CamaraError IdentifierNotFound() =>
        new(StatusCodes.Status404NotFound, "IDENTIFIER_NOT_FOUND", "The identifier is not found.");

    public static CamaraError MissingIdentifier() =>
        new(StatusCodes.Status422UnprocessableEntity, "MISSING_IDENTIFIER", "The phone number cannot be identified.");

    public static CamaraError UnnecessaryIdentifier() =>
        new(StatusCodes.Status422UnprocessableEntity, "UNNECESSARY_IDENTIFIER", "The phone number is already identified by the access token.");

    public static CamaraError TooManyRequests() =>
        new(StatusCodes.Status429TooManyRequests, "TOO_MANY_REQUESTS", "Rate limit reached.");

    public static CamaraError Internal() =>
        new(StatusCodes.Status500InternalServerError, "INTERNAL", "Unknown server error. Typically a server bug.");

    /// <summary>Writes the error with <c>application/json</c>, the media type the spec declares.</summary>
    public Task WriteAsync(HttpContext context)
    {
        context.Response.StatusCode = Status;
        CorrelatorHeader.Echo(context);
        return context.Response.WriteAsJsonAsync(
            new ErrorInfo(Status, Code, Message, ReasonPhrases.GetReasonPhrase(Status), context.Request.Path),
            CamaraJson.Options,
            contentType: "application/json");
    }

    public IResult ToResult() => new CamaraErrorResult(this);

    private sealed class CamaraErrorResult(CamaraError error) : IResult
    {
        public Task ExecuteAsync(HttpContext httpContext) => error.WriteAsync(httpContext);
    }
}

/// <summary>
/// The error body: the spec's <c>ErrorInfo</c> members (<c>status</c>, <c>code</c>,
/// <c>message</c>) and the RFC 9457 members <c>title</c> and <c>instance</c>.
/// </summary>
public sealed record ErrorInfo(int Status, string Code, string Message, string Title, string Instance);
