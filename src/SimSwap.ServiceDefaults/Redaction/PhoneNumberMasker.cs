using Microsoft.Extensions.Compliance.Redaction;

namespace SimSwap.ServiceDefaults.Redaction;

/// <summary>
/// Masks a phone number but keeps the first four and last two characters,
/// for example <c>+99999990001</c> becomes <c>+999******01</c>. That is enough
/// to tell numbers apart while debugging, and not enough to call anyone.
/// </summary>
public sealed class PhoneNumberMasker : Redactor
{
    private const int KeepStart = 4;
    private const int KeepEnd = 2;

    public static string Mask(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        if (value.Length <= KeepStart + KeepEnd)
        {
            return new string('*', value.Length);
        }

        return string.Concat(value.AsSpan(0, KeepStart), new string('*', value.Length - KeepStart - KeepEnd), value.AsSpan(value.Length - KeepEnd));
    }

    public override int GetRedactedLength(ReadOnlySpan<char> input) => input.Length;

    public override int Redact(ReadOnlySpan<char> source, Span<char> destination)
    {
        var masked = Mask(source.ToString());
        masked.AsSpan().CopyTo(destination);
        return masked.Length;
    }
}
