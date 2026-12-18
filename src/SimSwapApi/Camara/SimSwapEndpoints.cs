using Asp.Versioning;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using SimSwapApi.Data;
using SimSwapApi.Security;

namespace SimSwapApi.Camara;

/// <summary>The two operations of CAMARA SIM Swap 2.2.0, under <c>/sim-swap/v2</c>.</summary>
public static class SimSwapEndpoints
{
    public static IEndpointRouteBuilder MapSimSwapApi(this IEndpointRouteBuilder app)
    {
        var versions = app.NewApiVersionSet("SimSwap").HasApiVersion(new ApiVersion(2)).ReportApiVersions().Build();

        var api = app.MapGroup("/sim-swap/v{version:apiVersion}")
            .WithApiVersionSet(versions)
            .MapToApiVersion(new ApiVersion(2))
            .WithMetadata(new RequestSizeLimitAttribute(CamaraRequestReader.MaxBodyBytes))
            .WithTags("SIM Swap");

        api.MapPost("/check", CheckAsync)
            .WithName("checkSimSwap")
            .WithSummary("Check SIM swap")
            .WithDescription("Check if SIM swap has been performed during a past period")
            .RequireAuthorization(Scopes.Check)
            .Accepts<CreateCheckSimSwap>("application/json")
            .Produces<CheckSimSwapInfo>()
            .ProducesCamaraErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized,
                StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound,
                StatusCodes.Status422UnprocessableEntity, StatusCodes.Status429TooManyRequests);

        api.MapPost("/retrieve-date", RetrieveDateAsync)
            .WithName("retrieveSimSwapDate")
            .WithSummary("Retrieve SIM swap date")
            .WithDescription("Get timestamp of last SIM swap event for a mobile user account provided with phone number.")
            .RequireAuthorization(Scopes.RetrieveDate)
            .Accepts<CreateSimSwapDate>("application/json")
            .Produces<SimSwapInfo>()
            .ProducesCamaraErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized,
                StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound,
                StatusCodes.Status422UnprocessableEntity, StatusCodes.Status429TooManyRequests);

        return app;
    }

    private static RouteHandlerBuilder ProducesCamaraErrors(this RouteHandlerBuilder builder, params int[] statusCodes)
    {
        foreach (var status in statusCodes)
        {
            builder.Produces<ErrorInfo>(status, "application/json");
        }

        return builder;
    }

    private static async Task<IResult> CheckAsync(
        HttpContext context, SimSwapStore store, IOptions<SimSwapOptions> options, CancellationToken cancellationToken)
    {
        if (InvalidCorrelator(context) is { } correlatorError)
        {
            return correlatorError.ToResult();
        }

        var (request, error) = await CamaraRequestReader.ReadCheckAsync(
            context.Request, options.Value.MonitoredPeriodHours, cancellationToken);
        if (error is not null)
        {
            return error.ToResult();
        }

        var (phoneNumber, subjectError) = Subject.Resolve(context.User, request!.PhoneNumber);
        if (subjectError is not null)
        {
            return subjectError.ToResult();
        }

        var swapped = await store.SwappedWithinAsync(
            phoneNumber!, request.MaxAge ?? CamaraRequestReader.DefaultMaxAgeHours, cancellationToken);
        if (swapped is null)
        {
            return CamaraError.IdentifierNotFound().ToResult();
        }

        CorrelatorHeader.Echo(context);
        return Results.Json(new CheckSimSwapInfo(swapped.Value), CamaraJson.Options);
    }

    private static async Task<IResult> RetrieveDateAsync(
        HttpContext context,
        SimSwapStore store,
        IOptions<SimSwapOptions> options,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        if (InvalidCorrelator(context) is { } correlatorError)
        {
            return correlatorError.ToResult();
        }

        var (request, error) = await CamaraRequestReader.ReadRetrieveDateAsync(context.Request, cancellationToken);
        if (error is not null)
        {
            return error.ToResult();
        }

        var (phoneNumber, subjectError) = Subject.Resolve(context.User, request!.PhoneNumber);
        if (subjectError is not null)
        {
            return subjectError.ToResult();
        }

        var latest = await store.LatestChangeAsync(phoneNumber!, cancellationToken);
        if (latest is null)
        {
            return CamaraError.IdentifierNotFound().ToResult();
        }

        // Outside the monitored period the date may not be shared: null plus the period, in days.
        var monitoredHours = options.Value.MonitoredPeriodHours;
        var info = clock.GetUtcNow() - latest.Value <= TimeSpan.FromHours(monitoredHours)
            ? new SimSwapInfo(latest.Value, null)
            : new SimSwapInfo(null, monitoredHours / 24);

        CorrelatorHeader.Echo(context);
        return Results.Json(info, CamaraJson.Options);
    }

    private static CamaraError? InvalidCorrelator(HttpContext context)
    {
        var value = context.Request.Headers[CorrelatorHeader.Name];
        return value.Count == 0 || CorrelatorHeader.IsValid(value.ToString())
            ? null
            : CamaraError.InvalidArgument("x-correlator header does not match the required pattern.");
    }
}
