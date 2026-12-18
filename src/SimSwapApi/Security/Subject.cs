using System.Security.Claims;
using SimSwapApi.Camara;

namespace SimSwapApi.Security;

/// <summary>
/// Works out which phone number a request is about, as the spec's
/// "Identifying the phone number from the access token" section requires.
/// </summary>
public static class Subject
{
    /// <summary>
    /// A three-legged token names its subject's phone number in this claim
    /// (OpenID Connect standard claim). Two-legged tokens do not have it.
    /// </summary>
    public const string PhoneNumberClaim = "phone_number";

    public static (string? PhoneNumber, CamaraError? Error) Resolve(ClaimsPrincipal user, string? phoneNumberInBody)
    {
        var fromToken = user.FindFirst(PhoneNumberClaim)?.Value;
        return (fromToken, phoneNumberInBody) switch
        {
            (not null, not null) => (null, CamaraError.UnnecessaryIdentifier()),
            (not null, null) => (fromToken, null),
            (null, not null) => (phoneNumberInBody, null),
            (null, null) => (null, CamaraError.MissingIdentifier()),
        };
    }
}
