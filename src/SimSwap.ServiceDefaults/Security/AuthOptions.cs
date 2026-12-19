using System.ComponentModel.DataAnnotations;

namespace SimSwap.ServiceDefaults.Security;

/// <summary>JWT bearer validation settings, from the <c>Auth</c> section.</summary>
public sealed class AuthOptions
{
    public const string SectionName = "Auth";

    /// <summary>The authorization server's issuer URL. Signing keys come from its OpenID Connect discovery document.</summary>
    [Required]
    public string Authority { get; set; } = string.Empty;

    /// <summary>The <c>aud</c> value tokens for this API must carry.</summary>
    [Required]
    public string Audience { get; set; } = string.Empty;

    /// <summary>Only for local runs against an http authorization server.</summary>
    public bool RequireHttpsMetadata { get; set; } = true;
}
