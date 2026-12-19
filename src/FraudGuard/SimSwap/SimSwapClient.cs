using System.ComponentModel.DataAnnotations;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Polly.CircuitBreaker;
using Polly.Timeout;

namespace FraudGuard.SimSwap;

/// <summary>Where the operator's CAMARA SIM Swap API is and how to get a token for it, from the <c>SimSwapApi</c> section.</summary>
public sealed class SimSwapApiOptions
{
    public const string SectionName = "SimSwapApi";

    /// <summary>API root including the version, for example <c>https://operator.example/sim-swap/v2/</c>.</summary>
    [Required, Url]
    public string BaseUrl { get; set; } = string.Empty;

    [Required, Url]
    public string TokenEndpoint { get; set; } = string.Empty;

    [Required]
    public string ClientId { get; set; } = string.Empty;

    /// <summary>From the environment or a secret store; never committed.</summary>
    [Required]
    public string ClientSecret { get; set; } = string.Empty;

    public string Scope { get; set; } = "sim-swap:check";

    /// <summary>Get a token as soon as the app starts (see <see cref="TokenWarmUp"/>).</summary>
    public bool WarmUpOnStart { get; set; }
}

/// <summary>What the operator said about a number.</summary>
public enum SimSwapAnswer
{
    NotSwapped,
    Swapped,

    /// <summary>The operator does not know the number (404) or cannot serve it (422).</summary>
    Unverifiable,
}

/// <summary>The check could not be done: the operator failed, timed out, throttled us, or the circuit is open.</summary>
public sealed class SimSwapUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Calls <c>POST /check</c> of the CAMARA SIM Swap API. Tokens (OAuth 2.0
/// client credentials) are added by Duende.AccessTokenManagement; timeouts,
/// retries and the circuit breaker by the resilience pipeline in Program.cs.
/// </summary>
public sealed class SimSwapClient(HttpClient http)
{
    public async Task<SimSwapAnswer> CheckAsync(string phoneNumber, int maxAgeHours, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "check")
        {
            Content = JsonContent.Create(new CheckRequest(phoneNumber, maxAgeHours)),
        };
        request.Headers.Add("x-correlator", Guid.NewGuid().ToString());

        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, cancellationToken);
        }
        catch (Exception e) when (e is HttpRequestException or TimeoutRejectedException or BrokenCircuitException
                                       or TaskCanceledException { InnerException: TimeoutException })
        {
            throw new SimSwapUnavailableException($"SIM Swap API call failed: {e.GetType().Name}", e);
        }

        using (response)
        {
            if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.UnprocessableEntity)
            {
                return SimSwapAnswer.Unverifiable;
            }

            if (!response.IsSuccessStatusCode)
            {
                throw new SimSwapUnavailableException($"SIM Swap API answered HTTP {(int)response.StatusCode}");
            }

            CheckResponse? body;
            try
            {
                body = await response.Content.ReadFromJsonAsync<CheckResponse>(cancellationToken);
            }
            catch (Exception e) when (e is JsonException or NotSupportedException)
            {
                throw new SimSwapUnavailableException($"SIM Swap API answer is not valid JSON: {e.GetType().Name}", e);
            }

            return body?.Swapped switch
            {
                true => SimSwapAnswer.Swapped,
                false => SimSwapAnswer.NotSwapped,
                null => throw new SimSwapUnavailableException("SIM Swap API answer has no 'swapped'"),
            };
        }
    }

    private sealed record CheckRequest(string PhoneNumber, int MaxAge);

    private sealed record CheckResponse(bool? Swapped);
}
