using System.Text.Json;

namespace SimSwapApi.Camara;

/// <summary>
/// Reads request bodies exactly as the spec defines them. The spec's "Request
/// body strictness" section requires a 400 for undeclared properties, and a
/// value the schema does not allow (a string or a fraction for <c>maxAge</c>,
/// a <c>null</c> phone number) is an INVALID_ARGUMENT, not something to coerce.
/// </summary>
public static class CamaraRequestReader
{
    public const int DefaultMaxAgeHours = 240;
    public const int MaxAgeLimitHours = 2400;
    public const int MaxBodyBytes = 4 * 1024;

    public static async Task<(CreateCheckSimSwap? Request, CamaraError? Error)> ReadCheckAsync(
        HttpRequest request, int monitoredPeriodHours, CancellationToken cancellationToken)
    {
        var (root, error) = await ReadObjectAsync(request, ["phoneNumber", "maxAge"], cancellationToken);
        if (error is not null)
        {
            return (null, error);
        }

        var (phoneNumber, phoneError) = ReadPhoneNumber(root);
        if (phoneError is not null)
        {
            return (null, phoneError);
        }

        int? maxAge = null;
        if (root.TryGetProperty("maxAge", out var maxAgeElement))
        {
            if (maxAgeElement.ValueKind != JsonValueKind.Number || !maxAgeElement.TryGetInt64(out var value))
            {
                return (null, CamaraError.InvalidArgument("maxAge must be an integer."));
            }

            if (value < 1)
            {
                return (null, CamaraError.InvalidArgument("maxAge must be at least 1."));
            }

            if (value > MaxAgeLimitHours)
            {
                return (null, CamaraError.OutOfRange($"maxAge cannot exceed {MaxAgeLimitHours} hours."));
            }

            maxAge = (int)value;
        }

        if ((maxAge ?? DefaultMaxAgeHours) > monitoredPeriodHours)
        {
            return (null, CamaraError.OutOfRange(
                $"Check monitor period could not exceed local regulations ({monitoredPeriodHours} hours)."));
        }

        return (new CreateCheckSimSwap(phoneNumber, maxAge), null);
    }

    public static async Task<(CreateSimSwapDate? Request, CamaraError? Error)> ReadRetrieveDateAsync(
        HttpRequest request, CancellationToken cancellationToken)
    {
        var (root, error) = await ReadObjectAsync(request, ["phoneNumber"], cancellationToken);
        if (error is not null)
        {
            return (null, error);
        }

        var (phoneNumber, phoneError) = ReadPhoneNumber(root);
        return phoneError is not null ? (null, phoneError) : (new CreateSimSwapDate(phoneNumber), null);
    }

    private static (string? PhoneNumber, CamaraError? Error) ReadPhoneNumber(JsonElement root)
    {
        if (!root.TryGetProperty("phoneNumber", out var element))
        {
            return (null, null);
        }

        if (element.ValueKind != JsonValueKind.String)
        {
            return (null, CamaraError.InvalidArgument("phoneNumber must be a string."));
        }

        var value = element.GetString()!;
        return Events.Msisdn.IsValid(value)
            ? (value, null)
            : (null, CamaraError.InvalidArgument("phoneNumber must be in E.164 format, for example +123456789."));
    }

    private static async Task<(JsonElement Root, CamaraError? Error)> ReadObjectAsync(
        HttpRequest request, string[] allowedProperties, CancellationToken cancellationToken)
    {
        if (!request.HasJsonContentType())
        {
            return (default, CamaraError.InvalidArgument("Content-Type must be application/json."));
        }

        if (request.ContentLength > MaxBodyBytes)
        {
            return (default, CamaraError.InvalidArgument("Request body is too large."));
        }

        JsonDocument document;
        try
        {
            document = await JsonDocument.ParseAsync(request.Body, cancellationToken: cancellationToken);
        }
        catch (JsonException)
        {
            return (default, CamaraError.InvalidArgument("Request body is not valid JSON."));
        }
        catch (BadHttpRequestException)
        {
            // Kestrel stops reading at the endpoint's request size limit.
            return (default, CamaraError.InvalidArgument("Request body is too large."));
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return (default, CamaraError.InvalidArgument("Request body must be a JSON object."));
            }

            foreach (var property in root.EnumerateObject())
            {
                if (!allowedProperties.Contains(property.Name, StringComparer.Ordinal))
                {
                    return (default, CamaraError.InvalidArgument($"Unknown property '{property.Name}'."));
                }
            }

            return (root.Clone(), null);
        }
    }
}
