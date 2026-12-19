using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace SimSwap.ServiceDefaults.Security;

/// <summary>
/// OAuth 2.0 bearer access tokens (RFC 6749, RFC 6750) as JWTs (RFC 7519),
/// validated the same way in every service: issuer and signing keys from the
/// authorization server's discovery document, audience, lifetime with 30 s of
/// clock skew, and the JWT claim names kept as issued.
/// </summary>
public static class BearerTokens
{
    public static IHostApplicationBuilder AddBearerTokens(this IHostApplicationBuilder builder)
    {
        builder.Services.AddOptions<AuthOptions>()
            .Bind(builder.Configuration.GetSection(AuthOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();
        builder.Services.AddSingleton<IConfigureOptions<JwtBearerOptions>, ConfigureFromAuthOptions>();
        builder.Services.AddHostedService<SigningKeysWarmUp>();
        return builder;
    }

    /// <summary>A policy met by a token whose <c>scope</c> claim holds any of <paramref name="scopes"/>.</summary>
    public static AuthorizationPolicy RequireAnyScope(params string[] scopes) =>
        new AuthorizationPolicyBuilder()
            .RequireAuthenticatedUser()
            .RequireAssertion(context => context.User.FindAll("scope")
                .SelectMany(claim => claim.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                .Intersect(scopes, StringComparer.Ordinal)
                .Any())
            .Build();

    /// <summary>The OAuth client that called: <c>azp</c> (OpenID Connect), <c>client_id</c> (RFC 9068), or the subject.</summary>
    public static string? ClientId(this System.Security.Claims.ClaimsPrincipal user) =>
        user.FindFirst("azp")?.Value ?? user.FindFirst("client_id")?.Value ?? user.FindFirst("sub")?.Value;

    private sealed class ConfigureFromAuthOptions(IOptions<AuthOptions> auth) : IConfigureNamedOptions<JwtBearerOptions>
    {
        public void Configure(string? name, JwtBearerOptions options)
        {
            if (name != JwtBearerDefaults.AuthenticationScheme)
            {
                return;
            }

            var settings = auth.Value;
            options.Authority = settings.Authority;
            options.Audience = settings.Audience;
            options.RequireHttpsMetadata = settings.RequireHttpsMetadata;
            options.MapInboundClaims = false; // keep JWT claim names: scope, azp, phone_number
            options.TokenValidationParameters.ValidateIssuer = true;
            options.TokenValidationParameters.ValidateAudience = true;
            options.TokenValidationParameters.ValidateLifetime = true;
            options.TokenValidationParameters.ClockSkew = TimeSpan.FromSeconds(30);
            options.TokenValidationParameters.ValidTypes = ["JWT", "at+jwt"];
        }

        public void Configure(JwtBearerOptions options) => Configure(JwtBearerDefaults.AuthenticationScheme, options);
    }
}
