using System.Text.RegularExpressions;

namespace SimSwapApi.Events;

/// <summary>E.164 phone numbers, as the spec's <c>PhoneNumber</c> schema defines them.</summary>
public static partial class Msisdn
{
    [GeneratedRegex(@"^\+[1-9][0-9]{4,14}$")]
    private static partial Regex Pattern();

    public static bool IsValid(string? value) => value is not null && Pattern().IsMatch(value);
}
