using System.Text.RegularExpressions;

namespace SimSwapApi.Camara;

/// <summary>The CAMARA <c>x-correlator</c> header: validated on the way in, echoed on the way out.</summary>
public static partial class CorrelatorHeader
{
    public const string Name = "x-correlator";

    // From the spec's XCorrelator schema.
    [GeneratedRegex(@"^[a-zA-Z0-9-_:;.\/<>{}]{0,256}$")]
    private static partial Regex Pattern();

    public static bool IsValid(string value) => Pattern().IsMatch(value);

    public static void Echo(HttpContext context)
    {
        var value = context.Request.Headers[Name].ToString();
        if (value.Length > 0 && IsValid(value))
        {
            context.Response.Headers[Name] = value;
        }
    }
}
