using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Options;
using SimSwapApi.Camara;

namespace SimSwapApi.Security;

/// <summary>
/// Validates access tokens against the authorization server's published keys,
/// and answers failures with CAMARA error bodies: 401 UNAUTHENTICATED with an
/// RFC 6750 <c>WWW-Authenticate</c> challenge, 403 PERMISSION_DENIED.
/// </summary>
internal sealed class ConfigureJwtBearer(IOptions<AuthOptions> auth) : IConfigureNamedOptions<JwtBearerOptions>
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
        options.Events = new JwtBearerEvents
        {
            OnChallenge = async context =>
            {
                context.HandleResponse();
                context.Response.Headers.WWWAuthenticate = context.AuthenticateFailure is null
                    ? "Bearer"
                    : "Bearer error=\"invalid_token\"";
                await CamaraError.Unauthenticated().WriteAsync(context.HttpContext);
            },
            OnForbidden = context => CamaraError.PermissionDenied().WriteAsync(context.HttpContext),
        };
    }

    public void Configure(JwtBearerOptions options) => Configure(JwtBearerDefaults.AuthenticationScheme, options);
}
