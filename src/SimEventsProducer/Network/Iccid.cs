using System.Security.Cryptography;

namespace SimEventsProducer.Network;

/// <summary>
/// SIM card numbers (ICCID, ITU-T E.118): 89 for telecom, then a country code,
/// an issuer and an account number, ending in a Luhn check digit. This
/// simulator uses country code 999, which no country has.
/// </summary>
public static class Iccid
{
    private const string Prefix = "89999";

    public static string New()
    {
        Span<char> digits = stackalloc char[18];
        Prefix.AsSpan().CopyTo(digits);
        for (var i = Prefix.Length; i < digits.Length; i++)
        {
            digits[i] = (char)('0' + RandomNumberGenerator.GetInt32(10));
        }

        var body = new string(digits);
        return body + CheckDigit(body);
    }

    public static bool IsValid(string? value) =>
        value is { Length: >= 19 and <= 20 }
        && value.All(char.IsAsciiDigit)
        && value.StartsWith("89", StringComparison.Ordinal)
        && CheckDigit(value[..^1]) == value[^1];

    private static char CheckDigit(string body)
    {
        var sum = 0;
        for (var i = 0; i < body.Length; i++)
        {
            var digit = body[body.Length - 1 - i] - '0';
            if (i % 2 == 0)
            {
                digit *= 2;
                if (digit > 9)
                {
                    digit -= 9;
                }
            }

            sum += digit;
        }

        return (char)('0' + ((10 - (sum % 10)) % 10));
    }
}
