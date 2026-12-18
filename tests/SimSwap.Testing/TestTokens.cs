using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace SimSwap.Testing;

/// <summary>
/// Signs access tokens the way the authorization server would, with a key the
/// service under test is told to trust, so tests need no running Keycloak.
/// </summary>
public static class TestTokens
{
    public const string Issuer = "https://auth.test/realms/simswap";

    private static readonly RsaSecurityKey Key = new(RSA.Create(2048)) { KeyId = "test-key" };

    public static string Create(
        string audience,
        string clientId,
        string scope,
        TimeSpan? lifetime = null,
        IEnumerable<Claim>? extraClaims = null,
        SecurityKey? signingKey = null)
    {
        var now = DateTime.UtcNow;
        var expires = now + (lifetime ?? TimeSpan.FromMinutes(5));
        var claims = new List<Claim> { new("azp", clientId), new("scope", scope), new("sub", Guid.NewGuid().ToString()) };
        claims.AddRange(extraClaims ?? []);
        var token = new JwtSecurityToken(
            Issuer,
            audience,
            claims,
            notBefore: (expires < now ? expires : now).AddMinutes(-1),
            expires: expires,
            signingCredentials: new SigningCredentials(signingKey ?? Key, SecurityAlgorithms.RsaSha256));
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    /// <summary>A key nobody trusts, for forged-token tests.</summary>
    public static SecurityKey UntrustedKey() => new RsaSecurityKey(RSA.Create(2048)) { KeyId = "forged" };

    /// <summary>Makes the JWT bearer handler trust <see cref="TestTokens"/> instead of fetching keys from an authority.</summary>
    public static IServiceCollection TrustTestTokens(this IServiceCollection services) =>
        services.PostConfigure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, options =>
        {
            options.Authority = null;
            options.RequireHttpsMetadata = false;
            options.Configuration = new OpenIdConnectConfiguration { Issuer = Issuer };
            options.Configuration.SigningKeys.Add(Key);
            options.ConfigurationManager =
                new Microsoft.IdentityModel.Protocols.StaticConfigurationManager<OpenIdConnectConfiguration>(options.Configuration);
            options.TokenValidationParameters.ValidIssuer = Issuer;
            options.TokenValidationParameters.IssuerSigningKey = Key;
        });
}
