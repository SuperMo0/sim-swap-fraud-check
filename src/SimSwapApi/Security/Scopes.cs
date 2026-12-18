using Microsoft.AspNetCore.Authorization;

namespace SimSwapApi.Security;

/// <summary>OAuth scopes from the spec's security requirements, one policy per operation.</summary>
public static class Scopes
{
    public const string All = "sim-swap";
    public const string Check = "sim-swap:check";
    public const string RetrieveDate = "sim-swap:retrieve-date";

    /// <summary>The spec accepts either the operation scope or the API-wide <c>sim-swap</c> scope.</summary>
    public static AuthorizationPolicy RequireAnyOf(params string[] scopes) =>
        new AuthorizationPolicyBuilder()
            .RequireAuthenticatedUser()
            .RequireAssertion(context => context.User.FindAll("scope")
                .SelectMany(claim => claim.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                .Intersect(scopes, StringComparer.Ordinal)
                .Any())
            .Build();
}
