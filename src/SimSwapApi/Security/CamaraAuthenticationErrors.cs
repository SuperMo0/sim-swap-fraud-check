using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Options;
using SimSwapApi.Camara;

namespace SimSwapApi.Security;

/// <summary>
/// Answers token failures with CAMARA error bodies: 401 UNAUTHENTICATED with an
/// RFC 6750 <c>WWW-Authenticate</c> challenge, and 403 PERMISSION_DENIED.
/// Token validation itself is the shared setup in <c>BearerTokens</c>.
/// </summary>
internal sealed class CamaraAuthenticationErrors : IPostConfigureOptions<JwtBearerOptions>
{
    public void PostConfigure(string? name, JwtBearerOptions options)
    {
        if (name != JwtBearerDefaults.AuthenticationScheme)
        {
            return;
        }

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
}
