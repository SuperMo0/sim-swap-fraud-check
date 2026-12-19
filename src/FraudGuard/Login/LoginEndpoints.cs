using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Mvc;
using SimSwap.ServiceDefaults.Redaction;

namespace FraudGuard.Login;

/// <summary>Body of <c>POST /api/v1/login</c>.</summary>
public sealed record LoginRequest(
    [Required, RegularExpression(@"^\+[1-9][0-9]{4,14}$", ErrorMessage = "phoneNumber must be in international format, for example +99999990001.")]
    string PhoneNumber,
    [Required, StringLength(128, MinimumLength = 1)]
    string Password);

/// <summary>The signed-in customer, phone number masked.</summary>
public sealed record SignedInCustomer(string DisplayName, string PhoneNumber);

public static class LoginEndpoints
{
    public const string RateLimitPolicy = "login";
    public const string SessionClaim = "sid";
    private const string ProblemBase = "https://github.com/SuperMo0/sim-swap-fraud-check/blob/main/docs/problems.md#";

    /// <summary>How long a client should wait before trying again when the check is down.</summary>
    public const int UnavailableRetryAfterSeconds = 30;

    public static IEndpointRouteBuilder MapLoginApi(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api/v1").WithTags("Sign-in");

        api.MapPost("/login", LoginAsync)
            .RequireRateLimiting(RateLimitPolicy)
            .Produces<SignedInCustomer>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        api.MapGet("/me", (ClaimsPrincipal user) => Results.Ok(new SignedInCustomer(
                user.FindFirstValue(ClaimTypes.Name)!,
                PhoneNumberMasker.Mask(user.FindFirstValue(ClaimTypes.MobilePhone)))))
            .RequireAuthorization()
            .Produces<SignedInCustomer>()
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        api.MapPost("/logout", async (HttpContext context, LoginService logins, CancellationToken cancellationToken) =>
            {
                // End the session on the server too, so a copy of the cookie stops working.
                if (Guid.TryParse(context.User.FindFirstValue(SessionClaim), out var sessionId))
                {
                    await logins.LogoutAsync(sessionId, cancellationToken);
                }

                await context.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
                return Results.NoContent();
            })
            .RequireAuthorization();

        return app;
    }

    private static async Task<IResult> LoginAsync(
        LoginRequest request, HttpContext context, LoginService logins, CancellationToken cancellationToken)
    {
        var result = await logins.LoginAsync(request.PhoneNumber, request.Password, cancellationToken);
        switch (result.Outcome)
        {
            case LoginOutcome.Allowed:
                var identity = new ClaimsIdentity(
                    [
                        new Claim(ClaimTypes.Name, result.Account!.DisplayName),
                        new Claim(ClaimTypes.MobilePhone, result.Account.PhoneNumber),
                        new Claim(SessionClaim, result.Session!.Id.ToString()),
                    ],
                    CookieAuthenticationDefaults.AuthenticationScheme);
                await context.SignInAsync(
                    CookieAuthenticationDefaults.AuthenticationScheme,
                    new ClaimsPrincipal(identity),
                    new AuthenticationProperties { ExpiresUtc = result.Session.ExpiresAt, IsPersistent = false });
                return Results.Ok(new SignedInCustomer(result.Account.DisplayName, PhoneNumberMasker.Mask(result.Account.PhoneNumber)));

            case LoginOutcome.InvalidCredentials:
                return Problem(StatusCodes.Status401Unauthorized, "invalid-credentials",
                    "Phone number or password is wrong", "Check both and try again.");

            case LoginOutcome.SimSwapDetected:
                return Problem(StatusCodes.Status403Forbidden, "sim-swap-detected",
                    "Sign-in paused: this number's SIM changed in the last 24 hours",
                    "To protect your account, confirm it's you by calling the number on your card or visiting a branch.");

            case LoginOutcome.SimSwapUnverifiable:
                return Problem(StatusCodes.Status403Forbidden, "sim-swap-unverifiable",
                    "Sign-in paused: the mobile operator cannot confirm this number",
                    "Confirm it's you by calling the number on your card or visiting a branch.");

            default:
                context.Response.Headers.RetryAfter = UnavailableRetryAfterSeconds.ToString(CultureInfo.InvariantCulture);
                return Problem(StatusCodes.Status503ServiceUnavailable, "sim-swap-check-unavailable",
                    "Sign-in is unavailable for a moment", "We could not complete a security check. Please try again shortly.");
        }
    }

    internal static IResult Problem(int status, string slug, string title, string detail) =>
        Results.Problem(type: ProblemBase + slug, statusCode: status, title: title, detail: detail);
}
